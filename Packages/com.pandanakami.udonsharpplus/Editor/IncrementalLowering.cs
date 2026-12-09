using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UnityEditor;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>
    /// 変更分だけの書き換え（Redmine #204）。
    ///
    /// 書き換えは、全ファイルをまとめて見るので、1 行を直しただけでも全体の時間がかかる。
    /// そこで、前回の書き換えの出力をファイルごとにキャッシュ（Library）し、変えたファイル（と、それに関係するファイル）だけを書き換える。
    /// - キャッシュのキーは、元のソースの内容のハッシュ（時刻ではない）と、SDK・パッケージ・参照するアセンブリの版
    /// - Unity を起動して最初のコンパイル、設定が「全部」、キャッシュがない・版が違うときは、全部を書き換える
    /// - 関係するファイルが多いとき（4 割を超える）・書き換えでエラーが出たときも、全部を書き換える
    /// 生成するクラス（匿名型・タプルなど）を置くファイルは、全体のときと変わることがある（正しく動くコードにはなる）。
    /// 確かめるとき（メニューの Verify）は、全体も書き換えて、違いを数える
    /// </summary>
    internal static class IncrementalLowering
    {
        private const int CacheVersion = 9;   // キャッシュの形を変えたら上げる（2：警告・注意、3：覚えた型番号など、5：ジェネリックの型、6：拡張メソッドの名前を宣言に入れる、7：ファイルごとの使うクラス、8：型番号の枠、9：ファイルごとの届くクラス）
        internal const string CachePath = "Library/UdonSharpPlusCache/lowering-cache.json";
        private const string LaunchKey = "UdonSharpPlus.IncrementalLowering.Compiled";

        /// <summary>書き換え 1 回分の、変更分だけの書き換えの様子（ログ・テスト用）</summary>
        internal static string LastSummary;

        /// <summary>書き換えの様子（全部か、変更分だけか）をコンソールに出す（確認用。メニューの Verbose で切り替える）</summary>
internal static volatile bool LogEnabled;

        internal static void SetLog(bool on)
        {
            LogEnabled = on;
            EditorPrefs.SetBool("UdonSharpPlus.IncrementalLog", on);
        }

        /// <summary>true の間は、変更分だけの書き換えの中の（一部のファイルだけの）書き換え</summary>
        internal static bool SubsetMode;

        /// <summary>一部のファイルだけの書き換えで、エラーが出た</summary>
        internal static bool SubsetHadErrors;

        /// <summary>テストで、設定・起動後の最初かどうかを差し替える</summary>
        internal static bool? EnabledOverride;
        internal static bool? LaunchDoneOverride;
        internal static string CachePathOverride;

        [Serializable]
        private sealed class EntryData
        {
            public long id;
            public string fileKey;
            public int line;
            public int character;
            public string className;
            public string memberName;
            public bool inPlace;
        }

        [Serializable]
        private sealed class WarningData
        {
            public int line;
            public int character;
            public string text;
        }

        [Serializable]
        private sealed class Record
        {
            public string path;
            public string hash;       // 元のソースのハッシュ
            public string surface;    // 元のソースの、メンバーの宣言だけ（本文・初期値を除く）のハッシュ
            public string output;     // 書き換えたあとのソース
            public string[] declared; // 宣言した型の名前
            public string[] generics; // そのうち、ジェネリックの型（写しは、使う側が書いた型引数ごとに作る）
            public string[] used;     // 使っている名前
            public string[] bases;    // 基底の型の名前
            public string[] classUses;   // このファイルの UdonSharpBehaviour が使う普通のクラスの型タグ（書き換えの結果から。#243）
            public string[] reach;       // このファイルの UdonSharpBehaviour から届く普通のクラスの型タグ（元のソースから。インタフェースの振り分けを除く。#270）
            public bool behavioursOnly;
            public bool declaresInterface;   // インタフェースを宣言している
            public bool relowered;    // 最後の全部の書き換えのあと、変更分だけで書き換え直した（U# のエラーは、本当のエラー）
            public List<EntryData> entries = new List<EntryData>();
            public List<WarningData> warnings = new List<WarningData>();       // 書き換えの警告（前回の結果を使うときも、出し直す）
            public List<Notices.Candidate> notices = new List<Notices.Candidate>();   // コンパイル時の注意の候補（同上）
        }

        [Serializable]
        private sealed class Cache
        {
            public int version;
            public string signature;
            public string signatureRaw;   // 署名の元（版が合わなかったとき、どこが違うかを出すため）
            public List<Record> files = new List<Record>();
            public Pins pins = new Pins();   // 全部のときに決めた、全体で決めるもの（変更分だけのときは、これを使う）
        }

        // ---- 使うか ----------------------------------------------------------------------

        // AssetImportWorker の中では、キャッシュを読まない・書かない（毎回全部。#258）
        internal static bool Enabled => EnabledOverride ?? (!ImportWorker.Active && UdonSharpPlusSettings.IncrementalCompile);

        // SessionState は、メインスレッドからしか触れない（書き換えはワーカースレッドで動く）ので、読み込み時に読み、書くのは update で行う
        private static volatile bool _launchDone;
        private static volatile bool _launchDirty;

        private static bool LaunchDone => LaunchDoneOverride ?? _launchDone;

        private static void MarkLaunchDone()
        {
            if (LaunchDoneOverride.HasValue)
                return;
            _launchDone = true;
            _launchDirty = true;
        }

        private static void FlushLaunch()
        {
            if (!_launchDirty)
                return;
            _launchDirty = false;
            SessionState.SetBool(LaunchKey, _launchDone);
        }

        /// <summary>メニューの「全部コンパイル」：キャッシュを消し、このあとのコンパイルを全部にする</summary>
        internal static void Clear()
        {
            // AssetImportWorker の中では消さない（本体のキャッシュ・控えなので。#258）
            if (ImportWorker.Active)
                return;
            try
            {
                string path = CachePathOverride ?? CachePath;
                if (File.Exists(path))
                    File.Delete(path);
                _launchDone = false;
                _launchDirty = true;
                ProgramSkip.Clear();   // U# も、すべて作り直す（#234）
            }
            catch (Exception e)
            {
                Debug.LogWarning("[UdonSharpPlus] " + e.Message);
            }
        }

        // ---- 全体で決めるもの（全部のときに覚え、変更分だけのときに使う） ----------------------------

        [Serializable]
        internal sealed class Pins
        {
            public List<string> classTags = new List<string>();     // 普通のクラスの型タグ（ClassLowering.TagOf）
            public List<int> classNumbers = new List<int>();        // その型番号（インスタンスの [1]。#65）
            public List<string> methodKeys = new List<string>();    // インタフェースのメソッド（MethodKey）
            public List<string> helperKeys = new List<string>();    // その呼び出しの補助メソッドの名前（__if_…__call の …）
            public List<string> usedClasses = new List<string>();   // UdonSharpBehaviour から使われる普通のクラスの型タグ（変更分だけのときも、今の組に直す）
            public List<string> usedClassFiles = new List<string>();   // そのクラスを宣言したファイル（usedClasses と同じ並び。#243）
            // ジェネリッククラスの写しの型番号の枠（宣言ごと。#243）。写しと補助メソッドの名前は改行でつなぐ
            public List<string> blockKeys = new List<string>();
            public List<int> blockBases = new List<int>();
            public List<int> blockSizes = new List<int>();
            public List<string> blockMembers = new List<string>();
            public List<string> blockHelpers = new List<string>();

            internal static List<string> Split(string joined) =>
                string.IsNullOrEmpty(joined) ? new List<string>() : joined.Split('\n').ToList();

            /// <summary>変更分だけの書き換えで振り直した枠を、覚えた値に入れる</summary>
            internal void Apply(InterfaceLowering.NumberBlock block)
            {
                int p = blockKeys.IndexOf(block.Key);
                if (p < 0)
                    return;
                foreach (string old in Split(blockMembers[p]))
                {
                    int i = classTags.IndexOf(old);
                    if (i >= 0)
                    {
                        classTags.RemoveAt(i);
                        classNumbers.RemoveAt(i);
                    }
                }
                for (int k = 0; k < block.Members.Count; k++)
                {
                    classTags.Add(block.Members[k]);
                    classNumbers.Add(blockBases[p] + k);
                }
                blockMembers[p] = string.Join("\n", block.Members);
                blockHelpers[p] = string.Join("\n", block.Helpers ?? new List<string>());
            }
            public List<string> implementationKeys = new List<string>();   // インタフェースを実装するメソッド（InterfaceNaming.ImplementationKeys。U# がプログラムを作るときに使う）

            public bool TryNumber(string tag, out int number)
            {
                int i = classTags.IndexOf(tag);
                number = i >= 0 ? classNumbers[i] : 0;
                return i >= 0;
            }

            public string HelperKey(string methodKey)
            {
                int i = methodKeys.IndexOf(methodKey);
                return i >= 0 ? helperKeys[i] : null;
            }
        }

        /// <summary>
        /// U# がプログラムを作るときに使う、インタフェースを実装するメソッドの一覧を、全部のときの一覧と、今回書き換えたファイルの分を合わせたものにする。
        /// 書き換えたファイルの分しかないと、前回の結果を使ったファイルの実装メソッドが、インタフェースから呼べなくなる
        /// </summary>
        private static void RestoreImplementationKeys(Pins pins)
        {
            var keys = new HashSet<string>(InterfaceNaming.ImplementationKeys);
            if (pins?.implementationKeys != null)
                keys.UnionWith(pins.implementationKeys);
            InterfaceNaming.ImplementationKeys = keys;
        }

        /// <summary>変更分だけの書き換えの間、書き換えの段が使う、覚えた値（null なら、全体から決める）</summary>
        internal static Pins ActivePins;

        /// <summary>覚えた値にないものが出た理由（出たら、全部を書き換える）</summary>
        internal static string PinMiss;

        /// <summary>全部の書き換えで決めた値（Store がキャッシュに入れる）</summary>
        internal static Pins CollectedPins;

        /// <summary>最後の書き換えで、どのファイル（パス）が、どのファイルで宣言した普通のクラス（型タグ）を使ったか（#243）</summary>
        internal static List<(string User, string Tag, string Declarer)> CollectedUses;

        /// <summary>変更分だけの書き換えの間、書き換えに入れなかったファイルが使う普通のクラス（前回の結果）</summary>
        internal static HashSet<string> ActiveOutsideUses;

        /// <summary>最後の書き換えで、ファイル（パス）ごとの、その UdonSharpBehaviour から届く普通のクラス（ClassLowering.ReachableTags。#270）</summary>
        internal static Dictionary<string, HashSet<string>> CollectedReach;

        /// <summary>
        /// 変更分だけの書き換えの間、書き換えに入れなかったファイルの UdonSharpBehaviour から届く普通のクラス（前回の結果。#270）。
        /// ActiveOutsideUses と違い、インタフェースの振り分けで使うクラスを含まない（振り分けに入れるクラスを決めるのに使う）
        /// </summary>
        internal static HashSet<string> ActiveOutsideReach;

        /// <summary>
        /// 変更分だけの書き換えで、インタフェースの振り分けに入るかが前回と変わった（初めて使う・最後の使いをやめた）普通のクラスの、
        /// インタフェースの補助メソッドの名前（#270）。前回の結果にこれを持つファイルを、書き換え直す
        /// </summary>
        internal static List<string> ChangedImplementerHelpers;

        private static string[] ReachOf(string path) =>
            CollectedReach != null && CollectedReach.TryGetValue(path, out HashSet<string> tags)
                ? tags.OrderBy(t => t, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();

        /// <summary>変更分だけの書き換えで、型番号の枠の中で振り直した番号（写しの型タグ → 番号。#243）</summary>
        internal static Dictionary<string, int> ActiveNumberOverrides;

        /// <summary>変更分だけの書き換えで、写しの組が変わった型番号の枠（#243）</summary>
        internal static List<InterfaceLowering.NumberBlock> BlockChanges;

        /// <summary>変更分だけの書き換えで、写しが見えた型番号の枠の宣言（#243）</summary>
        internal static List<string> SubsetBlockKeys;

        /// <summary>インタフェースのメソッドの見分け（覚えた補助メソッドの名前を引く）</summary>
        internal static string MethodKey(IMethodSymbol method) => method.ToDisplayString() + "->" + method.ReturnType.ToDisplayString();

        internal static void Miss(string what)
        {
            if (PinMiss == null)
                PinMiss = what;
        }

        /// <summary>
        /// 全体で決めるものの前提が変わる編集か（その理由。なければ null）：ファイル・クラスの追加・削除・名前の変更、
        /// クラスの実装するインタフェース（基底）の変更、インタフェースの宣言の変更
        /// </summary>
        private static string Reshaped(List<Record> current, List<int> changed, List<Record> removed, Dictionary<string, Record> oldByPath)
        {
            if (removed.Count > 0)
                return "file removed: " + removed[0].path;
            foreach (int i in changed)
            {
                Record now = current[i];
                if (!oldByPath.TryGetValue(now.path, out Record old))
                    return "file added: " + now.path;
                if (!old.declared.SequenceEqual(now.declared))
                    return "types added or removed: " + now.path;
                if (!old.bases.SequenceEqual(now.bases))
                    return "base types changed: " + now.path;
                if ((old.declaresInterface || now.declaresInterface) && old.surface != now.surface)
                    return "interface changed: " + now.path;
            }
            return null;
        }

        // ---- U# のコンパイルのエラーで、全部をやり直す -------------------------------------------

        /// <summary>最後の全部の書き換えのあと、変更分だけで書き換え直したファイル（パス）。そのファイルの U# のエラーは、本当のエラー</summary>
        private static HashSet<string> _rewritten;

        /// <summary>テスト用：最後の変更分だけの書き換えで、書き換え直したことのあるファイル</summary>
        internal static HashSet<string> LastRelowered => _rewritten;

        /// <summary>変更分だけで書き換えたあと、U# のエラーを見張っている間の、書き換え直したファイル（null なら見張らない）</summary>
        private static volatile HashSet<string> _watching;

        /// <summary>テスト用：見張りの状態</summary>
        internal static HashSet<string> Watching
        {
            get => _watching;
            set => _watching = value;
        }

        /// <summary>全部でやり直すときの動作（テストで差し替える）</summary>
        internal static Action Recompile = () =>
        {
            Clear();
            EditorApplication.delayCall += CompileAll;
        };

        private const string UdonSharpErrorPrefix = "[<color=#FF00FF>UdonSharp</color>] ";

        /// <summary>
        /// 変更分だけで書き換えたあと、U# が、書き換えなかった（キャッシュの）ファイルでエラーを出したら、キャッシュが合わなくなった
        /// （生成したクラスを置くファイルが変わった、など）とみて、キャッシュを消し、全部でコンパイルし直す。
        /// 書き換え直したファイルのエラーは、書きかけなど、本当のエラーなので、やり直さない（毎回、全部の時間がかかるため）
        /// </summary>
        internal static void OnLog(string message, string stackTrace, LogType type)
        {
            // AssetImportWorker の中では、変更分だけの書き換えをしないので、見張らない（#258）
            if (ImportWorker.Active)
                return;
            HashSet<string> watching = _watching;
            // エラーなく終わった（U# は、エラーがあると、この行を出さない）。見張りをやめる
            if (watching != null && type == LogType.Log && message != null && message.StartsWith("[<color=#0c824c>UdonSharp</color>] Compile of ", StringComparison.Ordinal))
            {
                _watching = null;
                return;
            }
            if (watching == null || (type != LogType.Error && type != LogType.Exception) || message == null || !message.StartsWith(UdonSharpErrorPrefix, StringComparison.Ordinal))
                return;
            // ファイルのエラー（「パス.cs(行,列): …」）だけを見る。U# は、そのあとに「U# scripts have compile errors, …」のような、
            // ファイルのないエラーも出す
            int paren = message.IndexOf('(', UdonSharpErrorPrefix.Length);
            string path = paren > 0 ? message.Substring(UdonSharpErrorPrefix.Length, paren - UdonSharpErrorPrefix.Length).Replace('\\', '/') : "";
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || watching.Contains(path))
                return;
            _watching = null;
            Debug.LogWarning(Loc.T(
                $"[UdonSharpPlus] 変更分だけの書き換えのあと、前の書き換えの結果を使ったファイル（{path}）でエラーが出たため、キャッシュを消して、全部でコンパイルし直します",
                $"[UdonSharpPlus] After incremental lowering, an error appeared in a file that reused a previous lowering result ({path}), so the cache is cleared and everything is compiled again"));
            Recompile();
        }

        /// <summary>U# のすべてのプログラムを、全部コンパイルし直す（U# のクラスは、型の参照が足りなくなるので、リフレクションで呼ぶ）</summary>
        internal static void CompileAll()
        {
            var method = Type.GetType("UdonSharp.UdonSharpProgramAsset, UdonSharp.Editor")?.GetMethod("CompileAllCsPrograms");
            method?.Invoke(null, new object[] { true, true });
        }

        // ---- 本体 ------------------------------------------------------------------------

        /// <summary>
        /// 一部のファイルだけを書き換えられたら true（bindings の tree・sourceText は、書き換えたものになっている）。
        /// false なら何も変えていないので、呼んだ側が全部を書き換える
        /// </summary>
        internal static bool TryProcess(Array bindings, FieldInfoPair fields, List<SyntaxTree> original, Action<Array> runSubset, object context = null)
        {
            LastSummary = null;
            if (SubsetMode)
                return false;
            _watching = null;
            if (!Enabled)
                return false;
            // アップロード時のビルド（U# の IsEditorBuild が false）は、いつも全部を書き換える（UNITY_EDITOR などのシンボルも違う）
            if (IsUploadBuild(context))
            {
                LastSummary = "full (upload build)";
                if (LogEnabled)
                    Debug.Log("[UdonSharpPlus] " + Loc.T("書き換え：", "Lowering: ") + LastSummary);
                return false;
            }
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                _rewritten = null;
                bool done = TryProcessCore(bindings, fields, original, runSubset, context);
                // 変更分だけで済んだ回だけ、U# の変わらないプログラムの作り直しを飛ばせる（#234）
                if (done)
                    ProgramSkip.MarkIncremental(context);
                // このあとの U# のコンパイルで、書き換えなかったファイルにエラーが出たら、全部でやり直す（OnLog）
                // テスト（設定を差し替えているとき）では見張らない（ほかのテストのエラーで、本物のコンパイルを始めないように）
                if (done && EnabledOverride == null)
                    _watching = _rewritten ?? new HashSet<string>(StringComparer.Ordinal);
                if (LogEnabled && LastSummary != null)
                    Debug.Log("[UdonSharpPlus] " + Loc.T("書き換え：", "Lowering: ") + LastSummary + (done ? $" {watch.ElapsedMilliseconds} ms" : ""));
                return done;
            }
            catch (Exception e)
            {
                LastSummary = "error: " + e.Message;
                Debug.LogWarning("[UdonSharpPlus] " + Loc.T("変更分だけの書き換えに失敗したため、全部を書き換えます：", "Incremental lowering failed, so everything is lowered: ") + e);
                return false;
            }
        }

        internal sealed class FieldInfoPair
        {
            public System.Reflection.FieldInfo Tree;
            public System.Reflection.FieldInfo SourceText;
        }

        private static bool TryProcessCore(Array bindings, FieldInfoPair fields, List<SyntaxTree> original, Action<Array> runSubset, object context)
        {
            if (!LaunchDone)
            {
                LastSummary = "full (first compile after launch)";
                return false;
            }
            string signatureText = Signature(original);
            string signature = Hash(signatureText);
            Cache cache = Read();
            if (cache == null || cache.signature != signature || cache.version != CacheVersion)
            {
                string why = cache == null ? "no cache" + (_readError != null ? " (" + _readError + ")" : "") : "version changed: " + FirstDifference(cache.signatureRaw, signatureText);
                LastSummary = "full (" + why + ")";
                return false;
            }

            int n = bindings.Length;
            List<Record> current = Analyze(bindings, original, cache);
            var oldByPath = cache.files.ToDictionary(r => r.path, StringComparer.Ordinal);
            var currentByPath = current.ToDictionary(r => r.path, StringComparer.Ordinal);

            // 変わったファイル（番号は current の並びの番号）
            var changed = new List<int>();
            for (int i = 0; i < n; i++)
                if (!oldByPath.TryGetValue(current[i].path, out Record old) || old.hash != current[i].hash)
                    changed.Add(i);
            var removed = cache.files.Where(r => !currentByPath.ContainsKey(r.path)).ToList();

            Indexes index = Indexes.Build(current);
            // 全体で決めるもの（型番号・補助メソッドの名前・振り分けの組）の前提が変わる編集は、全部を書き換える
            string reshaped = Reshaped(current, changed, removed, oldByPath);
            if (reshaped != null)
            {
                LastSummary = "full (" + reshaped + ")";
                return false;
            }

            HashSet<int> dirty = DirtySet(current, changed, removed, oldByPath, index);

            if (dirty.Count == 0)
            {
                // 書き換え直すファイルがない。全部、キャッシュのまま（ファイルを消しただけのときは、生成したクラスの定義も消えていないか見る）
                string missing = removed.Count > 0 ? CheckGeneratedClasses(current.Select(r => oldByPath[r.path].output)) : null;
                if (missing != null)
                {
                    LastSummary = "full (" + missing + ")";
                    return false;
                }
                ApplyCached(bindings, fields, original, current, oldByPath, dirty);
                SourceMap.Clear();
                SourceMap.SetFileKeys(Enumerable.Range(0, n).Select(i => KeyOf(bindings, i)).ToList());
                var keys = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < n; i++)
                    if (!keys.ContainsKey(KeyOf(bindings, i)))
                        keys[KeyOf(bindings, i)] = i;
                for (int i = 0; i < n; i++)
                    RestoreEntries(current[i], keys);
                if (removed.Count > 0)
                    Write(new Cache { version = CacheVersion, signature = signature, signatureRaw = signatureText, files = current, pins = cache.pins });
                LastSummary = "incremental (nothing to rewrite)";
                _rewritten = Relowered(bindings, current);
                RestoreImplementationKeys(cache.pins);
                EmitDiagnostics(bindings, fields, current, context);
                return true;
            }

            // 一部のファイルだけを書き換える。bindings の tree・sourceText は、そのファイルのものを書き換える。
            // 書き換えた結果、生成したクラス（匿名型・タプルなど）の定義が変わったら、そのコピーを持つファイルも足して、やり直す
            Dictionary<string, List<int>> copies = CopiesByClass(current, oldByPath);
            // 生成したクラス（匿名型・タプル・デリゲート）の中身と置き場所は、それを使う全ファイルで決まる。
            // 書き換え直すファイルが使う生成クラスは、定義を置いているファイル（前回）を材料に入れて置き場所を揃え、
            // 書き換えた結果で定義（中身・置き場所）が前回と変わったときだけ、それを使うファイルを足して、やり直す（#241）
            GeneratedFamilies families = GeneratedFamilies.Build(current, oldByPath);
            string OldOutput(int i) => oldByPath.TryGetValue(current[i].path, out Record o) ? o.output : null;
            var changedGenerated = new HashSet<string>(StringComparer.Ordinal);
            int[] order = null;
            List<(string User, string Tag, string Declarer)> lastUses = null;
            List<InterfaceLowering.NumberBlock> lastBlockChanges = null;
            var handledCopies = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> usedFileOf = null;
            var saved = new List<(object Binding, object Tree, object Text)>();
            void Restore()
            {
                foreach (var s in saved)
                {
                    fields.Tree.SetValue(s.Binding, s.Tree);
                    fields.SourceText?.SetValue(s.Binding, s.Text);
                }
                saved.Clear();
            }
            for (int round = 0; ; round++)
            {
                var seeds = new HashSet<int>(dirty);
                foreach (int i in dirty)
                    foreach (string g in families.NamesIn(OldOutput(i)))
                        if (families.HomeOf(g) >= 0)
                            seeds.Add(families.HomeOf(g));
                HashSet<int> closure = Closure(seeds, current, index, cache.pins);
                // 4 割を超えると、1 回の書き換えだけで全部の 6〜8 割の時間がかかり、書き換え直すファイルを足し直す回が入ると全部より遅くなる
                // （FeatureTests の 144 ファイルで、84 個の書き換えが 26 秒、全部が 31 秒。前は 6 割で、64〜88 秒かかる回があった。#253）
                if (closure.Count * 10 > n * 4)
                {
                    LastSummary = $"full (closure {closure.Count}/{n} is too large{(round > 0 ? $", round {round + 1}" : "")})";
                    return false;
                }
                order = closure.OrderBy(i => i).ToArray();
                Array sub = Array.CreateInstance(bindings.GetType().GetElementType(), order.Length);
                for (int k = 0; k < order.Length; k++)
                {
                    object b = bindings.GetValue(order[k]);
                    sub.SetValue(b, k);
                    saved.Add((b, fields.Tree.GetValue(b), fields.SourceText?.GetValue(b)));
                }

                // 書き換えに入れなかったファイルが使う普通のクラス（前回の結果）。書き換えの中で、使われているクラスの組を全体のものにする（#243）
                var inSubset = new HashSet<int>(order);
                var outsideUses = new HashSet<string>(Enumerable.Range(0, n).Where(i => !inSubset.Contains(i))
                    .SelectMany(i => oldByPath.TryGetValue(current[i].path, out Record o) && o.classUses != null ? o.classUses : Array.Empty<string>()), StringComparer.Ordinal);
                var outsideReach = new HashSet<string>(Enumerable.Range(0, n).Where(i => !inSubset.Contains(i))
                    .SelectMany(i => oldByPath.TryGetValue(current[i].path, out Record o) && o.reach != null ? o.reach : Array.Empty<string>()), StringComparer.Ordinal);
                SubsetMode = true;
                SubsetHadErrors = false;
                try
                {
                    _runWarnings = null;
                    _runNotices = null;
                    ActivePins = cache.pins ?? new Pins();
                    ActiveOutsideUses = outsideUses;
                    ActiveOutsideReach = outsideReach;
                    CollectedUses = null;
                    CollectedReach = null;
                    ChangedImplementerHelpers = null;
                    PinMiss = null;
                    runSubset(sub);
                }
                finally
                {
                    SubsetMode = false;
                    ActivePins = null;
                    ActiveOutsideUses = null;
                    ActiveOutsideReach = null;
                }
                lastUses = CollectedUses ?? new List<(string User, string Tag, string Declarer)>();
                lastBlockChanges = BlockChanges ?? new List<InterfaceLowering.NumberBlock>();
                List<string> implementerHelpers = ChangedImplementerHelpers ?? new List<string>();
                List<string> subsetBlocks = SubsetBlockKeys ?? new List<string>();
                if (SubsetHadErrors)
                {
                    Restore();
                    LastSummary = "full (errors in the subset)";
                    return false;
                }
                if (PinMiss != null)
                {
                    Restore();
                    LastSummary = "full (" + PinMiss + ")";
                    return false;
                }

                var outputs = dirty.ToDictionary(i => i, i => ((SyntaxTree)fields.Tree.GetValue(bindings.GetValue(i))).GetText().ToString());
                HashSet<int> stale = StaleCopyHolders(dirty, outputs, current, oldByPath, copies);
                // 書き換え直したファイルが使う（使っていた）生成クラスのうち、定義（中身・置き場所）が前回と変わったものを、使うファイル
                var touched = new HashSet<string>(dirty.SelectMany(i => families.NamesIn(OldOutput(i)).Concat(families.NamesIn(outputs[i]))), StringComparer.Ordinal);
                var subsetTexts = order.Select(k => (k, ((SyntaxTree)fields.Tree.GetValue(bindings.GetValue(k))).GetText().ToString())).ToList();
                changedGenerated = families.ChangedDefinitions(touched, subsetTexts);
                var inOrder = new HashSet<int>(order);
                foreach (string g in changedGenerated)
                {
                    // 前回の置き場所のファイルが材料に入っていなかった（新しく使い始めた生成クラス）ときは、まずそのファイルだけを足す
                    int home = families.HomeOf(g);
                    if (home >= 0 && !inOrder.Contains(home))
                        stale.Add(home);
                    else
                        stale.UnionWith(families.HoldersOf(new[] { g }, dirty));
                }
                // 材料として書き換えに入れただけのファイル（dirty でない）の出力が、前回の結果と変わったら、そのファイルも書き換え直す。
                // 前回の結果を使うと、古いままになる（呼ぶ側が新しい型引数を使い始めたジェネリックメソッドの写し Max__float など）
                // 見るのは、前回の結果にない宣言が増えたかだけ。材料のファイルは、周りのファイルが揃っていないので、
                // 写し（ほかのファイルが使う型引数の分など）が減ることがあるが、それは前回の結果のほうが揃っている。
                // 生成した型（__Anon_・__dlg_ など）の定義は、最初に使うファイルに置くので、材料のファイルに移ることがある。それは除く（上の families で扱う）
                List<string> outsideOutputs = null;
                foreach (int k in order)
                {
                    if (dirty.Contains(k) || !oldByPath.TryGetValue(current[k].path, out Record was))
                        continue;
                    string now = ((SyntaxTree)fields.Tree.GetValue(bindings.GetValue(k))).GetText().ToString();
                    if (now == was.output)
                        continue;
                    HashSet<string> declaredNow = DeclaredNames(now), declaredBefore = DeclaredNames(was.output);
                    if (declaredNow.Except(declaredBefore).Any())
                        stale.Add(k);
                    // ジェネリックメソッドの写し（Pick__string など。名前の途中に __）が減ったら、そのファイルも書き換え直す（#248）。
                    // 材料のファイルは、使う側が揃っていないと写しが減って見える。書き換え直すファイルにすると、それを使うファイル
                    // （拡張メソッドを呼ぶファイルも。名前を宣言に入れている）がすべて材料に入るので、次の回の写しの組は全部のときと同じになる。
                    // 最後の使う側がやめたときに、前回の写しが残っていた。写し（__cls_…）は、前回の結果のほうが揃っているので見ない。
                    // 書き換えに入れなかったファイルが、前回の結果でまだその写しを使っているなら、減ったのは見かけだけなので、書き換え直さない
                    // （FeatureTests で、匿名型を型引数にした写しを持つファイルが材料に入るたびに、使うファイルがすべて入って全部に切り替わっていた。#255）
                    List<string> gone = declaredBefore.Except(declaredNow).Where(d =>
                    {
                        string member = d.Substring(d.IndexOf('.') + 1);
                        return !member.StartsWith("__", StringComparison.Ordinal) && member.IndexOf("__", StringComparison.Ordinal) > 0;
                    }).ToList();
                    if (gone.Count > 0)
                    {
                        if (outsideOutputs == null)
                            outsideOutputs = Enumerable.Range(0, n).Where(i => !inSubset.Contains(i)).Select(OldOutput).Where(o => o != null).ToList();
                        HashSet<string> copiesBefore = MethodCopyNames(was.output);
                        List<string> goneMethods = copiesBefore.Except(MethodCopyNames(now)).ToList();
                        bool Apparent(string d)
                        {
                            // d は「クラス.名前」のあとに引数の数（DeclaredNames）。写しのメソッドでないもの（フィールドなど）は、見かけとは言えない
                            string m = goneMethods.FirstOrDefault(g => d.StartsWith(g, StringComparison.Ordinal) && d.Length > g.Length && d.Substring(g.Length).All(char.IsDigit));
                            if (m == null)
                                return false;
                            // 普通のクラスのメソッドは、使うビヘイビアの中にすべて写す（__cls_…_XUtil__…）。書き換え直したファイルがそのクラスの写しを持つと、
                            // 材料の出力で減った写しは、そのファイルにも入らない。そのときは、これまでどおり宣言したファイルを書き換え直す
                            // （IncrementalFuzzTests で見つけた。using static で Twice を呼ぶファイルに、Pick__int の写しがなかった）
                            string host = "_" + m.Substring(0, m.IndexOf('.')) + "__";
                            if (dirty.Any(i => outputs[i].IndexOf(host, StringComparison.Ordinal) >= 0 || (OldOutput(i) ?? "").IndexOf(host, StringComparison.Ordinal) >= 0))
                                return false;
                            return CopyUsedOutside(m, copiesBefore, outsideOutputs);
                        }
                        if (!gone.All(Apparent))
                            stale.Add(k);
                    }
                }
                // ジェネリックの型の写し（SwBox__int など）の組が変わったら（型引数を使い始めた・使わなくなった）、宣言したファイルを書き換え直す（#243。前は全部）。
                // 宣言したファイルが入るときは、その型を使うファイルもすべて入れる（Closure）ので、ここでの組は全体のものと同じ。
                // 写しへ振り分けるファイル（インタフェースのメソッドを呼ぶファイル）は、型番号の枠の変わり（下）で入れる
                handledCopies.Clear();
                // ジェネリックメソッドの写し（Pick__string など）の組が変わったファイル（#251）：書き換え直すのは上の材料のファイルの検査で決まる。
                // 増えた・減った写しの名前は、足あとの検査で見逃す。宣言したファイルを書き換え直す回では、それを使うファイル（拡張メソッド・
                // using static も、名前を宣言に入れている）がすべて書き換えに入るので、写しの組は全部のときと同じ
                foreach (int k in order)
                {
                    if (!oldByPath.TryGetValue(current[k].path, out Record was) || was.output == null)
                        continue;
                    string now = ((SyntaxTree)fields.Tree.GetValue(bindings.GetValue(k))).GetText().ToString();
                    if (now == was.output)
                        continue;
                    HashSet<string> methodsNow = MethodCopyNames(now), methodsBefore = MethodCopyNames(was.output);
                    var moved = methodsNow.Except(methodsBefore).Concat(methodsBefore.Except(methodsNow)).ToList();
                    // 材料として入れただけのファイルは、使う側が揃っていないので、写しが減って見えることがある。
                    // そのファイルは上の検査で書き換え直すファイルになるので、使うファイルを足すのは、書き換え直す回（結果が確かなとき）だけにする
                    if (moved.Count == 0 || !dirty.Contains(k))
                        continue;
                    handledCopies.UnionWith(moved.Select(x => x.Substring(x.IndexOf('.') + 1)));
                    // 普通のクラス（static クラスも）のメソッドは、使うビヘイビアの中にすべて写す（__cls_FzUtil__Pick__string…）ので、
                    // 写しの組が変わったクラスを使うファイル（前回の結果に、そのクラスの写しがあるもの）も書き換え直す（#251 の自動の比べで見つけた）
                    foreach (string owner in moved.Select(x => x.Substring(0, x.IndexOf('.'))).Distinct())
                        for (int i = 0; i < n; i++)
                            if (!dirty.Contains(i) && i != k && oldByPath.TryGetValue(current[i].path, out Record host) && host.output != null
                                && host.output.IndexOf("_" + owner + "__", StringComparison.Ordinal) >= 0)
                                stale.Add(i);
                }
                foreach (int k in order)
                {
                    if (current[k].generics == null || current[k].generics.Length == 0 || !oldByPath.TryGetValue(current[k].path, out Record was))
                        continue;
                    string now = ((SyntaxTree)fields.Tree.GetValue(bindings.GetValue(k))).GetText().ToString();
                    if (now == was.output)
                        continue;
                    var typesNow = new HashSet<string>(DeclaredNames(now).Where(x => x.IndexOf('.') < 0), StringComparer.Ordinal);
                    var typesBefore = new HashSet<string>(DeclaredNames(was.output).Where(x => x.IndexOf('.') < 0), StringComparer.Ordinal);
                    if (typesNow.SetEquals(typesBefore))
                        continue;
                    if (!dirty.Contains(k))
                        stale.Add(k);
                    // 増えた・減った写しの名前は、足あとの検査で見逃す（宣言したファイルを書き換え直すので）
                    handledCopies.UnionWith(typesNow.Except(typesBefore).Concat(typesBefore.Except(typesNow)).Where(x => x.IndexOf("__", StringComparison.Ordinal) > 0));
                }
                // 型番号の枠の写しの組が変わったら（#243）、枠の中の番号が名前の順で振り直されるので、その写しを使うファイルと、
                // 写しへ振り分ける補助メソッドを呼ぶファイルを、すべて書き換え直す（前回の結果に、写しの名前か補助メソッドの名前があるファイル）
                Pins blockPins = cache.pins ?? new Pins();
                foreach (InterfaceLowering.NumberBlock b in lastBlockChanges)
                {
                    int p = blockPins.blockKeys.IndexOf(b.Key);
                    var names = b.Members.Concat(p >= 0 ? Pins.Split(blockPins.blockMembers[p]) : new List<string>())
                        .Select(t => t.Substring(t.LastIndexOf('.') + 1)).Distinct().ToList();
                    handledCopies.UnionWith(names);
                    var helpers = (b.Helpers ?? new List<string>()).Concat(p >= 0 ? Pins.Split(blockPins.blockHelpers[p]) : new List<string>()).Distinct().ToList();
                    for (int i = 0; i < n; i++)
                    {
                        if (dirty.Contains(i) || !oldByPath.TryGetValue(current[i].path, out Record o) || o.output == null)
                            continue;
                        // 写しの名前は、写したメソッドの名前（__cls_Box__int__Area）の中にも出るので、部分一致で探す（広めに入る側）
                        if (names.Concat(helpers).Any(x => o.output.IndexOf(x, StringComparison.Ordinal) >= 0))
                            stale.Add(i);
                    }
                }
                // 覚えた枠のうち、写しが見えなかったもの：宣言したファイルが書き換えに入っていれば、写しがすべてなくなった（枠が消え、
                // あとの枠の位置がずれる）ので全部。入っていなければ、書き換え直したファイルが前回その写しを使っていたときに、宣言したファイルを足す
                for (int p = 0; p < blockPins.blockKeys.Count; p++)
                {
                    if (subsetBlocks.Contains(blockPins.blockKeys[p]))
                        continue;
                    List<string> shorts = Pins.Split(blockPins.blockMembers[p]).Select(t => t.Substring(t.LastIndexOf('.') + 1)).ToList();
                    int home = current.FindIndex(r => oldByPath.TryGetValue(r.path, out Record o) && o.output != null
                        && shorts.Any(s => System.Text.RegularExpressions.Regex.IsMatch(o.output, @"\bclass\s+" + System.Text.RegularExpressions.Regex.Escape(s) + @"\b")));
                    if (home < 0)
                        continue;
                    if (inSubset.Contains(home))
                    {
                        Restore();
                        LastSummary = "full (class number block emptied: " + blockPins.blockKeys[p] + ")";
                        return false;
                    }
                    if (dirty.Any(i => oldByPath.TryGetValue(current[i].path, out Record o) && o.output != null && shorts.Any(s => o.output.IndexOf(s, StringComparison.Ordinal) >= 0)))
                        stale.Add(home);
                }
                // 使われている普通のクラスの組が前回と変わったら（初めて使う・最後の使いをやめる）、そのクラスを宣言したファイルも書き換え直す（#243）。
                // 使われないクラスは書き換えずに元に戻し、そのクラスのエラー・注意も出さないので、宣言したファイルの出力が変わる
                var nowUsed = new HashSet<string>(lastUses.Select(u => u.Tag), StringComparer.Ordinal);
                nowUsed.UnionWith(outsideUses);
                Pins pinsNow = cache.pins ?? new Pins();
                var beforeUsed = new HashSet<string>(pinsNow.usedClasses, StringComparer.Ordinal);
                usedFileOf = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int u = 0; u < pinsNow.usedClasses.Count; u++)
                    usedFileOf[pinsNow.usedClasses[u]] = pinsNow.usedClassFiles != null && u < pinsNow.usedClassFiles.Count ? pinsNow.usedClassFiles[u] : null;
                foreach (var u in lastUses)
                    if (u.Declarer != null)
                        usedFileOf[u.Tag] = u.Declarer;
                foreach (string tag in nowUsed.Except(beforeUsed).Concat(beforeUsed.Except(nowUsed)))
                {
                    int home = usedFileOf.TryGetValue(tag, out string file) && !string.IsNullOrEmpty(file) ? current.FindIndex(r => r.path == file) : -1;
                    if (home < 0)
                    {
                        Restore();
                        LastSummary = "full (used class without a file: " + tag + ")";
                        return false;
                    }
                    if (!dirty.Contains(home))
                        stale.Add(home);
                }
                // インタフェースの振り分けに入るかが変わったクラス（#270）：そのインタフェースの補助メソッドを持つファイル（前回の結果）を書き換え直す。
                // 振り分けの中の場合分けが、前回の組のままになるため
                if (implementerHelpers.Count > 0)
                    for (int i = 0; i < n; i++)
                        if (!dirty.Contains(i) && oldByPath.TryGetValue(current[i].path, out Record o) && o.output != null
                            && implementerHelpers.Any(h => o.output.IndexOf(h, StringComparison.Ordinal) >= 0))
                            stale.Add(i);
                HashSet<string> dirtyMembers = null;
                if (stale.Count == 0)
                {
                    // 足あと：書き換え直したファイルの出力で、ほかのファイルとつながる名前（写し・生成クラス・補助メソッドなど）の組が、
                    // 前回と変わったら、全部を書き換える。足りないファイルを推測して足す仕組み（上の Closure・families など）の取りこぼしへの安全策
                    foreach (int i in dirty)
                    {
                        if (!oldByPath.TryGetValue(current[i].path, out Record was) || outputs[i] == was.output)
                            continue;
                        HashSet<string> now = Footprint(outputs[i]), before = Footprint(was.output);
                        if (!now.SetEquals(before))
                        {
                            // そのビヘイビアの中だけの名前（写し・中継メソッド）の差は、見逃す（#244）。
                            // partial のクラスの写しは、相手の部分のファイルに置くことがある。相手も書き換え直すので、書き換え直したファイルのどれかで宣言していればよい（#250）
                            if (dirtyMembers == null)
                            {
                                dirtyMembers = new HashSet<string>(StringComparer.Ordinal);
                                foreach (int d in dirty)
                                {
                                    dirtyMembers.UnionWith(LocalMembers(outputs[d]));
                                    if (oldByPath.TryGetValue(current[d].path, out Record dw))
                                        dirtyMembers.UnionWith(LocalMembers(dw.output));
                                }
                            }
                            HashSet<string> local = dirtyMembers;
                            bool Local(string name) => IsLocalFootprint(name, local, families) || IsKnownGenericCopy(name, oldByPath.Values) || handledCopies.Contains(name)
                                || IsInterfaceSlot(name, cache.pins)
                                || families.AllHoldersIn(name, dirty) || families.Unchanged(name, changedGenerated);
                            now.RemoveWhere(Local);
                            before.RemoveWhere(Local);
                        }
                        if (!now.SetEquals(before))
                        {
                            Restore();
                            string plus = now.Except(before).FirstOrDefault(), minus = before.Except(now).FirstOrDefault();
                            LastSummary = $"full (footprint changed: {current[i].path}{(plus != null ? " +" + plus : "")}{(minus != null ? " -" + minus : "")})";
                            return false;
                        }
                    }
                    // 書き換えを変えたファイル（dirty）の出力を、記録する。それ以外は、キャッシュのとおり
                    foreach (int i in dirty)
                    {
                        current[i].output = outputs[i];
                        current[i].entries = EntriesOf(current[i].output);
                        current[i].relowered = true;
                        current[i].warnings = RunWarnings(KeyOf(bindings, i));
                        current[i].notices = RunNotices(KeyOf(bindings, i));
                        current[i].classUses = lastUses.Where(u => u.User == current[i].path).Select(u => u.Tag).Distinct()
                            .OrderBy(t => t, StringComparer.Ordinal).ToArray();
                        current[i].reach = ReachOf(KeyOf(bindings, i));
                    }
                    break;
                }
                Restore();
                // 書き換え直すファイルを足し直すのは 5 回まで（#247 で材料を絞ったので、足し直す回が増えた）
                if (round >= 4)
                {
                    LastSummary = "full (generated classes keep changing)";
                    return false;
                }
                dirty.UnionWith(stale);
            }

            // 合わせた結果で、生成したクラスの定義が重なっていたり、なくなっていたりしたら（最初に使ったファイルが変わった、など）、全部を書き換える
            string broken = CheckGeneratedClasses(Enumerable.Range(0, n).Select(i => dirty.Contains(i) ? current[i].output : oldByPath[current[i].path].output));
            if (broken != null)
            {
                Restore();
                LastSummary = "full (" + broken + ")";
                return false;
            }

            ApplyCached(bindings, fields, original, current, oldByPath, dirty);

            // 印の表：書き換えなかったファイルの分を戻し、binding の番号を全体のものにする
            var keyIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                string raw = KeyOf(bindings, i);
                if (!keyIndex.ContainsKey(raw))
                    keyIndex[raw] = i;
            }
            SourceMap.RemapTreeIndices(key => keyIndex.TryGetValue(key, out int v) ? v : -1);
            for (int i = 0; i < n; i++)
                if (!dirty.Contains(i))
                    RestoreEntries(current[i], keyIndex);

            // 使われている普通のクラスの組を、今の組に直す（次の変更分だけのときに、前回と比べる。#243）
            for (int i = 0; i < n; i++)
                if (!dirty.Contains(i) && oldByPath.TryGetValue(current[i].path, out Record kept))
                {
                    current[i].classUses = kept.classUses;
                    current[i].reach = kept.reach;
                }
            Pins pins = cache.pins ?? new Pins();
            List<string> usedNow = current.Where(r => r.classUses != null).SelectMany(r => r.classUses).Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();
            pins.usedClasses = usedNow;
            pins.usedClassFiles = usedNow.Select(t => usedFileOf != null && usedFileOf.TryGetValue(t, out string f) ? f ?? "" : "").ToList();
            // 枠の中で振り直した型番号（#243）
            foreach (InterfaceLowering.NumberBlock b in lastBlockChanges ?? new List<InterfaceLowering.NumberBlock>())
                pins.Apply(b);
            Write(new Cache { version = CacheVersion, signature = signature, signatureRaw = signatureText, files = current, pins = pins });
            LastSummary = $"incremental (changed {changed.Count}, rewritten {dirty.Count}, run {order.Length}/{n})";
            _rewritten = Relowered(bindings, current);
            RestoreImplementationKeys(cache.pins);
            EmitDiagnostics(bindings, fields, current, context);
            return true;
        }

        private static readonly System.Text.RegularExpressions.Regex GeneratedDeclaration =
            new System.Text.RegularExpressions.Regex(@"\b(?:class|struct|interface|enum|delegate\s+\w+)\s+(__\w+)\b", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex GeneratedShape =
            new System.Text.RegularExpressions.Regex(@"\b(__Anon_\d+|__Tuple_\d+)\b", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// 足あと：書き換えた結果に出てくる、ほかのファイルとつながる名前の組。
        /// 普通のクラスの写し（__cls_）・匿名型とタプルのクラス（__Anon_・__Tuple_）・デリゲート（__dlg_・__dlgw_）・インタフェースの補助メソッド（__if_）と、
        /// ジェネリックの写し（SwBox__int・Max__float など、途中に __ を含む名前）。
        /// そのファイルの中だけの名前（__lambda_・__linq_・__co_ など。行の位置や、ファイルの中の番号が入る）は見ない
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex FootprintToken = new System.Text.RegularExpressions.Regex(
            @"\b(?:__(?:cls|Anon|Tuple|dlg|dlgw|if)_\w+|[A-Za-z]\w*?__\w+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static HashSet<string> Footprint(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (text != null)
                foreach (System.Text.RegularExpressions.Match m in FootprintToken.Matches(text))
                    set.Add(m.Value);
            return set;
        }

        /// <summary>
        /// 足あとの名前のうち、そのファイルの中だけのもの（#244）。そのファイルのクラスのメンバーとして宣言している
        ///   - 普通のクラスの写し（__cls_Counter__Add など）：使うビヘイビアの中に写す。前回の全部のときに使われていたクラスなら
        ///     （初めて使うクラスは、ここより前で全部にする）、ほかのファイルには効かない
        ///   - デリゲートの中継メソッド・受け渡しのフィールド（__dlg_K__lambda0__LocB・__dlg_K__p0 など）：SendCustomEvent で
        ///     名前の文字列を使ってそのビヘイビアを呼ぶので、ほかのファイルは名前を知らなくてよい
        /// 生成したクラスの写し（__cls___Anon_…・__cls___dlg_K…）は、そのクラスが前回の結果にあるときだけ（使うファイルは families でまとめて書き換える）。
        ///   - インタフェースの補助メソッド（__if_K__call など。#250）：呼び出しを書いたクラスの private static
        /// ジェネリックの写し（SwBox__int）・生成したクラスそのものの定義は、ここに入れない（写しは、宣言したファイルを書き換え直すときだけ別に見逃す）
        /// </summary>
        private static bool IsLocalFootprint(string name, HashSet<string> localMembers, GeneratedFamilies families)
        {
            if (!localMembers.Contains(name))
                return false;
            if (name.StartsWith("__cls___", StringComparison.Ordinal))
                return families.NamesIn(name).Count > 0;
            // インタフェースの補助メソッド（__if_K__call・__if_K__is・__if_K__as）：呼び出しを書いたクラスの中に private static で作り、
            // ほかのファイルからは呼ばない（#250）。基底と派生で名前が重なったときの名前の付け替え（#111）は、派生のファイルが材料に入り、
            // 宣言の名前が変わるので、材料のファイルの検査で書き換え直す
            return name.StartsWith("__cls_", StringComparison.Ordinal) || name.StartsWith("__dlg_", StringComparison.Ordinal)
                || name.StartsWith("__if_", StringComparison.Ordinal);
        }

        /// <summary>
        /// インタフェースのメソッドの引数・戻り値を受け渡す名前（Area__ret・Hit__int__p0。InterfaceNaming）で、覚えたインタフェースのメソッドのもの（#250）。
        /// 名前はシグネチャだけで決まり、実装するビヘイビアは呼ぶ側があるかどうかによらず持つので、呼ぶ側が増えても減っても、ほかのファイルは変わらない
        /// </summary>
        private static bool IsInterfaceSlot(string name, Pins pins)
        {
            if (pins == null)
                return false;
            foreach (string key in pins.helperKeys)
            {
                string signature = System.Text.RegularExpressions.Regex.Replace(key, @"__r\d+$", "");
                if (name == signature + "__ret" || System.Text.RegularExpressions.Regex.IsMatch(name, "^" + System.Text.RegularExpressions.Regex.Escape(signature) + @"__p\d+$"))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// ジェネリックのクラスの写しの名前（LocBox__int など）で、前回の結果のどこかで型として宣言しているもの（#244）。
        /// ほかのビヘイビアでもう使っている閉じた型を使い始める・やめるだけなら、写しの組は変わらない
        /// （組が変わるとき＝初めての型引数・最後の使いをやめたときは、宣言したファイルの写しの組の検査で全部にする）
        /// </summary>
        private static bool IsKnownGenericCopy(string name, IEnumerable<Record> previous)
        {
            if (name.StartsWith("__", StringComparison.Ordinal) || name.IndexOf("__", StringComparison.Ordinal) < 0)
                return false;
            var declaration = new System.Text.RegularExpressions.Regex(@"\b(?:class|struct)\s+" + System.Text.RegularExpressions.Regex.Escape(name) + @"\b");
            return previous.Any(r => r.output != null && r.output.IndexOf(name, StringComparison.Ordinal) >= 0 && declaration.IsMatch(r.output));
        }

        /// <summary>書き換えた結果で、生成したクラスでない型（ビヘイビアなど）のメンバーとして宣言しているメソッド・フィールド・プロパティの名前</summary>
        private static HashSet<string> LocalMembers(string text)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text))
                return names;
            SyntaxNode root = CSharpSyntaxTree.ParseText(text).GetRoot();
            foreach (TypeDeclarationSyntax type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (type.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal))
                    continue;
                foreach (MemberDeclarationSyntax member in type.Members)
                    switch (member)
                    {
                        case MethodDeclarationSyntax m:
                            names.Add(m.Identifier.ValueText);
                            break;
                        case PropertyDeclarationSyntax p:
                            names.Add(p.Identifier.ValueText);
                            break;
                        case BaseFieldDeclarationSyntax f:
                            foreach (VariableDeclaratorSyntax v in f.Declaration.Variables)
                                names.Add(v.Identifier.ValueText);
                            break;
                    }
            }
            return names;
        }

        /// <summary>ジェネリックメソッドの写し（クラスの名前.メソッドの名前。Pick__string など、名前の途中に __）</summary>
        private static HashSet<string> MethodCopyNames(string text) => new HashSet<string>(CSharpSyntaxTree.ParseText(text ?? "").GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => m.Parent is TypeDeclarationSyntax t && !t.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal)
                && !m.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal) && m.Identifier.ValueText.IndexOf("__", StringComparison.Ordinal) > 0)
            .Select(m => ((TypeDeclarationSyntax)m.Parent).Identifier.ValueText + "." + m.Identifier.ValueText), StringComparer.Ordinal);

        /// <summary>
        /// ジェネリックメソッドの写し（copy は「クラス.名前」）を、ほかのファイルの出力が呼んでいるか。
        /// 呼び出しは、ビヘイビアの中の写し（__cls_…_XUtil__Pick__int__引数の型）か、名前（Pick__int）で探す。
        /// 普通のクラスを使うビヘイビアは、そのクラスの写しをすべて持つので、写したメソッド（__cls_…）の中の呼び出しは数えない
        /// （その写しが要るかは、ほかのファイルで決まる）。同じクラスの、名前が長い写し（Pick__int__float など）とも読める名前も数えない。
        /// どちらも、書き換え直す側に倒す
        /// </summary>
        private static bool CopyUsedOutside(string copy, HashSet<string> copiesOfTheFile, List<string> outputs)
        {
            int dot = copy.IndexOf('.');
            string owner = copy.Substring(0, dot), name = copy.Substring(dot + 1), host = "_" + owner + "__" + name;
            List<string> longer = copiesOfTheFile.Where(c => c.StartsWith(owner + "." + name + "__", StringComparison.Ordinal))
                .Select(c => c.Substring(dot + 1)).ToList();
            bool Calls(string id)
            {
                string rest;
                if (id == name)
                    rest = id;
                else
                {
                    int at = id.StartsWith("__cls_", StringComparison.Ordinal) ? id.IndexOf(host, StringComparison.Ordinal) : -1;
                    if (at < 0)
                        return false;
                    rest = id.Substring(at + owner.Length + 3);
                    if (rest.Length > name.Length && !rest.Substring(name.Length).StartsWith("__", StringComparison.Ordinal))
                        return false;
                }
                return !longer.Any(l => rest.StartsWith(l, StringComparison.Ordinal) && (rest.Length == l.Length || rest.Substring(l.Length).StartsWith("__", StringComparison.Ordinal)));
            }
            foreach (string text in outputs)
            {
                if (text.IndexOf(name, StringComparison.Ordinal) < 0)
                    continue;
                foreach (IdentifierNameSyntax id in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>())
                    if (Calls(id.Identifier.ValueText)
                        && !id.Ancestors().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText.StartsWith("__cls_", StringComparison.Ordinal)))
                        return true;
            }
            return false;
        }

        /// <summary>
        /// 書き換えた結果で宣言している型・メンバーの名前（型の名前.メンバーの名前）。
        /// 生成した型（名前が __ で始まるもの）の中と、書き換えで作るメンバー（__lambda_FindAll_92 など。名前に行の位置が入るので、
        /// 生成した型の定義が上に入るとずれる）は見ない。普通のクラスのメソッドの写し（__cls_）は、位置によらない名前なので見る</summary>
        private static HashSet<string> DeclaredNames(string text)
        {
            bool Generated(string name) => name.StartsWith("__", StringComparison.Ordinal) && !name.StartsWith("__cls_", StringComparison.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            SyntaxNode root = CSharpSyntaxTree.ParseText(text ?? "").GetRoot();
            foreach (SyntaxNode n in root.DescendantNodes(n => !(n is BaseTypeDeclarationSyntax t) || !t.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal)))
            {
                string owner = (n.Parent as BaseTypeDeclarationSyntax)?.Identifier.ValueText;
                switch (n)
                {
                    case BaseTypeDeclarationSyntax t when !t.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal):
                        names.Add(t.Identifier.ValueText);
                        break;
                    case MethodDeclarationSyntax m when owner != null && !Generated(m.Identifier.ValueText):
                        names.Add(owner + "." + m.Identifier.ValueText + m.ParameterList.Parameters.Count);
                        break;
                    case PropertyDeclarationSyntax p when owner != null && !Generated(p.Identifier.ValueText):
                        names.Add(owner + "." + p.Identifier.ValueText);
                        break;
                    case FieldDeclarationSyntax f when owner != null:
                        foreach (VariableDeclaratorSyntax v in f.Declaration.Variables)
                            if (!Generated(v.Identifier.ValueText))
                                names.Add(owner + "." + v.Identifier.ValueText);
                        break;
                }
            }
            return names;
        }

        /// <summary>
        /// 生成した型（名前が __ で始まるもの）の定義が 2 つ以上あるか、匿名型・タプルのクラスを使っているのに定義がなければ、その理由（なければ null）。
        /// 匿名型・タプルのクラスは、最初に使ったファイルに置くので、変更分だけの書き換えで、置き場所がずれることがある
        /// </summary>
        internal static string CheckGeneratedClasses(IEnumerable<string> outputs)
        {
            var declared = new Dictionary<string, int>(StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (string text in outputs)
            {
                if (text == null || text.IndexOf("__", StringComparison.Ordinal) < 0)
                    continue;
                foreach (System.Text.RegularExpressions.Match m in GeneratedDeclaration.Matches(text))
                {
                    declared.TryGetValue(m.Groups[1].Value, out int count);
                    declared[m.Groups[1].Value] = count + 1;
                }
                foreach (System.Text.RegularExpressions.Match m in GeneratedShape.Matches(text))
                    used.Add(m.Groups[1].Value);
            }
            string twice = declared.Where(p => p.Value > 1).Select(p => p.Key).FirstOrDefault();
            if (twice != null)
                return "generated class declared twice: " + twice;
            string missing = used.FirstOrDefault(u => !declared.ContainsKey(u));
            return missing != null ? "generated class missing: " + missing : null;
        }

        /// <summary>最後の全部の書き換えのあと、変更分だけで書き換え直したファイル（パス）</summary>
        private static HashSet<string> Relowered(Array bindings, List<Record> current) =>
            new HashSet<string>(Enumerable.Range(0, current.Count).Where(i => current[i].relowered).Select(i => KeyOf(bindings, i)), StringComparer.Ordinal);

        /// <summary>書き換えなかった（キャッシュを使う）ファイルの tree・sourceText を、キャッシュの出力にする</summary>
        private static void ApplyCached(Array bindings, FieldInfoPair fields, List<SyntaxTree> original, List<Record> current,
            Dictionary<string, Record> oldByPath, HashSet<int> dirty)
        {
            for (int i = 0; i < current.Count; i++)
            {
                if (dirty.Contains(i))
                    continue;
                Record old = oldByPath[current[i].path];
                current[i].output = old.output;
                current[i].entries = old.entries;
                current[i].relowered = old.relowered;
                current[i].warnings = old.warnings ?? new List<WarningData>();
                current[i].notices = old.notices ?? new List<Notices.Candidate>();
                object b = bindings.GetValue(i);
                string text = old.output;
                // 前の書き換えで変わらなかったファイルは、元の tree のまま
                if (text == original[i].GetText().ToString())
                {
                    fields.Tree.SetValue(b, original[i]);
                    fields.SourceText?.SetValue(b, text);
                    continue;
                }
                SyntaxTree tree = CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)original[i].Options, original[i].FilePath, Encoding.UTF8);
                fields.Tree.SetValue(b, tree);
                fields.SourceText?.SetValue(b, text);
                // 書き換え後のソースの出力（デバッグ用）も、全部のときと同じく、書き換えたファイルを出す
                if (InterfaceLowering.DumpEnabled)
                    InterfaceLowering.Dump(b, text);
            }
        }

        // ---- 書き換えるファイルと、その周り -----------------------------------------------------

        private sealed class Indexes
        {
            public Dictionary<string, List<int>> DeclaredBy = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            public Dictionary<string, List<int>> BaseUsers = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            public Dictionary<string, List<int>> UsedBy = new Dictionary<string, List<int>>(StringComparer.Ordinal);

            private static void Add(Dictionary<string, List<int>> map, string key, int i)
            {
                if (!map.TryGetValue(key, out List<int> list))
                    map[key] = list = new List<int>();
                list.Add(i);
            }

            public static Indexes Build(List<Record> files)
            {
                var index = new Indexes();
                for (int i = 0; i < files.Count; i++)
                {
                    foreach (string d in files[i].declared) Add(index.DeclaredBy, d, i);
                    foreach (string b in files[i].bases) Add(index.BaseUsers, b, i);
                    foreach (string u in files[i].used) Add(index.UsedBy, u, i);
                }
                return index;
            }

            public IEnumerable<int> Declarers(string name) => DeclaredBy.TryGetValue(name, out List<int> l) ? l : Enumerable.Empty<int>();
            public IEnumerable<int> Basers(string name) => BaseUsers.TryGetValue(name, out List<int> l) ? l : Enumerable.Empty<int>();
            public IEnumerable<int> Users(string name) => UsedBy.TryGetValue(name, out List<int> l) ? l : Enumerable.Empty<int>();
        }

        /// <summary>
        /// 書き換えをやり直すファイル。変えたファイルと、その出力が変わりうるファイル：
        /// 宣言（本文以外）・基底・UdonSharpBehaviour 以外の型が変わったら、それを使うファイルと、基底に使うファイル。
        /// 使う型の名前が増減したら、その型を宣言するファイルと、それを基底にするファイル（インタフェースの使われ方などで、出力が変わる）
        /// </summary>
        private static HashSet<int> DirtySet(List<Record> current, List<int> changed, List<Record> removed,
            Dictionary<string, Record> oldByPath, Indexes index)
        {
            var dirty = new HashSet<int>(changed);
            void AddNames(IEnumerable<string> names, bool users)
            {
                foreach (string name in names)
                {
                    foreach (int k in index.Declarers(name)) dirty.Add(k);
                    foreach (int k in index.Basers(name)) dirty.Add(k);
                    if (users)
                        foreach (int k in index.Users(name)) dirty.Add(k);
                }
            }

            foreach (int i in changed)
            {
                Record now = current[i];
                if (!oldByPath.TryGetValue(now.path, out Record old))
                {
                    AddNames(now.declared, users: true);   // 新しいファイル
                    AddNames(now.used.Where(u => index.DeclaredBy.ContainsKey(u)), users: false);
                    continue;
                }
                bool shapeChanged = old.surface != now.surface || !old.declared.SequenceEqual(now.declared) || !old.bases.SequenceEqual(now.bases) || !now.behavioursOnly;
                if (shapeChanged)
                    AddNames(old.declared.Concat(now.declared).Distinct(StringComparer.Ordinal), users: true);
                var delta = old.used.Except(now.used, StringComparer.Ordinal).Concat(now.used.Except(old.used, StringComparer.Ordinal)).Where(u => index.DeclaredBy.ContainsKey(u));
                AddNames(delta, users: false);
            }
            foreach (Record r in removed)
                AddNames(r.declared, users: true);

            // 組の基底（Root）に置くもの（await X.ToUniTask() などの完了のイベント・受け取り券のメソッド・tween の確かめ・トークンの表の大きさ）は、
            // 組の全体の待ち・トークンの使い方で決まる。派生・partial のほかの部分で使い始める・やめると、基底のファイルの出力も変わるので、
            // それを使う（使っていた）ファイルを書き換えるときは、基底をたどった宣言のファイルも書き換え直す（#301）
            foreach (int i in changed)
            {
                oldByPath.TryGetValue(current[i].path, out Record old);
                if (UsesGroupWaits(current[i].used) || old != null && UsesGroupWaits(old.used))
                    AddBaseChain(current[i].bases.Concat(old?.bases ?? new string[0]));
            }
            foreach (Record r in removed)
                if (UsesGroupWaits(r.used))
                    AddBaseChain(r.bases);
            void AddBaseChain(IEnumerable<string> bases)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var names = new Queue<string>(bases);
                while (names.Count > 0)
                {
                    string name = names.Dequeue();
                    if (!seen.Add(name))
                        continue;
                    foreach (int k in index.Declarers(name))
                    {
                        dirty.Add(k);
                        foreach (string b in current[k].bases)
                            names.Enqueue(b);
                    }
                }
            }

            // 書き換え直すファイルから、さらに先へたどる：
            // - 派生クラス（基底と派生の、同じ名前の生成メソッドの名前を変えるため。#111）
            // - UdonSharpBehaviour 以外の型（普通のクラス・ジェネリッククラスなど）のファイルなら、それを使うファイルと、
            //   前回の書き換えの結果に、そのクラスのコピー（__cls_…_クラス名__…）を持つファイル
            //   （中身が使う側にコピーされる。デリゲートやインタフェースを通して、名前を書いていないファイルにも入る）
            Dictionary<string, List<int>> copies = CopiesByClass(current, oldByPath);
            var queue = new Queue<int>(dirty);
            while (queue.Count > 0)
            {
                Record r = current[queue.Dequeue()];
                foreach (string name in r.declared)
                {
                    foreach (int k in index.Basers(name))
                        if (dirty.Add(k))
                            queue.Enqueue(k);
                    if (r.behavioursOnly)
                        continue;
                    foreach (int k in index.Users(name))
                        if (dirty.Add(k))
                            queue.Enqueue(k);
                    if (copies.TryGetValue(name, out List<int> holders))
                        foreach (int k in holders)
                            if (dirty.Add(k))
                                queue.Enqueue(k);
                }
            }
            return dirty;
        }

        /// <summary>
        /// 組の基底の出力を変えうる名前（#301）：#290 の待ち（ToUniTask・LoadStringAsync・RequestSerializationAsync）、tween を止めるもの（同じ組の中の Kill などは、
        /// 基底に置く確かめのメソッドの呼び出しにする）、CancellationToken・SuppressCancellationThrow・OperationCanceledException（#305。トークンで終わるコルーチンがあると、基底の状態の表が大きくなる）
        /// </summary>
        private static readonly HashSet<string> GroupWaitNames = new HashSet<string>(ExternalWaits.Methods.Concat(new[]
        {
            "Kill", "Complete", "KillAll", "KillAllTweens",
            "CancellationToken", "CancellationTokenSource", "destroyCancellationToken", "GetCancellationTokenOnDestroy",
            "Token", "Cancel", "CancelAfter", "IsCancellationRequested", "ThrowIfCancellationRequested", "CreateLinkedTokenSource", "SuppressCancellationThrow", "OperationCanceledException",
        }), StringComparer.Ordinal);

        private static bool UsesGroupWaits(string[] used) => used != null && used.Any(GroupWaitNames.Contains);

        /// <summary>
        /// 生成したクラスのうち、それを使う全ファイルで中身・置き場所が決まるもの（匿名型 __Anon_・タプル __Tuple_・デリゲート __dlg_）と、
        /// それを前回の結果で使っているファイル
        /// </summary>
        private sealed class GeneratedFamilies
        {
            private static readonly string[] Prefixes = { "__Anon_", "__Tuple_", "__dlg_" };
            private static readonly System.Text.RegularExpressions.Regex Token =
                new System.Text.RegularExpressions.Regex(@"__\w+", System.Text.RegularExpressions.RegexOptions.Compiled);

            private readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<int>> _holders = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            /// <summary>前回の結果で、定義を置いているファイルの番号</summary>
            private readonly Dictionary<string, int> _home = new Dictionary<string, int>(StringComparer.Ordinal);
            private List<string> _outputs;

            public static GeneratedFamilies Build(List<Record> current, Dictionary<string, Record> oldByPath)
            {
                var f = new GeneratedFamilies();
                var outputs = current.Select(r => oldByPath.TryGetValue(r.path, out Record o) ? o.output : null).ToList();
                f._outputs = outputs;
                for (int i = 0; i < outputs.Count; i++)
                {
                    string text = outputs[i];
                    if (string.IsNullOrEmpty(text))
                        continue;
                    foreach (System.Text.RegularExpressions.Match m in GeneratedDeclaration.Matches(text))
                        if (Prefixes.Any(p => m.Groups[1].Value.StartsWith(p, StringComparison.Ordinal)))
                        {
                            f._names.Add(m.Groups[1].Value);
                            if (!f._home.ContainsKey(m.Groups[1].Value))
                                f._home[m.Groups[1].Value] = i;
                        }
                }
                if (f._names.Count == 0)
                    return f;
                for (int i = 0; i < outputs.Count; i++)
                    foreach (string name in f.NamesIn(outputs[i]))
                    {
                        if (!f._holders.TryGetValue(name, out List<int> list))
                            f._holders[name] = list = new List<int>();
                        list.Add(i);
                    }
                return f;
            }

            /// <summary>テキストが使っている（定義・参照・コピーの名前の中）生成クラスの名前</summary>
            public HashSet<string> NamesIn(string text)
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                if (string.IsNullOrEmpty(text) || _names.Count == 0)
                    return found;
                foreach (System.Text.RegularExpressions.Match m in Token.Matches(text))
                {
                    string token = m.Value;
                    Collect(token, found);
                    if (token.StartsWith("__cls_", StringComparison.Ordinal))
                        Collect(token.Substring("__cls_".Length), found);
                }
                return found;
            }

            // 名前は「__」で区切ってつなぐので、トークン全体と、「__」の前までの各部分を候補にする
            private void Collect(string token, HashSet<string> found)
            {
                if (_names.Contains(token))
                    found.Add(token);
                for (int at = token.IndexOf("__", 2, StringComparison.Ordinal); at > 0; at = token.IndexOf("__", at + 1, StringComparison.Ordinal))
                {
                    string head = token.Substring(0, at);
                    if (_names.Contains(head))
                        found.Add(head);
                }
            }

            /// <summary>names を前回の結果で使っているファイルのうち、except にないもの</summary>
            public HashSet<int> HoldersOf(IEnumerable<string> names, HashSet<int> except)
            {
                var result = new HashSet<int>();
                foreach (string name in names)
                    if (_holders.TryGetValue(name, out List<int> list))
                        foreach (int k in list)
                            if (!except.Contains(k))
                                result.Add(k);
                return result;
            }

            /// <summary>
            /// 名前が前回の結果にある生成クラス（とその写し・中継メソッド。__dlg_K・__cls___Anon_N__Eq など）を指していて、
            /// そのクラスを前回の結果で使っているファイルが、すべて書き換えに入っているか（#244）。
            /// 入っていれば、中身・置き場所は今回まとめて決め直しているので、足あとの差は見逃してよい（置き場所は CheckGeneratedClasses で見る）
            /// </summary>
            public bool AllHoldersIn(string name, HashSet<int> rewritten)
            {
                HashSet<string> names = NamesIn(name);
                return names.Count > 0 && HoldersOf(names, rewritten).Count == 0;
            }

            /// <summary>前回の結果で、name の定義を置いているファイルの番号（なければ -1）</summary>
            public int HomeOf(string name) => _home.TryGetValue(name, out int i) ? i : -1;

            /// <summary>名前が前回の結果にある生成クラスを指していて、そのどれも定義（中身・置き場所）が変わっていないか（#241）</summary>
            public bool Unchanged(string name, HashSet<string> changed)
            {
                HashSet<string> names = NamesIn(name);
                return names.Count > 0 && !names.Overlaps(changed);
            }

            /// <summary>
            /// names のうち、書き換えた結果（subset：番号の順の、ファイルの番号と出力）での定義（中身・置き場所）が、前回と違うもの（#241）。
            /// 置き場所は、それを使うファイルのうち番号のいちばん小さいファイル（U# に渡す順の最初）。前回の置き場所のファイルを材料に入れておけば、
            /// 使うファイルを全部入れなくても、置き場所は全部のときと同じになる（入っていないときは、違うとみなす）
            /// </summary>
            public HashSet<string> ChangedDefinitions(IEnumerable<string> names, List<(int Index, string Text)> subset)
            {
                var changed = new HashSet<string>(StringComparer.Ordinal);
                // ファイルごとに、生成したクラスの定義（名前 → 定義のテキスト）を 1 回だけ解析して作る（#253。前は名前ごとに木をたどり直していた）
                var parsed = new Dictionary<int, Dictionary<string, string>>();
                Dictionary<string, string> DefinitionsOf(int i, string text)
                {
                    if (!parsed.TryGetValue(i, out Dictionary<string, string> defs))
                        parsed[i] = defs = Definitions(text);
                    return defs;
                }
                // 定義を書いているかの下見（正規表現。構文の定義はすべて当たる）。当たらないファイルは解析しない
                var declared = new Dictionary<int, HashSet<string>>();
                HashSet<string> DeclaredIn(int i, string text)
                {
                    if (!declared.TryGetValue(i, out HashSet<string> set))
                    {
                        set = new HashSet<string>(StringComparer.Ordinal);
                        if (!string.IsNullOrEmpty(text))
                            foreach (System.Text.RegularExpressions.Match m in GeneratedDeclaration.Matches(text))
                                set.Add(m.Groups[1].Value);
                        declared[i] = set;
                    }
                    return set;
                }
                string DefinitionIn(int i, string text, string name) =>
                    DeclaredIn(i, text).Contains(name) && DefinitionsOf(i, text).TryGetValue(name, out string d) ? d : null;
                foreach (string name in names)
                {
                    int home = HomeOf(name);
                    string before = home >= 0 ? DefinitionIn(-1 - home, _outputs[home], name) : null;
                    (int Index, string Text) now = subset.FirstOrDefault(s => s.Text != null && DefinitionIn(s.Index, s.Text, name) != null);
                    string after = now.Text != null ? DefinitionIn(now.Index, now.Text, name) : null;
                    if (before == null || after == null || now.Index != home || before != after)
                        changed.Add(name);
                }
                return changed;
            }

            // 名前が __ で始まる型の定義（同じ名前が複数あれば最初のもの。前の FirstOrDefault と同じ）
            private static Dictionary<string, string> Definitions(string text)
            {
                var defs = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (BaseTypeDeclarationSyntax t in CSharpSyntaxTree.ParseText(text ?? "").GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                    if (t.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal) && !defs.ContainsKey(t.Identifier.ValueText))
                        defs[t.Identifier.ValueText] = t.ToString();
                return defs;
            }
        }

        /// <summary>
        /// 書き換え直したファイル（dirty）の中の、生成したクラス（名前が __ で始まるもの）の定義が、前回と変わったものについて、
        /// そのコピー（__cls_クラス名__…）を、前回の結果に持つファイル（dirty 以外）。生成したクラスの中身は、ほかのファイルでの使われ方
        /// （値で比べる補助メソッドなど）で変わり、コピーは使う側の Behaviour の中に入るため
        /// </summary>
        private static HashSet<int> StaleCopyHolders(HashSet<int> dirty, Dictionary<int, string> outputs, List<Record> current,
            Dictionary<string, Record> oldByPath, Dictionary<string, List<int>> copies)
        {
            var before = new Dictionary<string, string>(StringComparer.Ordinal);
            var after = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (int i in dirty)
            {
                if (oldByPath.TryGetValue(current[i].path, out Record old))
                    GeneratedDefinitions(old.output, before);
                GeneratedDefinitions(outputs[i], after);
            }
            var stale = new HashSet<int>();
            foreach (string name in before.Keys.Union(after.Keys))
            {
                if (before.TryGetValue(name, out string x) && after.TryGetValue(name, out string y) && x == y)
                    continue;
                if (copies.TryGetValue(name, out List<int> holders))
                    foreach (int k in holders)
                        if (!dirty.Contains(k))
                            stale.Add(k);
            }
            return stale;
        }

        /// <summary>テキストの中の、生成したクラスの定義（宣言から、次の生成したクラスの宣言か、行の終わりまで。生成したクラスは 1 行に並べて置く）</summary>
        private static void GeneratedDefinitions(string text, Dictionary<string, string> into)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("class __", StringComparison.Ordinal) < 0)
                return;
            var matches = GeneratedDeclaration.Matches(text);
            for (int m = 0; m < matches.Count; m++)
            {
                int start = matches[m].Index;
                int end = m + 1 < matches.Count ? matches[m + 1].Index : text.Length;
                int newline = text.IndexOf('\n', start);
                if (newline >= 0 && newline < end)
                    end = newline;
                into[matches[m].Groups[1].Value] = text.Substring(start, end - start);
            }
        }

        private static readonly System.Text.RegularExpressions.Regex CopyName =
            new System.Text.RegularExpressions.Regex(@"__cls_(\w+?)__", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// クラスの名前 → 前回の書き換えの結果に、そのクラスのコピーを持つファイル。コピーの名前は __cls_名前空間_クラス名__メソッド
        /// （ClassLowering）なので、「_」で区切った末尾のどの部分も、クラスの名前の候補にする（名前空間やクラス名の「_」のため。多めに拾う側）
        /// </summary>
        private static Dictionary<string, List<int>> CopiesByClass(List<Record> current, Dictionary<string, Record> oldByPath)
        {
            var map = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < current.Count; i++)
            {
                if (!oldByPath.TryGetValue(current[i].path, out Record old) || old.output == null || old.output.IndexOf("__cls_", StringComparison.Ordinal) < 0)
                    continue;
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (System.Text.RegularExpressions.Match m in CopyName.Matches(old.output))
                {
                    string[] parts = m.Groups[1].Value.Split('_');
                    for (int j = 0; j < parts.Length; j++)
                        names.Add(string.Join("_", parts, j, parts.Length - j));
                }
                foreach (string name in names)
                {
                    if (!map.TryGetValue(name, out List<int> list))
                        map[name] = list = new List<int>();
                    list.Add(i);
                }
            }
            return map;
        }

        /// <summary>
        /// 書き換えに必要なファイル：dirty が使う型を宣言するファイル・部分クラス・基底に使う派生（前向き）と、
        /// dirty 自身が宣言する型を使うファイル（後ろ向き）と、そのファイルの前向き。
        /// 前は、前向きでたどったファイル（使う型を宣言したファイル）の型を使うファイルも、すべて入れていた（使われ方で出力が変わるもののため）。
        /// それらは、覚えた値（型番号・補助メソッドの名前・使われている普通のクラスの組）、生成クラスの定義の比べ（#241）、
        /// インタフェースの実装クラス（前向きの派生）、ジェネリックの型を使うファイル（下）で扱うようになったので、外した（#247）
        /// </summary>
        private static HashSet<int> Closure(HashSet<int> dirty, List<Record> files, Indexes index, Pins pins = null)
        {
            HashSet<int> Forward(IEnumerable<int> seeds)
            {
                var set = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (int s in seeds)
                    if (set.Add(s))
                        queue.Enqueue(s);
                while (queue.Count > 0)
                {
                    Record y = files[queue.Dequeue()];
                    void Add(IEnumerable<int> l)
                    {
                        foreach (int k in l)
                            if (set.Add(k))
                                queue.Enqueue(k);
                    }
                    foreach (string u in y.used) Add(index.Declarers(u));
                    foreach (string d in y.declared)
                    {
                        Add(index.Declarers(d));
                        Add(index.Basers(d));
                    }
                }
                return set;
            }

            HashSet<int> set1 = Forward(dirty);
            var users = new HashSet<int>();
            foreach (int i in dirty)
                foreach (string d in files[i].declared)
                    foreach (int k in index.Users(d))
                        users.Add(k);
            set1.UnionWith(users);
            HashSet<int> set2 = Forward(set1);

            // 呼び出しの補助メソッドは、同じシグネチャの、別のインタフェースのメソッドとも共有し、その実装クラスにも振り分ける。
            // 入れたインタフェースと補助メソッドを共有するインタフェースのファイルも入れる（実装クラスは、前向きでたどる）
            // ジェネリックの型の写しは、使う側が書いた型引数ごとに作るので、入れたファイルが宣言するジェネリックの型を使うファイルも入れる
            Dictionary<string, HashSet<string>> partners = SharedHelperPartners(pins);
            while (true)
            {
                var more = new List<int>();
                foreach (int i in set2)
                {
                    foreach (string d in files[i].declared)
                        if (partners.TryGetValue(d, out HashSet<string> others))
                            foreach (string other in others)
                                foreach (int k in index.Declarers(other))
                                    if (!set2.Contains(k))
                                        more.Add(k);
                    foreach (string g in files[i].generics ?? Array.Empty<string>())
                        foreach (int k in index.Users(g))
                            if (!set2.Contains(k))
                                more.Add(k);
                }
                if (more.Count == 0)
                    return set2;
                set2 = Forward(set2.Concat(more));
            }
        }

        /// <summary>インタフェースの名前 → 補助メソッドを共有する、ほかのインタフェースの名前（覚えた補助メソッドの名前から）</summary>
        private static Dictionary<string, HashSet<string>> SharedHelperPartners(Pins pins)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            if (pins == null)
                return result;
            var byHelper = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (int i = 0; i < pins.methodKeys.Count && i < pins.helperKeys.Count; i++)
            {
                string owner = InterfaceNameOf(pins.methodKeys[i]);
                if (owner == null)
                    continue;
                if (!byHelper.TryGetValue(pins.helperKeys[i], out HashSet<string> set))
                    byHelper[pins.helperKeys[i]] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(owner);
            }
            foreach (HashSet<string> group in byHelper.Values)
            {
                if (group.Count < 2)
                    continue;
                foreach (string a in group)
                {
                    if (!result.TryGetValue(a, out HashSet<string> set))
                        result[a] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.UnionWith(group.Where(b => b != a));
                }
            }
            return result;
        }

        /// <summary>MethodKey（「名前空間.IFoo.Bar(int)->int」）から、インタフェースの名前（IFoo）。ジェネリックの型引数は除く</summary>
        private static string InterfaceNameOf(string methodKey)
        {
            int paren = methodKey.IndexOf('(');
            string head = paren >= 0 ? methodKey.Substring(0, paren) : methodKey;
            int lastDot = head.LastIndexOf('.');
            if (lastDot <= 0)
                return null;
            string type = head.Substring(0, lastDot);
            int lt = type.IndexOf('<');
            if (lt >= 0)
                type = type.Substring(0, lt);
            int dot = type.LastIndexOf('.');
            return dot >= 0 ? type.Substring(dot + 1) : type;
        }

        // ---- ファイルの下調べ -----------------------------------------------------------------

        /// <summary>最後の書き換えで、そのファイルの UdonSharpBehaviour が使った普通のクラス（#243）</summary>
        private static string[] UsesOf(string path) => CollectedUses == null ? Array.Empty<string>()
            : CollectedUses.Where(u => u.User == path).Select(u => u.Tag).Distinct().OrderBy(t => t, StringComparer.Ordinal).ToArray();

        private static List<Record> Analyze(Array bindings, List<SyntaxTree> original, Cache cache)
        {
            var oldByPath = cache?.files.ToDictionary(r => r.path, StringComparer.Ordinal);
            var result = new List<Record>(bindings.Length);
            string[] keys = UniqueKeys(bindings);
            for (int i = 0; i < bindings.Length; i++)
            {
                string path = keys[i];
                string text = original[i].GetText().ToString();
                string hash = Hash(text);
                // 内容が同じなら、前回の下調べを使い回す（書き換えたあとの出力は、あとで入れる）
                if (oldByPath != null && oldByPath.TryGetValue(path, out Record old) && old.hash == hash)
                {
                    result.Add(new Record { path = path, hash = hash, surface = old.surface, declared = old.declared, generics = old.generics, used = old.used, bases = old.bases, classUses = old.classUses, reach = old.reach, behavioursOnly = old.behavioursOnly, declaresInterface = old.declaresInterface });
                    continue;
                }
                result.Add(Describe(path, hash, original[i]));
            }
            MarkBehavioursOnly(result, original);
            return result;
        }

        private static Record Describe(string path, string hash, SyntaxTree tree)
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            var bases = new HashSet<string>(StringComparer.Ordinal);
            foreach (SyntaxNode n in tree.GetRoot().DescendantNodes())
            {
                switch (n)
                {
                    case BaseTypeDeclarationSyntax t:
                        declared.Add(t.Identifier.ValueText);
                        if (t.BaseList != null)
                            foreach (BaseTypeSyntax b in t.BaseList.Types)
                                foreach (SimpleNameSyntax id in b.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
                                    bases.Add(id.Identifier.ValueText);
                        break;
                    case DelegateDeclarationSyntax d:
                        declared.Add(d.Identifier.ValueText);
                        break;
                    // 拡張メソッド（v.Same()）は、呼ぶ側にクラスの名前が出ないので、メソッドの名前も宣言として扱う（#248。呼ぶ側の材料に、宣言したファイルを入れる）
                    case MethodDeclarationSyntax m when m.ParameterList.Parameters.Count > 0
                        && m.ParameterList.Parameters[0].Modifiers.Any(t => t.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.ThisKeyword)):
                        declared.Add(m.Identifier.ValueText);
                        break;
                    case SimpleNameSyntax s:
                        used.Add(s.Identifier.ValueText);
                        break;
                }
            }
            return new Record
            {
                path = path,
                hash = hash,
                surface = Hash(Surface(tree.GetRoot())),
                declared = declared.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                used = used.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                bases = bases.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                declaresInterface = tree.GetRoot().DescendantNodes().OfType<InterfaceDeclarationSyntax>().Any(),
                generics = tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().Where(t => t.TypeParameterList != null)
                    .Select(t => t.Identifier.ValueText).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            };
        }

        /// <summary>メンバーの宣言だけの文字列（メソッドの本文・式本体・初期値は、空にする。空白・コメントも見ない）</summary>
        private static string Surface(SyntaxNode root)
        {
            var sb = new StringBuilder();
            var stack = new Stack<SyntaxNodeOrToken>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                SyntaxNodeOrToken item = stack.Pop();
                if (item.IsToken)
                {
                    sb.Append(item.AsToken().Text).Append(' ');
                    continue;
                }
                SyntaxNode node = item.AsNode();
                if (node is BlockSyntax || node is ArrowExpressionClauseSyntax || node is EqualsValueClauseSyntax)
                {
                    sb.Append("{} ");
                    continue;
                }
                foreach (SyntaxNodeOrToken child in node.ChildNodesAndTokens().Reverse())
                    stack.Push(child);
            }
            return sb.ToString();
        }

        /// <summary>宣言した型がすべて UdonSharpBehaviour の派生（クラス）のファイル。本文を直しても、ほかのファイルの出力に出ない</summary>
        private static void MarkBehavioursOnly(List<Record> files, List<SyntaxTree> original)
        {
            // 名前だけで、UdonSharpBehaviour の派生を決める（同じ名前の型が複数あっても、広めに見る側）
            var behaviours = new HashSet<string>(StringComparer.Ordinal) { "UdonSharpBehaviour" };
            var declaredBases = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (Record r in files)
                foreach (string d in r.declared)
                    declaredBases[d] = new HashSet<string>(r.bases, StringComparer.Ordinal);
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var pair in declaredBases)
                    if (!behaviours.Contains(pair.Key) && pair.Value.Overlaps(behaviours))
                    {
                        behaviours.Add(pair.Key);
                        grew = true;
                    }
            }
            for (int i = 0; i < files.Count; i++)
            {
                Record r = files[i];
                bool all = r.declared.Length > 0 && r.declared.All(behaviours.Contains);
                // クラス以外（インタフェース・デリゲート・構造体・列挙型）を宣言するファイルは、広く見る
                if (all)
                    all = original[i].GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().All(t => t is ClassDeclarationSyntax)
                        && !original[i].GetRoot().DescendantNodes().OfType<DelegateDeclarationSyntax>().Any();
                r.behavioursOnly = all;
            }
        }

        // ---- 全部を書き換えたあとの保存 -------------------------------------------------------

        /// <summary>全部を書き換えたあとに、キャッシュを作る</summary>
        internal static void Store(Array bindings, List<SyntaxTree> original, List<SyntaxTree> lowered, object context = null)
        {
            // アップロード時のビルドの結果は、エディターでのコンパイル用のキャッシュにしない
            if (SubsetMode || !Enabled || IsUploadBuild(context))
                return;
            try
            {
                var empty = new Cache { version = CacheVersion, signature = null };
                List<Record> files = Analyze(bindings, original, empty);
                for (int i = 0; i < files.Count; i++)
                {
                    files[i].output = lowered[i].GetText().ToString();
                    files[i].entries = EntriesOf(files[i].output);
                    files[i].warnings = RunWarnings(KeyOf(bindings, i));
                    files[i].notices = RunNotices(KeyOf(bindings, i));
                    files[i].classUses = UsesOf(KeyOf(bindings, i));
                    files[i].reach = ReachOf(KeyOf(bindings, i));
                }
                string rawSignature = Signature(original);
                Write(new Cache { version = CacheVersion, signature = Hash(rawSignature), signatureRaw = rawSignature, files = files, pins = CollectedPins ?? new Pins() });
                MarkLaunchDone();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[UdonSharpPlus] " + Loc.T("書き換えのキャッシュを作れませんでした：", "Could not write the lowering cache: ") + e.Message);
            }
        }

        // ---- 警告・注意 ------------------------------------------------------------------------

        // 直前の書き換え（全部か、一部のファイルだけ）で出した（出すはずの）警告・注意。ファイルのパスごと
        private static Dictionary<string, List<WarningData>> _runWarnings;
        private static Dictionary<string, List<Notices.Candidate>> _runNotices;

        /// <summary>書き換え（InterfaceLowering.ProcessCore）が、出した（一部のファイルだけのときは、出すはずの）警告と注意を知らせる</summary>
        internal static void RecordDiagnostics(IReadOnlyList<string> paths, List<(int Tree, int Line, int Character, string Text)> warnings, List<Notices.Candidate> notices)
        {
            string PathAt(int i) => i >= 0 && i < paths.Count ? (paths[i] ?? "#" + i).Replace('\\', '/') : "";
            var w = new Dictionary<string, List<WarningData>>(StringComparer.Ordinal);
            foreach (var x in warnings)
            {
                string key = PathAt(x.Tree);
                if (!w.TryGetValue(key, out var list))
                    w[key] = list = new List<WarningData>();
                list.Add(new WarningData { line = x.Line, character = x.Character, text = x.Text });
            }
            var n = new Dictionary<string, List<Notices.Candidate>>(StringComparer.Ordinal);
            foreach (Notices.Candidate c in notices)
            {
                string key = c.FilePath ?? "";
                if (!n.TryGetValue(key, out var list))
                    n[key] = list = new List<Notices.Candidate>();
                list.Add(c);
            }
            _runWarnings = w;
            _runNotices = n;
        }

        private static List<WarningData> RunWarnings(string path) =>
            _runWarnings != null && _runWarnings.TryGetValue(path, out var list) ? list : new List<WarningData>();

        private static List<Notices.Candidate> RunNotices(string path) =>
            _runNotices != null && _runNotices.TryGetValue(path, out var list) ? list : new List<Notices.Candidate>();

        /// <summary>
        /// 変更分だけで書き換えたとき、全部のときと同じ警告・注意を出す（書き換えたファイルは今回の分、前回の結果を使ったファイルはキャッシュの分）。
        /// 出さないと、コンパイルのたびにコンソールが消える設定で、前回の結果を使ったファイルの警告・注意が見えなくなる
        /// </summary>
        private static void EmitDiagnostics(Array bindings, FieldInfoPair fields, List<Record> current, object context)
        {
            System.Reflection.MethodInfo add = context != null ? UdonSharpInternals.AddDiagnosticWithLocation : null;
            object warning = add != null ? Enum.Parse(UdonSharpInternals.DiagnosticSeverity, "Warning") : null;
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i].warnings == null || current[i].warnings.Count == 0)
                    continue;
                var tree = (SyntaxTree)fields.Tree.GetValue(bindings.GetValue(i));
                foreach (WarningData w in current[i].warnings)
                {
                    if (add != null)
                        add.Invoke(context, new[] { warning, LocationAt(tree, w.line, w.character), w.text });
                    else
                        Debug.LogWarning(w.text);
                }
            }
            Notices.Emit(current.Where(r => r.notices != null).SelectMany(r => r.notices));
        }

        private static Location LocationAt(SyntaxTree tree, int line, int character)
        {
            var lines = tree.GetText().Lines;
            if (line < 0 || line >= lines.Count)
                return Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(0, 0));
            var l = lines[line];
            return Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(l.Start + Math.Min(character, l.End - l.Start), 0));
        }

        // ---- 印の表 ---------------------------------------------------------------------------

        private static List<EntryData> EntriesOf(string output)
        {
            return SourceMap.EntriesIn(output).Select(p => new EntryData
            {
                id = p.Key,
                fileKey = p.Value.FileKey,
                line = p.Value.Line,
                character = p.Value.Character,
                className = p.Value.ClassName,
                memberName = p.Value.MemberName,
                inPlace = p.Value.InPlace,
            }).ToList();
        }

        private static void RestoreEntries(Record record, Dictionary<string, int> keyIndex)
        {
            foreach (EntryData e in record.entries)
                SourceMap.AddRestored(e.id, new SourceMap.Entry
                {
                    TreeIndex = e.fileKey != null && keyIndex.TryGetValue(e.fileKey, out int v) ? v : -1,
                    FileKey = e.fileKey,
                    Line = e.line,
                    Character = e.character,
                    ClassName = e.className,
                    MemberName = e.memberName,
                    InPlace = e.inPlace,
                });
        }

        // ---- キャッシュのファイル --------------------------------------------------------------

        private static Cache Read()
        {
            try
            {
                string path = CachePathOverride ?? CachePath;
                if (!File.Exists(path))
                {
                    _readError = "missing " + Path.GetFullPath(path);
                    return null;
                }
                Cache cache = JsonUtility.FromJson<Cache>(File.ReadAllText(path, Encoding.UTF8));
                if (cache?.files == null)
                    _readError = "empty (" + new FileInfo(path).Length + " bytes)";
                return cache?.files == null ? null : cache;
            }
            catch (Exception e)
            {
                _readError = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        private static string _readError;

        private static void Write(Cache cache)
        {
            string path = CachePathOverride ?? CachePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(cache), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temp, path);
        }

        /// <summary>
        /// 署名（Signature）のどこが違うかを 1 行で（#236）。署名は「キャッシュの形の版|Unity|SDK|このパッケージの版|このパッケージの dll の時刻|
        /// プリプロセッサのシンボル|参照する dll の一覧（名前:大きさ:時刻;…）」。前は ; で区切っていたので、シンボルの一覧ごと出て長かった
        /// </summary>
        internal static string FirstDifference(string a, string b)
        {
            if (a == null || b == null)
                return "?";
            string[] x = a.Split('|'), y = b.Split('|');
            if (x.Length != 7 || y.Length != 7)
                return "signature format";
            string[] labels = { "cache format", "Unity", "VRChat SDK", "UdonSharp Plus" };
            for (int i = 0; i < labels.Length; i++)
                if (x[i] != y[i])
                    return $"{labels[i]} {x[i]} -> {y[i]}";
            if (x[4] != y[4])
                return "UdonSharp Plus rebuilt";

            string List(IEnumerable<string> items, string sign)
            {
                var all = items.ToList();
                return string.Join(" ", all.Take(3).Select(s => sign + s)) + (all.Count > 3 ? $" (+{all.Count - 3} more)" : "");
            }
            if (x[5] != y[5])
            {
                // アセンブリごとのシンボルの組（/ で区切り、中は , で区切る）。増えた・減ったシンボルだけを出す
                var before = new HashSet<string>(x[5].Split('/', ',').Where(s => s.Length > 0), StringComparer.Ordinal);
                var after = new HashSet<string>(y[5].Split('/', ',').Where(s => s.Length > 0), StringComparer.Ordinal);
                string added = List(after.Except(before).OrderBy(s => s, StringComparer.Ordinal), "+");
                string removed = List(before.Except(after).OrderBy(s => s, StringComparer.Ordinal), "-");
                string change = (added + " " + removed).Trim();
                return "defines " + (change.Length > 0 ? change : "changed per assembly");
            }
            if (x[6] != y[6])
            {
                Dictionary<string, string> Parts(string s) => s.Split(';').Where(p => p.Length > 0)
                    .GroupBy(p => p.Split(':')[0]).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                Dictionary<string, string> before = Parts(x[6]), after = Parts(y[6]);
                var names = before.Keys.Union(after.Keys).Where(k => !before.TryGetValue(k, out string p) || !after.TryGetValue(k, out string q) || p != q)
                    .OrderBy(k => k, StringComparer.Ordinal);
                return "assemblies changed: " + List(names, "");
            }
            return "?";
        }

        private static string KeyOf(Array bindings, int i) =>
            (UdonSharpInternals.BindingFilePath?.GetValue(bindings.GetValue(i)) as string)?.Replace('\\', '/') ?? "#" + i;

        /// <summary>binding ごとのキー（パス）。U# が同じファイルを 2 つ入れていることがあるので、2 つ目からは印を付けて別にする</summary>
        private static string[] UniqueKeys(Array bindings)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new string[bindings.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                string key = KeyOf(bindings, i);
                seen.TryGetValue(key, out int count);
                seen[key] = count + 1;
                keys[i] = count == 0 ? key : key + "#dup" + count;
            }
            return keys;
        }

        private static string Hash(string text)
        {
            using (SHA1 sha = SHA1.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>書き換えの結果が変わりうるものの版：Unity・SDK・このパッケージ・参照するアセンブリ（プロジェクトのエディターのアセンブリは除く）</summary>
        // Unity の API（パッケージの版など）はメインスレッドからしか呼べないので、読み込み時に控える（書き換えはワーカースレッドで動く）
        private static string _versions = "";

        /// <summary>Unity・SDK・このパッケージの版（U# のプログラムの指紋にも入れる。#234）</summary>
        internal static string Versions => _versions;

        [InitializeOnLoadMethod]
        private static void CaptureVersions()
        {
            try
            {
                _launchDone = SessionState.GetBool(LaunchKey, false);
                LogEnabled = EditorPrefs.GetBool("UdonSharpPlus.IncrementalLog", false);
                EditorApplication.update += FlushLaunch;
                Application.logMessageReceived += OnLog;
                var assembly = typeof(IncrementalLowering).Assembly;
                _versions = Application.unityVersion + "|" + UdonSharpInterfacePatch.SdkVersion() + "|"
                    + PackageJson.VersionOf(assembly) + "|" + new FileInfo(assembly.Location).LastWriteTimeUtc.Ticks;
            }
            catch (Exception)
            {
                _versions = "?" + DateTime.UtcNow.Ticks;   // 取れなければ、毎回違う署名にして、使わない
            }
        }

        /// <summary>U# のアップロード時のビルド（CompilationContext.Options.IsEditorBuild が false）か。分からなければ false</summary>
        internal static bool IsUploadBuild(object context)
        {
            try
            {
                object options = context?.GetType().GetProperty("Options")?.GetValue(context);
                return options?.GetType().GetProperty("IsEditorBuild")?.GetValue(options) is bool editor && !editor;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Signature(List<SyntaxTree> original)
        {
            var sb = new StringBuilder();
            sb.Append(CacheVersion).Append('|').Append(_versions).Append('|');
            // プリプロセッサのシンボル（UNITY_EDITOR など。アセンブリごとに違うので、全部の組）
            var defines = new SortedSet<string>(StringComparer.Ordinal);
            foreach (SyntaxTree tree in original)
                if (tree.Options is CSharpParseOptions parse)
                    defines.Add(string.Join(",", parse.PreprocessorSymbolNames.OrderBy(d => d, StringComparer.Ordinal)));
            sb.Append(string.Join("/", defines)).Append('|');
            // 参照の一覧は、読み込まれているアセンブリ全部なので、Unity が途中で読み込むツール（Bee など）で、呼ぶたびに変わる。
            // 書き換えに関係するもの（プロジェクトのスクリプト・パッケージの dll）だけを、名前の順に入れる。Unity 本体の dll は、Unity の版で見る
            var parts = new SortedSet<string>(StringComparer.Ordinal);
            foreach (MetadataReference r in (IEnumerable<MetadataReference>)UdonSharpInternals.GetMetadataReferences.Invoke(null, null))
            {
                string file = (r as PortableExecutableReference)?.FilePath;
                if (file == null)
                    continue;
                string normalized = file.Replace('\\', '/');
                string name = Path.GetFileName(normalized);
                bool script = normalized.Contains("/Library/ScriptAssemblies/");
                bool package = normalized.Contains("/Library/PackageCache/") || normalized.Contains("/Packages/") || normalized.Contains("/Assets/");
                if (!script && !package)
                    continue;
                // プロジェクトのスクリプトからできたアセンブリのうち、エディター・テストのものは、書き換えに関係しない（編集のたびに変わる）
                if (script && (name.Contains("Editor") || name.Contains("Test")) && name != "UdonSharpPlus.Editor.dll")
                    continue;
                var info = new FileInfo(file);
                parts.Add(name + ":" + (info.Exists ? info.Length : 0) + ":" + (info.Exists ? info.LastWriteTimeUtc.Ticks : 0));
            }
            foreach (string part in parts)
                sb.Append(part).Append(';');
            return sb.ToString();
        }
    }
}
