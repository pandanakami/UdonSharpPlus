#define FT_COND_FILE
using System;
using System.Diagnostics;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;

namespace FeatureTests.Syntax
{
    // #307：普通のクラスの [Conditional] のメソッド
    public class CondPlain
    {
        public int calls;
        [Conditional("FT_COND_NEVER")] public void Never(int v) { calls += 100 + v; }
        [Conditional("COMPILER_UDONSHARP")] public void Always(int v) { calls += 1; }

        // UNITY_EDITOR：普通のクラスのインスタンスメソッド・static メソッド、普通のクラスの中からの呼び出し
        public int side;
        [Conditional("UNITY_EDITOR")] public void Editor(int v) { calls++; }
        [Conditional("UNITY_EDITOR")] public static void EditorStatic(CondPlain c, int v) { c.calls++; }
        private int Bump() { side++; return side; }
        public void CallEditorInside() { Editor(Bump()); }
    }

    // #307：static クラスの static メソッドと拡張メソッド（UNITY_EDITOR）
    public static class CondUtil
    {
        [Conditional("UNITY_EDITOR")] public static void Editor(CondPlain c, int v) { c.calls++; }
        [Conditional("UNITY_EDITOR")] public static void EditorExt(this CondPlain c, int v) { c.calls++; }
    }

    // #307 のパネル：[Conditional("SYMBOL")] のメソッドの呼び出しは、シンボルが定義されていなければ、引数の評価ごと消える（C# と同じ）。
    // UdonSharp は [Conditional] を見ず、呼び出しも引数の評価も残していた。
    // UNITY_EDITOR・UNITY_ASSERTIONS は、ClientSim（エディタ）では定義され、VRChat にアップロードしたものでは定義されないので、期待値もそれに合わせる
    public class ConditionalRunner : ConditionalRunnerBase
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        private const string Name = "#307 [Conditional]";

        public Text display;

        private int _side;
        private int _body;

        // 引数の評価を数える
        private int Side() { _side++; return _side; }

        [Conditional("FT_COND_NEVER")] private void Never(int v) { _body += 100; }
        [Conditional("FT_COND_NEVER"), Conditional("COMPILER_UDONSHARP")] private void Either(int v) { _body++; }
        [Conditional("FT_COND_FILE")] private void InFile(int v) { _body++; }
        [Conditional("UNITY_EDITOR")] private void EditorOnly(int v) { _body++; }
        [Conditional("FT_COND_NEVER")] private void NeverGeneric<T>(T v) { _body += 100; }
        private void NeverArrow(int v) => Never(v + Side());

        // UNITY_EDITOR のいろいろな形（実機で消えるのを見る）
        [Conditional("UNITY_EDITOR")] private static void EditorStatic(CondPlain c, int v) { c.calls++; }
        [Conditional("UNITY_EDITOR")] public void EditorPublic(int v) { _body++; }
        [Conditional("UNITY_EDITOR")] private void EditorGeneric<T>(T v) { _body++; }
        private void EditorArrow() => EditorOnly(Side());
        protected override void EditorVirtual(int v) { _body++; }

        private CondPlain _k;

        // 1 つの形の結果：引数の評価の回数と本体の回数（ClientSim では 11、アップロードしたものでは 00）
        private string Mark()
        {
            string m = "" + (_side + _k.side) + (_body + _k.calls + _virtualBody);
            _side = 0; _body = 0; _k.side = 0; _k.calls = 0; _virtualBody = 0;
            return m;
        }

        // エディタの Play では、C# の側（プロキシ）の Start も動く。紛らわしいので、Udon のときだけ動かす
        private void Start()
        {
#if COMPILER_UDONSHARP
            Run();
#endif
        }

        public override void Interact()
        {
#if COMPILER_UDONSHARP
            Run();
#endif
        }

