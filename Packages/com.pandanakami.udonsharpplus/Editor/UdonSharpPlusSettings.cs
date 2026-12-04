using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>
    /// UdonSharp Plus の設定。ProjectSettings/UdonSharpPlusSettings.json に置く（リポジトリに入れて、チームで揃えられる）。
    /// - 文言の言語（#67）：English（既定）／日本語
    /// - コンパイル時の注意（Notices、#118）：既定から変えた ID だけを記録する（あとで注意の既定を変えたとき、変えていない ID は新しい既定に従うように）
    /// U# のコンパイルの並列処理（ワーカースレッド）からも読まれるので、読むところでは Unity の API（JsonUtility のほか）は使わない
    /// </summary>
    internal static class UdonSharpPlusSettings
    {
        internal const string FilePath = "ProjectSettings/UdonSharpPlusSettings.json";

        [Serializable]
        private sealed class Data
        {
            public string language = "en";                              // "en" / "ja"
            public bool noticesEnabled = true;
            public bool incrementalCompile = true;                     // 変更分だけ書き換える（#204）。ファイルにないとき（前の版の設定）も、この値になる
            public bool skipUnchangedPrograms;                         // 変わらないプログラムの、U# の Emit と反映を飛ばす（#234）。incrementalCompile がオンのときだけ効く。既定はオフ
            public List<string> enabledNotices = new List<string>();    // 既定では出さないが、出すもの
            public List<string> disabledNotices = new List<string>();   // 既定では出すが、出さないもの
        }

        private static readonly object Gate = new object();
        private static Data _data;
        private static DateTime _loadedWrite;

        /// <summary>テストで注意の設定を差し替える（null なら、ファイルの設定）</summary>
        internal static Func<Notices.Rule, bool> NoticeOverride;

        /// <summary>テストで言語を差し替える（null なら、ファイルの設定）</summary>
        internal static bool? JapaneseOverride;

        /// <summary>書き換えを、変更したファイルの分だけにするか（false なら、毎回全部。#204）</summary>
        internal static bool IncrementalCompile => Load().incrementalCompile;

        /// <summary>
        /// 変わらないプログラムの、U# の Emit と反映を飛ばすか（#234）。変更分だけの書き換え（IncrementalCompile）がオンのときだけ true になりうる。
        /// 飛ばすのは、Plus が変更分だけで書き換えた回だけ（全部を書き換えた回は、U# も全部作り直す）
        /// </summary>
        internal static bool SkipUnchangedPrograms
        {
            get
            {
                Data data = Load();
                return SkipEffective(data.incrementalCompile, data.skipUnchangedPrograms);
            }
        }

        /// <summary>ファイルの 2 つの設定から、作り直しを飛ばすか（「変更分だけ」がオフなら、飛ばす設定がオンでも飛ばさない）</summary>
        internal static bool SkipEffective(bool incrementalCompile, bool skipUnchangedPrograms) => incrementalCompile && skipUnchangedPrograms;

        /// <summary>文言を日本語にするか</summary>
        internal static bool Japanese => JapaneseOverride ?? Load().language == "ja";

        /// <summary>この注意を出すか</summary>
        internal static bool IsEnabled(Notices.Rule rule)
        {
            if (NoticeOverride != null)
                return NoticeOverride(rule);
            Data data = Load();
            if (!data.noticesEnabled)
                return false;
            return rule.DefaultOn ? !data.disabledNotices.Contains(rule.Id) : data.enabledNotices.Contains(rule.Id);
        }

        private static Data Load()
        {
            string error = null;
            Data data;
            lock (Gate)
            {
                DateTime write = DateTime.MinValue;
                try
                {
                    write = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
                    if (_data == null || write != _loadedWrite)
                    {
                        Data loaded = write == DateTime.MinValue ? new Data() : JsonUtility.FromJson<Data>(File.ReadAllText(FilePath)) ?? new Data();
                        loaded.language = loaded.language == "ja" ? "ja" : "en";
                        loaded.enabledNotices = loaded.enabledNotices ?? new List<string>();
                        loaded.disabledNotices = loaded.disabledNotices ?? new List<string>();
                        _data = loaded;
                        _loadedWrite = write;
                    }
                }
                catch (Exception e)
                {
                    // 先に既定を入れてから知らせる（文言の言語を決めるのに、ここをまた読むため）
                    _data = new Data();
                    _loadedWrite = write;
                    error = e.Message;
                }
                data = _data;
            }
            if (error != null)
                Debug.LogWarning(Loc.T($"[UdonSharpPlus] {FilePath} を読めなかったため、設定を既定にします：{error}", $"[UdonSharpPlus] Could not read {FilePath}, so the default settings are used: {error}"));
            return data;
        }

        private static void Save(Data data)
        {
            lock (Gate)
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(data, true));
                _data = data;
                _loadedWrite = File.GetLastWriteTimeUtc(FilePath);
            }
        }

        // ---- Project Settings の画面 -------------------------------------------------------

        [SettingsProvider]
        private static SettingsProvider CreateProvider() =>
            new SettingsProvider("Project/Udon Sharp Plus", SettingsScope.Project)
            {
                label = "Udon Sharp Plus",   // Project Settings の一覧の「Udon Sharp」に表記を合わせる
                guiHandler = _ => OnGui(),
                keywords = new HashSet<string>(new[] { "UdonSharp", "Language", "言語", "Notice", "注意" }.Concat(Notices.Rules.Select(r => r.Id))),
            };

        /// <summary>注意の説明ページ（GitHub）。公開後は、リリースのタグ（0.1.5 など）に張り替えられる（#152）</summary>
        internal const string NoticesDocUrl = "https://github.com/pandanakami/UdonSharpPlus/blob/main/Packages/com.pandanakami.udonsharpplus/Documentation~/notices.md";

        internal static string NoticeDocUrl(string id) => NoticesDocUrl + "#" + id.ToLowerInvariant();

        private static readonly string[] LanguageNames = { "English", "日本語" };
        private static Vector2 _scroll;

        private static void OnGui()
        {
            Data data = Load();
            EditorGUI.BeginChangeCheck();

            // 言語の名前は、どちらの言語でも読めるように両方を書く
            int language = EditorGUILayout.Popup("Language / 言語", data.language == "ja" ? 1 : 0, LanguageNames);
            EditorGUILayout.LabelField(Loc.T("エラー・警告・注意の文言と、実行時のログの言語です。変えたあとのコンパイルから使います。",
                "The language of errors, warnings, notices and runtime logs. Used from the next compile."), EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Loc.T("コンパイル", "Compile"), EditorStyles.boldLabel);
            bool incremental = EditorGUILayout.ToggleLeft(new GUIContent(Loc.T("変更分だけコンパイルする（試験的）", "Compile only what changed (experimental)"),
                Loc.T("オフ：毎回、全ファイルを書き換えます。オン：変えたファイルと、それに関係するファイルだけを書き換え、ほかは前回の結果を使います。Unity を起動して最初のコンパイルは、全部を書き換えます。うまくいかないときは、メニューの Tools/UdonSharpPlus/Compile All を使ってください",
                    "Off: every file is lowered each time. On: only the changed files and the files related to them are lowered, and the rest reuse the previous result. The first compile after Unity starts lowers everything. If something looks wrong, use Tools/UdonSharpPlus/Compile All")), data.incrementalCompile);
            EditorGUILayout.LabelField(Loc.T("UdonSharp Plus の書き換えの時間を減らします。正しくコンパイルされない（直したのに反映されない、身に覚えのないエラーが出る、など）ときは、オフにしてください。",
                "Reduces the time of the UdonSharp Plus lowering. If something does not compile correctly (a fix is not reflected, an unexpected error appears, ...), turn this off."), EditorStyles.wordWrappedMiniLabel);

            bool skipPrograms;
            using (new EditorGUI.DisabledScope(!incremental))
            using (new EditorGUI.IndentLevelScope())
            {
                skipPrograms = EditorGUILayout.ToggleLeft(new GUIContent(Loc.T("変わらないプログラムの作り直しを飛ばす（試験的）", "Skip rebuilding unchanged programs (experimental)"),
                    Loc.T("オン：変更分だけで書き換えた回に、書き換えたあとのソース（自分と、基底・使う型）が前回と同じプログラムは、U# の Udon プログラムを作る段と反映を飛ばし、前回のプログラムを使います。全部を書き換えた回と、アップロードのビルドは、すべて作り直します",
                        "On: when only what changed was lowered, programs whose lowered source (their own and that of their base and used types) is the same as last time skip the U# program building and applying, and reuse the previous program. When everything is lowered, and on upload builds, every program is rebuilt")),
                    incremental && data.skipUnchangedPrograms);
                EditorGUILayout.LabelField(Loc.T("U# 自体のコンパイルの時間を減らします。「変更分だけコンパイルする」がオンのときだけ使えます。動きが前と変わらない（直したのに反映されない、など）ときは、オフにしてください。",
                    "Reduces the time of the U# compile itself. Available only when \"Compile only what changed\" is on. If the behaviour does not change (a fix is not reflected, ...), turn this off."), EditorStyles.wordWrappedMiniLabel);
            }

            // ログを見たいかは人ごとなので、プロジェクトの設定ファイルではなく EditorPrefs に置く（メニューの Tools/UdonSharpPlus/Log Incremental Compile と同じ値。#288）
            bool log = EditorGUILayout.ToggleLeft(new GUIContent(Loc.T("コンパイルのたびに、全部か変更分だけかをコンソールに出す（この PC だけ）", "Log to the Console whether everything or only what changed was compiled (this PC only)"),
                Loc.T("全部か変更分だけかと、その理由・書き換えの時間・作り直したプログラムの数を出します。この PC の Unity に保存し、プロジェクトの設定には入れません。メニューの Tools/UdonSharpPlus/Log Incremental Compile と同じです",
                    "Logs whether everything or only what changed was lowered and why, the lowering time, and the number of rebuilt programs. Saved in this PC's Unity, not in the project settings. Same as the menu Tools/UdonSharpPlus/Log Incremental Compile")),
                IncrementalLowering.LogEnabled);
            if (log != IncrementalLowering.LogEnabled)
                IncrementalLowering.SetLog(log);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Loc.T("コンパイル時の注意", "Compile-time notices"), EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                Loc.T("コンパイルエラーにはならないが、C# と動きが違うもの・気付きにくいものを使っているとき、U# のコンパイルのたびに、コンソールに Info のログを出します。", "When your code uses something that compiles but behaves differently from C# or is easy to miss, an Info log is written to the Console on every U# compile. ")
                + Loc.T("同じ注意は、コンパイルごとに 1 回だけ、最初に使った位置に出します。", "Each notice appears only once per compile, at the first place it is used."),
                MessageType.None);

            if (EditorGUILayout.LinkButton(Loc.T("各注意の説明（GitHub）", "Description of each notice (GitHub)")))
                Application.OpenURL(NoticesDocUrl);
            bool all = EditorGUILayout.ToggleLeft(Loc.T("注意を出す", "Show notices"), data.noticesEnabled);
            var enabled = new HashSet<string>(data.enabledNotices);
            var disabled = new HashSet<string>(data.disabledNotices);

            EditorGUILayout.Space();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            using (new EditorGUI.DisabledScope(!all))
            {
                foreach (Notices.Rule rule in Notices.Rules)
                {
                    bool current = rule.DefaultOn ? !disabled.Contains(rule.Id) : enabled.Contains(rule.Id);
                    string label = Loc.T($"{rule.Id}  {rule.Title}{(rule.DefaultOn ? "（既定で出す）" : "")}", $"{rule.Id}  {rule.Title}{(rule.DefaultOn ? " (on by default)" : "")}");
                    bool next;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        next = EditorGUILayout.ToggleLeft(new GUIContent(label, rule.Message), current);
                        if (EditorGUILayout.LinkButton(new GUIContent("?", Loc.T("説明を GitHub で開く", "Open the description on GitHub")), GUILayout.Width(16)))
                            Application.OpenURL(NoticeDocUrl(rule.Id));
                    }
                    if (next == current)
                        continue;
                    enabled.Remove(rule.Id);
                    disabled.Remove(rule.Id);
                    if (next != rule.DefaultOn)
                        (next ? enabled : disabled).Add(rule.Id);
                }
            }
            EditorGUILayout.EndScrollView();

            bool reset = false;
            EditorGUILayout.Space();
            if (GUILayout.Button(Loc.T("注意を既定に戻す", "Reset notices to defaults"), GUILayout.Width(200)))
                reset = true;

            if (EditorGUI.EndChangeCheck() || reset)
            {
                Save(new Data
                {
                    language = language == 1 ? "ja" : "en",
                    noticesEnabled = reset || all,
                    incrementalCompile = incremental,
                    // 変更分だけをオフにしている間は、触れられないので前の値を残す
                    skipUnchangedPrograms = incremental ? skipPrograms : data.skipUnchangedPrograms,
                    enabledNotices = reset ? new List<string>() : enabled.OrderBy(s => s, StringComparer.Ordinal).ToList(),
                    disabledNotices = reset ? new List<string>() : disabled.OrderBy(s => s, StringComparer.Ordinal).ToList(),
                });
            }
        }
    }

    /// <summary>文言の言語（#67）。Loc.T("日本語", "English") で、設定の言語の方を返す</summary>
    internal static class Loc
    {
        internal static string T(string japanese, string english) => UdonSharpPlusSettings.Japanese ? japanese : english;
    }
}
