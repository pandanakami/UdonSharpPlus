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
    /// - 関係するファイルが多いとき（6 割以上）・書き換えでエラーが出たときも、全部を書き換える
    /// 生成するクラス（匿名型・タプルなど）を置くファイルは、全体のときと変わることがある（正しく動くコードにはなる）。
    /// 確かめるとき（メニューの Verify）は、全体も書き換えて、違いを数える
    /// </summary>
    internal static class IncrementalLowering
    {
        private const int CacheVersion = 1;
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
        private sealed class Record
        {
            public string path;
            public string hash;       // 元のソースのハッシュ
            public string surface;    // 元のソースの、メンバーの宣言だけ（本文・初期値を除く）のハッシュ
            public string output;     // 書き換えたあとのソース
            public string[] declared; // 宣言した型の名前
            public string[] used;     // 使っている名前
            public string[] bases;    // 基底の型の名前
            public bool behavioursOnly;
            public bool relowered;    // 最後の全部の書き換えのあと、変更分だけで書き換え直した（U# のエラーは、本当のエラー）
            public List<EntryData> entries = new List<EntryData>();
        }

        [Serializable]
        private sealed class Cache
        {
            public int version;
            public string signature;
            public string signatureRaw;   // 署名の元（版が合わなかったとき、どこが違うかを出すため）
            public List<Record> files = new List<Record>();
        }

        // ---- 使うか ----------------------------------------------------------------------

        internal static bool Enabled => EnabledOverride ?? UdonSharpPlusSettings.IncrementalCompile;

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
            try
            {
                string path = CachePathOverride ?? CachePath;
                if (File.Exists(path))
                    File.Delete(path);
                _launchDone = false;
                _launchDirty = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[UdonSharpPlus] " + e.Message);
            }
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
                bool done = TryProcessCore(bindings, fields, original, runSubset);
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

        private static bool TryProcessCore(Array bindings, FieldInfoPair fields, List<SyntaxTree> original, Action<Array> runSubset)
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
            HashSet<int> dirty = DirtySet(current, changed, removed, oldByPath, index);

            if (dirty.Count == 0)
            {
                // 何も変わっていない。全部、キャッシュのまま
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
                    Write(new Cache { version = CacheVersion, signature = signature, signatureRaw = signatureText, files = current });
                LastSummary = "incremental (nothing to rewrite)";
                _rewritten = Relowered(bindings, current);
                return true;
            }

            HashSet<int> closure = Closure(dirty, current, index);
            if (closure.Count * 10 > n * 6)
            {
                LastSummary = $"full (closure {closure.Count}/{n} is too large)";
                return false;
            }

            // 一部のファイルだけを書き換える。bindings の tree・sourceText は、そのファイルのものを書き換える
            int[] order = closure.OrderBy(i => i).ToArray();
            Array sub = Array.CreateInstance(bindings.GetType().GetElementType(), order.Length);
            var saved = new List<(object Binding, object Tree, object Text)>();
            for (int k = 0; k < order.Length; k++)
            {
                object b = bindings.GetValue(order[k]);
                sub.SetValue(b, k);
                saved.Add((b, fields.Tree.GetValue(b), fields.SourceText?.GetValue(b)));
            }

            SubsetMode = true;
            SubsetHadErrors = false;
            try
            {
                runSubset(sub);
            }
            finally
            {
                SubsetMode = false;
            }
            if (SubsetHadErrors)
            {
                foreach (var s in saved)
                {
                    fields.Tree.SetValue(s.Binding, s.Tree);
                    fields.SourceText?.SetValue(s.Binding, s.Text);
                }
                LastSummary = "full (errors in the subset)";
                return false;
            }

            // 書き換えを変えたファイル（dirty）の出力を、記録する。それ以外は、キャッシュのとおり
            foreach (int i in dirty)
            {
                object b = bindings.GetValue(i);
                current[i].output = ((SyntaxTree)fields.Tree.GetValue(b)).GetText().ToString();
                current[i].entries = EntriesOf(current[i].output);
                current[i].relowered = true;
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

            Write(new Cache { version = CacheVersion, signature = signature, signatureRaw = signatureText, files = current });
            LastSummary = $"incremental (changed {changed.Count}, rewritten {dirty.Count}, run {order.Length}/{n})";
            _rewritten = Relowered(bindings, current);
            return true;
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
            return dirty;
        }

        /// <summary>
        /// 書き換えに必要なファイル：dirty が使う型を宣言するファイル・部分クラス・基底に使う派生（前向き）と、
        /// それらの型を使うファイル（後ろ向き。使われ方で出力が変わるものがあるため）と、そのファイルの前向き
        /// </summary>
        private static HashSet<int> Closure(HashSet<int> dirty, List<Record> files, Indexes index)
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
            foreach (int i in set1)
                foreach (string d in files[i].declared)
                    foreach (int k in index.Users(d))
                        users.Add(k);
            set1.UnionWith(users);
            return Forward(set1);
        }

        // ---- ファイルの下調べ -----------------------------------------------------------------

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
                    result.Add(new Record { path = path, hash = hash, surface = old.surface, declared = old.declared, used = old.used, bases = old.bases, behavioursOnly = old.behavioursOnly });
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
                }
                string rawSignature = Signature(original);
                Write(new Cache { version = CacheVersion, signature = Hash(rawSignature), signatureRaw = rawSignature, files = files });
                MarkLaunchDone();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[UdonSharpPlus] " + Loc.T("書き換えのキャッシュを作れませんでした：", "Could not write the lowering cache: ") + e.Message);
            }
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

        private static string FirstDifference(string a, string b)
        {
            if (a == null || b == null)
                return "?";
            string[] x = a.Split(';'), y = b.Split(';');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
                if ((i < x.Length ? x[i] : "") != (i < y.Length ? y[i] : ""))
                    return (i < x.Length ? x[i] : "-") + " -> " + (i < y.Length ? y[i] : "-");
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
                    + UnityEditor.PackageManager.PackageInfo.FindForAssembly(assembly)?.version + "|" + new FileInfo(assembly.Location).LastWriteTimeUtc.Ticks;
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
