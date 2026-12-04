using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// エラーの位置の網羅（#279、#271 の軸 8）。書く場所（UdonSharpBehaviour・書き換えの多い行・ラムダ・コルーチン・async・普通のクラス・ジェネリック・
    /// partial の別の部分・static クラス・インタフェースの実装・演算子など）ごとに、本パッケージのエラー・注意と、本パッケージの検査をすり抜けて U# が出すエラーが、
    /// 元のファイル・行・列（印 /*@*/ のうしろ。U# が出すエラーは文の中）を指し、1 回だけ出ることを確かめる
    /// </summary>
    public class ErrorLocationTests
    {
        private const string Mark = "/*@*/";

        // {X} にエラーの文を入れる。{U} は使う側の UdonSharpBehaviour の Start の中身
        private static readonly (string Name, string[] Files)[] Places =
        {
            ("Behaviour", new[] { "SUser.cs", Usb("{X}") }),
            ("BehaviourBusyLine", new[] { "SUser.cs", Usb("var l = new List<int> { 1 }; var t = (1, \"a\"); Func<int, int> f = x => x + 1; {X} Debug.Log(l.Count + t.Item2 + f(1));") }),
            ("BehaviourSecondLine", new[] { "SUser.cs", Usb("var t = (1, \"a\");\n        Func<int, int> f = x => x + t.Item1;\n        {X}") }),
            ("Lambda", new[] { "SUser.cs", Usb("Action a = () => { {X} }; a();") }),
            ("LambdaMultiLine", new[] { "SUser.cs", Usb("Action a = () =>\n        {\n            int k = 1;\n            {X}\n        };\n        a();") }),
            ("LinqLambda", new[] { "SUser.cs", Usb("var l = new List<int> { 1 }; var r = l.Select(x => { {X} return x; }).ToList();") }),
            ("Coroutine", new[] { "SUser.cs", Head + "public class SUser : UdonSharpBehaviour\n{\n    private IEnumerator Co()\n    {\n        yield return null;\n        {X}\n    }\n    private void Start() { StartCoroutine(Co()); }\n}\n" }),
            ("Async", new[] { "SUser.cs", Head + "public class SUser : UdonSharpBehaviour\n{\n    private async UniTask Run()\n    {\n        await UniTask.Yield();\n        {X}\n    }\n    private void Start() { Run().Forget(); }\n}\n" }),
            ("PlainClassOtherFile", new[] { "Helper.cs", Head + "public class Helper\n{\n    public int V;\n    public void Run()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("new Helper().Run();") }),
            ("PlainClassSameFile", new[] { "SUser.cs", Head + "public class Helper\n{\n    public void Run() { {X} }\n}\n" + UsbBody("new Helper().Run();") }),
            ("GenericClassTwoTypes", new[] { "Box.cs", Head + "public class Box<T>\n{\n    public T V;\n    public void Run()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("new Box<int>().Run(); new Box<string>().Run();") }),
            ("PartialOtherPart", new[] { "HelperA.cs", Head + "public partial class Helper\n{\n    public int V;\n}\n", "HelperB.cs", Head + "public partial class Helper\n{\n    public void Run()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("new Helper().Run();") }),
            ("StaticClass", new[] { "Util.cs", Head + "public static class Util\n{\n    public static void Run()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("Util.Run();") }),
            ("InterfaceImplementation", new[] { "SUser.cs", Head + "public interface IRun { void Run(); }\npublic class SUser : UdonSharpBehaviour, IRun\n{\n    public void Run()\n    {\n        {X}\n    }\n    private void Start() { IRun r = this; r.Run(); }\n}\n" }),
            ("PlainClassOperator", new[] { "Vec.cs", Head + "public class Vec\n{\n    public int X;\n    public static Vec operator +(Vec a, Vec b)\n    {\n        {X}\n        return a;\n    }\n}\n", "SUser.cs", Usb("var v = new Vec() + new Vec();") }),
            ("PlainClassProperty", new[] { "Helper.cs", Head + "public class Helper\n{\n    public int P\n    {\n        get\n        {\n            {X}\n            return 1;\n        }\n    }\n}\n", "SUser.cs", Usb("Debug.Log(new Helper().P);") }),
            ("PlainClassConstructor", new[] { "Helper.cs", Head + "public class Helper\n{\n    public int V;\n    public Helper()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("new Helper();") }),
            ("PlainClassUsedByTwoBehaviours", new[] { "Helper.cs", Head + "public class Helper\n{\n    public void Run()\n    {\n        {X}\n    }\n}\n", "SUser.cs", Usb("new Helper().Run();"), "SUser2.cs", Usb("new Helper().Run();").Replace("SUser", "SUser2") }),
        };

        // 本パッケージのエラー（タプルを object に入れる）・本パッケージの検査をすり抜けて U# が出すエラー（Udon にないメソッド）・本パッケージの注意（USP001）
        private static readonly (string Name, string Code, string Message)[] Errors =
        {
            ("Plus", "object boxed = " + Mark + "(1, 2); Debug.Log(boxed);", "タプルを object"),
            ("UdonSharp", Mark + "System.IO.File.Exists(\"x\");", "File.Exists"),
            ("Notice", "var nl = new List<int>(); var q = nl." + Mark + "Where(x => x > 0);", ": USP001: "),
        };

        // 行は合うが、列がずれる（#287 で直す）。直ったら、ここから消す
        private static readonly HashSet<string> KnownColumnNg = new HashSet<string>
        {
            "BehaviourBusyLine_UdonSharp",       // 書き換えたあとの行の列のまま（元の行の長さを超える）
            "PlainClassProperty_UdonSharp",      // 文の頭より前を指す
            "GenericClassTwoTypes_Plus",         // 式ではなく文の頭を指す（ほかの写しは式を指す）
        };

        private const string Head = "using System; using System.Collections; using System.Collections.Generic; using System.Linq; using Cysharp.Threading.Tasks; using UdonSharp; using UnityEngine;\n";

        private static string UsbBody(string start) => "public class SUser : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        " + start + "\n    }\n}\n";

        private static string Usb(string start) => Head + UsbBody(start);

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (var p in Places)
                foreach (var e in Errors)
                    yield return new TestCaseData(p.Name, e.Name).SetName(p.Name + "_" + e.Name);
        }

        [TestCaseSource(nameof(Cases))]
        public void ErrorPointsToTheOriginalPositionOnce(string place, string error)
        {
            var p = Places.Single(x => x.Name == place);
            var e = Errors.Single(x => x.Name == error);
            var sources = new List<TestSource>();
            string file = null;
            LinePosition at = default;
            LinePosition statement = default;
            for (int i = 0; i < p.Files.Length; i += 2)
            {
                string text = p.Files[i + 1].Replace("{X}", e.Code);
                int mark = text.IndexOf(Mark);
                if (mark >= 0)
                {
                    int start = text.IndexOf(e.Code, System.StringComparison.Ordinal);   // 文の頭（印より前なので、印を消しても変わらない）
                    text = text.Remove(mark, Mark.Length);
                    SourceText st = SourceText.From(text);
                    file = p.Files[i];
                    at = st.Lines.GetLinePosition(mark);
                    statement = st.Lines.GetLinePosition(start);
                }
                sources.Add(new TestSource(p.Files[i], text));
            }

            CompileResult r;
            UdonSharpPlusSettings.NoticeOverride = n => n.Id == "USP001";
            try
            {
                r = UdonSharpTestCompiler.Compile(sources.ToArray());
            }
            finally
            {
                UdonSharpPlusSettings.NoticeOverride = null;
            }
            string dump = string.Join(Environment.NewLine, r.Diagnostics.Concat(r.Logs));
            List<string> found = e.Name == "Notice"
                ? r.Diagnostics.Concat(r.Logs).Where(d => d.Contains(e.Message)).ToList()
                : r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            Assert.That(found.Count, Is.EqualTo(1), dump);
            Assert.That(found[0], Does.Contain(e.Message), dump);
            Match m = Regex.Match(found[0], @"([^/\s>]+\.cs)\((\d+),(\d+)\)");
            Assert.That(m.Success, dump);
            int line = int.Parse(m.Groups[2].Value), col = int.Parse(m.Groups[3].Value);

            string name = place + "_" + error;
            bool ok = m.Groups[1].Value == file && line == at.Line + 1 &&
                      (e.Name == "UdonSharp"
                          // U# が自分で出すエラーは、文の中のどこか（書き換えない行では引数、書き換えた行では文の頭）
                          ? col >= statement.Character + 1 && col <= statement.Character + 1 + e.Code.Length - Mark.Length
                          : col == at.Character + 1);
            if (KnownColumnNg.Contains(name))
            {
                Assert.That(ok, Is.False, name + " は直った。KnownColumnNg から消す");
                Assert.That(m.Groups[1].Value + ":" + line, Is.EqualTo(file + ":" + (at.Line + 1)), "行は合う");
                Assert.Ignore("#287：列がずれる " + m.Value);
            }
            Assert.That(ok, m.Value + " / expected " + file + "(" + (at.Line + 1) + "," + (at.Character + 1) + ")" + Environment.NewLine + dump);
        }

        /// <summary>どこからも使わない普通のクラス（#267 で中身を空にする）の中の書き方は、エラーにならない</summary>
        [TestCase("Plus")]
        [TestCase("UdonSharp")]
        public void UnusedPlainClassHasNoErrors(string error)
        {
            var e = Errors.Single(x => x.Name == error);
            CompileResult r = UdonSharpTestCompiler.Compile(
                new TestSource("Unused.cs", Head + "public class Unused\n{\n    public void Run()\n    {\n        " + e.Code.Replace(Mark, "") + "\n    }\n}\n"),
                new TestSource("SUser.cs", Usb("Debug.Log(1);")));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }
    }
}
