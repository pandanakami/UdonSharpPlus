using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// [Conditional]（#307）：シンボルが定義されていない [Conditional] のメソッドの呼び出しを、引数の評価ごと消す。
    /// 消えたかは、引数に書いた文字列（"zz-..."）が Udon のプログラムの定数に残っていないかで見る
    /// </summary>
    public class ConditionalTests
    {
        private static readonly string[] NoDebug = { "UNITY_EDITOR", "COMPILER_UDONSHARP" };
        private static readonly string[] WithDebug = { "UNITY_EDITOR", "COMPILER_UDONSHARP", "CD_LOG" };
        private static readonly string[] Upload = { "COMPILER_UDONSHARP" };
        private static readonly string[] Assertions = { "UNITY_EDITOR", "COMPILER_UDONSHARP", "UNITY_ASSERTIONS" };

        private const string Lib = @"using System.Diagnostics;
using UdonSharp;

public static class CdLib
{
    [Conditional(""CD_LOG"")] public static void Log(string s) { UnityEngine.Debug.Log(s); }
    [Conditional(""CD_LOG""), Conditional(""CD_OTHER"")] public static void Either(string s) { UnityEngine.Debug.Log(s); }
    [Conditional(""CD_LOG"")] public static void Ext(this int n, string s) { UnityEngine.Debug.Log(s + n); }
    [Conditional(""CD_LOG"")] public static void Gen<T>(T v, string s) { UnityEngine.Debug.Log(s + v); }
    public static CdNote Make(string s) { UnityEngine.Debug.Log(s); return new CdNote(); }
}

public class CdNote
{
    [Conditional(""CD_LOG"")] public void Note(string s) { UnityEngine.Debug.Log(s); }
}

public class CdBase : UdonSharpBehaviour
{
    [Conditional(""CD_LOG"")] public virtual void Trace(string s) { UnityEngine.Debug.Log(s); }
}
";

        private static CompileResult Compile(string[] defines, string members, string body) =>
            UdonSharpTestCompiler.Compile(defines,
                new TestSource("CdLib.cs", Lib),
                new TestSource("CdUse.cs", @"using System;
using System.Diagnostics;
using UdonSharp;
using UnityEngine;

public class CdUse : CdBase
{
    public override void Trace(string s) { UnityEngine.Debug.Log(""zz-override-body""); }
    private string Side(string s) { return s; }
" + members + @"
    private void Start()
    {
        " + body + @"
    }
}
"));

        /// <summary>プログラムの定数の値（文字列の定数は "zz-1" のように、引用符で囲んで比べる）</summary>
        private static string Constants(CompileResult r, string type) =>
            string.Join("\n", r[type].HeapDefaults.Values.Select(v => "\"" + v + "\""));

        private static void AssertNoErrors(CompileResult r, string what) =>
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, what + "\n" + string.Join("\n", r.Diagnostics));

        [TestCase("", "CdLib.Log(\"zz-1\" + Side(\"zz-2\"));", TestName = "Statement")]
        [TestCase("", "if (enabled) CdLib.Log(\"zz-1\"); else CdLib.Log(\"zz-2\");", TestName = "EmbeddedStatements")]
        [TestCase("", "Action a = () => CdLib.Log(\"zz-1\"); a(); Action<int> b = n => CdLib.Gen(n, \"zz-2\"); b(1);", TestName = "LambdaBodies")]
        [TestCase("private void F() => CdLib.Log(\"zz-1\");\n    private int _v; public int V { get => _v; set => CdLib.Log(\"zz-2\"); }", "F(); V = 1; void L() => CdLib.Log(\"zz-3\"); L();", TestName = "ArrowBodies")]
        [TestCase("", "for (int i = 0; i < 2; i++, CdLib.Log(\"zz-1\")) { } for (CdLib.Log(\"zz-2\"); ; ) { break; } for (int j = 0; j < 1; CdLib.Log(\"zz-3\"), j++) { }", TestName = "ForParts")]
        [TestCase("", "CdLib.Make(\"zz-1\").Note(\"zz-2\"); CdNote n = new CdNote(); n.Note(Side(\"zz-3\")); var m = new CdNote(); m.Note(\"zz-4\");", TestName = "Receivers")]
        [TestCase("", "3.Ext(\"zz-1\"); CdLib.Gen<string>(\"zz-2\", \"zz-3\"); CdLib.Either(\"zz-4\");", TestName = "ExtensionGenericAndSeveralSymbols")]
        [TestCase("", "Trace(\"zz-1\"); base.Trace(\"zz-2\"); this.Trace(\"zz-3\");", TestName = "OverrideOfAConditionalMethod")]
        [TestCase("", "CdLib.Log($\"zz-1 {Side(\"zz-2\")}\" +\n            \"zz-3\");", TestName = "MultiLine")]
        public void RemovesCallsWithoutTheSymbol(string members, string body)
        {
            CompileResult r = Compile(NoDebug, members, body);
            AssertNoErrors(r, body);
            string uasm = Constants(r, "CdUse");
            foreach (string mark in Enumerable.Range(1, 4).Select(i => "zz-" + i))
                Assert.That(uasm, Does.Not.Contain(mark), mark + " が残っている\n" + body);

            // シンボルがあれば、呼び出しは残る
            CompileResult kept = Compile(WithDebug, members, body);
            AssertNoErrors(kept, body);
            Assert.That(Constants(kept, "CdUse"), Does.Contain("zz-1"), body);
        }

        /// <summary>ほかの段が書き換えるコード（普通のクラス・ジェネリック・async・コルーチン）の中の呼び出しも消える</summary>
        [Test]
        public void CallsInsideOtherLoweredCodeAreRemoved()
        {
            TestSource[] Sources() => new[]
            {
                new TestSource("CdLib.cs", Lib),
                new TestSource("CdPlain.cs", @"public class CdPlain
{
    public int n;
    public void Step() { n++; CdLib.Log(""zz-1""); }
}
public class CdBox<T>
{
    public T v;
    public void Put(T x) { v = x; CdLib.Gen(x, ""zz-2""); }
}
"),
                new TestSource("CdAsync.cs", @"using System.Collections;
using Cysharp.Threading.Tasks;
using UdonSharp;
public class CdAsync : UdonSharpBehaviour
{
    private void Start() { new CdPlain().Step(); new CdBox<int>().Put(1); Run().Forget(); StartCoroutine(Co()); }
    private async UniTask Run() { CdLib.Log(""zz-3""); await UniTask.Yield(); CdLib.Log(""zz-4""); }
    private IEnumerator Co() { CdLib.Log(""zz-5""); yield return null; CdLib.Log(""zz-6""); }
}
"),
            };
            CompileResult r = UdonSharpTestCompiler.Compile(NoDebug, Sources());
            AssertNoErrors(r, "");
            string constants = Constants(r, "CdAsync");
            foreach (string mark in Enumerable.Range(1, 6).Select(i => "zz-" + i))
                Assert.That(constants, Does.Not.Contain(mark));

            CompileResult kept = UdonSharpTestCompiler.Compile(WithDebug, Sources());
            AssertNoErrors(kept, "");
            foreach (string mark in Enumerable.Range(1, 6).Select(i => "zz-" + i))
                Assert.That(Constants(kept, "CdAsync"), Does.Contain(mark));
        }

        [Test]
        public void NullConditionalCallsAreRemovedWithTheReceiver()
        {
            // UdonSharp は ?. を扱えないが、消す呼び出しなら ?. の式ごと消えるので、エラーにならない
            const string body = "UdonSharpBehaviour b = this; b?.GetComponent<CdUse>()?.Trace(\"zz-1\");";
            CompileResult r = Compile(NoDebug, "", body);
            AssertNoErrors(r, body);
            Assert.That(Constants(r, "CdUse"), Does.Not.Contain("zz-1"));
            Assert.That(r["CdUse"].Uasm, Does.Not.Contain("GetComponent"));
        }

        [Test]
        public void DefineAndUndefInTheFileAreUsed()
        {
            CompileResult r = UdonSharpTestCompiler.Compile(NoDebug,
                new TestSource("CdLib.cs", Lib),
                new TestSource("CdUse.cs", @"#define CD_LOG
using UdonSharp;
public class CdUse : UdonSharpBehaviour
{
    private void Start() { CdLib.Log(""zz-defined""); }
}
"),
                new TestSource("CdUse2.cs", @"#undef UNITY_EDITOR
using UdonSharp;
public class CdUse2 : UdonSharpBehaviour
{
    [System.Diagnostics.Conditional(""UNITY_EDITOR"")] private void Ed(string s) { UnityEngine.Debug.Log(s); }
    private void Start() { Ed(""zz-undefined""); CdLib.Log(""zz-other-file""); }
}
"));
            AssertNoErrors(r, "");
            Assert.That(Constants(r, "CdUse"), Does.Contain("zz-defined"));
            Assert.That(Constants(r, "CdUse2"), Does.Not.Contain("zz-undefined"));
            Assert.That(Constants(r, "CdUse2"), Does.Not.Contain("zz-other-file"), "#define は書いたファイルにだけ効く");
        }

        [Test]
        public void UnityAndDotNetMethodsAreRemovedToo()
        {
            const string body = "UnityEngine.Debug.Assert(enabled, \"zz-assert\"); System.Diagnostics.Debug.WriteLine(\"zz-writeline\");";
            // アップロード用のビルド（UNITY_ASSERTIONS・DEBUG がない）：どちらも消える。Debug.WriteLine は、前は Udon にないメソッドのエラーだった
            CompileResult upload = Compile(Upload, "", body);
            AssertNoErrors(upload, body);
            Assert.That(upload["CdUse"].Uasm, Does.Not.Contain("__Assert__"));
            Assert.That(Constants(upload, "CdUse"), Does.Not.Contain("zz-writeline"));

            // エディタ（UNITY_ASSERTIONS がある）：Debug.Assert は残る
            CompileResult editor = Compile(Assertions, "", body);
            AssertNoErrors(editor, body);
            Assert.That(editor["CdUse"].Uasm, Does.Contain("__Assert__"));
        }

        [Test]
        public void AnErrorAfterARemovedCallKeepsItsLineAndColumn()
        {
            // 消した呼び出しのうしろの、同じ行のエラーの位置（列）が変わらない
            const string body = "CdLib.Log(\"zz-1\" +\n            \"zz-2\"); System.IO.File.Exists(\"x\");";
            CompileResult r = Compile(NoDebug, "", body);
            CompileResult kept = Compile(WithDebug, "", body);
            string Location(CompileResult c) => c.Diagnostics.FirstOrDefault(d => d.StartsWith("Error") && d.Contains("CdUse.cs("));
            Assert.That(Location(r), Is.Not.Null, string.Join("\n", r.Diagnostics));
            Assert.That(Location(r), Is.EqualTo(Location(kept)));
        }

        [Test]
        public void NonConditionalCallsAndOtherVoidCallsStay()
        {
            CompileResult r = Compile(NoDebug, "private void Plain(string s) { UnityEngine.Debug.Log(s); }", "Plain(\"zz-plain\"); CdLib.Make(\"zz-make\");");
            AssertNoErrors(r, "");
            Assert.That(Constants(r, "CdUse"), Does.Contain("zz-plain"));
            Assert.That(Constants(r, "CdUse"), Does.Contain("zz-make"));
        }
    }
}