        private void Run()
        {
            string log = "";

            // n：定義のないシンボル。呼び出しも、引数の Side() も消える
            _side = 0; _body = 0;
            Never(Side());
            Never(Side() + Side());
            NeverGeneric(Side());
            NeverArrow(1);
            for (int i = 0; i < 2; i++, Never(Side())) { }
            log += "n" + _side + _body + ";";

            // l：ラムダの本体、普通のクラスのメソッド、普通のクラスへの ?.（消えるので、未対応のエラーにならない）
            _side = 0; _body = 0;
            Action a = () => Never(Side());
            a();
            var p = new CondPlain();
            p.Never(Side());
            CondPlain none = null;
            none?.Never(Side());
            log += "l" + _side + p.calls + ";";

            // d：定義のあるシンボル（COMPILER_UDONSHARP・ファイルの #define・どれか 1 つでも定義されていればよい）。呼び出しも引数も残る
            _side = 0; _body = 0;
            Either(Side());
            InFile(Side());
            p.Always(Side());
            log += "d" + _side + _body + p.calls + ";";

            // e：UNITY_EDITOR（ClientSim では呼ばれ、アップロードしたものでは消える）。形ごとに 2 桁（引数の評価・本体）
            _side = 0; _body = 0;
            _k = new CondPlain();
            string e = "";
            EditorOnly(Side()); e += Mark();                          // 1 自分のインスタンスメソッド
            EditorStatic(_k, Side()); e += Mark();                    // 2 自分の static メソッド
            ConditionalRunner other = this;
            other.EditorPublic(Side()); e += Mark();                  // 3 変数を通した UdonSharpBehaviour の public メソッド
            _k.Editor(Side()); e += Mark();                           // 4 普通のクラスのインスタンスメソッド
            CondPlain.EditorStatic(_k, Side()); e += Mark();          // 5 普通のクラスの static メソッド
            CondUtil.Editor(_k, Side()); e += Mark();                 // 6 static クラスの static メソッド
            _k.EditorExt(Side()); e += Mark();                        // 7 拡張メソッド
            EditorGeneric(Side()); e += Mark();                       // 8 ジェネリックメソッド
            Action ea = () => EditorOnly(Side()); ea(); e += Mark();  // 9 ラムダの本体
            EditorArrow(); e += Mark();                               // 10 => の本体
            for (int i = 0; i < 1; i++, EditorOnly(Side())) { }
            e += Mark();                                              // 11 for の i++ の並び
            _k.CallEditorInside(); e += Mark();                       // 12 普通のクラスの中からの呼び出し
            EditorVirtual(Side()); e += Mark();                       // 13 基底の [Conditional] の virtual を override したもの
            if (_k != null) EditorOnly(Side());
            e += Mark();                                              // 14 if の中の 1 文
            log += "e" + e + ";";

            // a：Debug.Assert（[Conditional("UNITY_ASSERTIONS")]。アップロードしたものでは引数ごと消える）
            _side = 0;
            UnityEngine.Debug.Assert(Side() > 0, "ft-assert");
            log += "a" + _side + ";";

            string expected = "n00;l00;d321;";
#if UNITY_EDITOR
            expected += "e" + Repeat("11", EditorPatterns) + ";";
#else
            expected += "e" + Repeat("00", EditorPatterns) + ";";
#endif
#if UNITY_ASSERTIONS
            expected += "a1;";
#else
            expected += "a0;";
#endif
            Finish(log, expected);
        }

        private const int EditorPatterns = 14;

        private string Repeat(string s, int n)
        {
            string r = "";
            for (int i = 0; i < n; i++) r += s;
            return r;
        }

        private void Finish(string actual, string expected)
        {
            bool ok = actual == expected;
            // 実機で見るとき用：UNITY_EDITOR（14 の形すべて）・UNITY_ASSERTIONS の呼び出しが、呼ばれたか消えたか
            string editorOnly = actual.Contains("e" + Repeat("11", EditorPatterns) + ";") ? "called (" + EditorPatterns + "/" + EditorPatterns + ")"
                : actual.Contains("e" + Repeat("00", EditorPatterns) + ";") ? "removed (" + EditorPatterns + "/" + EditorPatterns + ")" : "mixed";
            string assert = actual.Contains("a1;") ? "called" : actual.Contains("a0;") ? "removed" : "?";
            string text = Name + "\n" + (ok ? "RESULT: OK" : "RESULT: NG") + "\n" + actual + (ok ? "" : "\nexpected: " + expected)
                + "\n[Conditional(\"UNITY_EDITOR\")]: " + editorOnly + "\nDebug.Assert (UNITY_ASSERTIONS): " + assert;
            resultName = Name; resultOk = ok; resultText = actual; resultReady = true;
            UnityEngine.Debug.Log("[FeatureTests] " + Name + " " + (ok ? "OK" : "NG") + " | " + actual);
            if (display != null)
                display.text = text;
        }
    }
}
