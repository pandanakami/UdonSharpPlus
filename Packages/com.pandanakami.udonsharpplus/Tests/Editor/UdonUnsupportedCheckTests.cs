using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// UdonSharp が扱えず、UdonSharp の内部の言葉（例外・node type・TypeResolverException）のエラーになっていた書き方を、
    /// 本パッケージのエラーにする（#280）。is のパターン・型だけの is / as・IEnumerable&lt;T&gt; の宣言。
    /// U# のない asmdef の型は AssemblyPlacementTests、IEnumerable&lt;T&gt; の宣言の位置は LinqMoreTests で確かめる
    /// </summary>
    public class UdonUnsupportedCheckTests
    {
        private const string Head = "using System; using System.Collections.Generic; using System.Linq; using UdonSharp; using UnityEngine;\n";

        private const string Pattern = "is のパターン（is null・is not null・is int i・is > 0 and < 10 など）は、UdonSharp で未対応です";
        private const string IsAs = "は、普通のクラス・インタフェースの型にだけ使えます（UdonSharp は is・as に未対応です）";
        private const string Enumerable = "IEnumerable<T> は Udon にない型なので";

        private static CompileResult Compile(string body, string extra = "") =>
            UdonSharpTestCompiler.Compile(new TestSource("SUser.cs",
                Head + extra + "public class SUser : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        " + body + "\n    }\n}\n"));

        private const string Helper = "public class Helper { public int V = 1; }\npublic interface IShape { int Area(); }\npublic class Sq : IShape { public int Area() { return 4; } }\n";

        [TestCase("object o = 1; if (o is null) Debug.Log(0);", Pattern, TestName = "IsNull")]
        [TestCase("object o = 1; if (o is not null) Debug.Log(0);", Pattern, TestName = "IsNotNull")]
        [TestCase("object o = 1; if (o is int i) Debug.Log(i);", Pattern, TestName = "IsDeclaration")]
        [TestCase("object o = 1; Debug.Log(o is var v);", Pattern, TestName = "IsVar")]
        [TestCase("object o = 1; Debug.Log(o is not int);", Pattern, TestName = "IsNotType")]
        [TestCase("int n = 3; if (n is > 0 and < 10) Debug.Log(n);", Pattern, TestName = "IsRelationalAnd")]
        [TestCase("int n = 3; if (n is 1 or 2) Debug.Log(n);", Pattern, TestName = "IsOr")]
        [TestCase("int n = 3; Debug.Log(n is 3);", Pattern, TestName = "IsConstant")]
        [TestCase("object o = \"a\"; Debug.Log(o is string { Length: > 0 });", Pattern, TestName = "IsProperty")]
        [TestCase("IShape s = new Sq(); Debug.Log(s is Sq q);", Pattern, TestName = "IsDeclarationOfPlainClassThroughInterfaceIsPlainClassError")]
        [TestCase("Action a = () => { object o = 1; Debug.Log(o is null); }; a();", Pattern, TestName = "IsNullInLambda")]
        [TestCase("IShape s = new Sq(); Debug.Log(s is null);", Pattern, TestName = "IsNullOnInterface")]
        [TestCase("var h = new Helper2(); h.Run();", Pattern, TestName = "IsNullInUsedPlainClass")]
        [TestCase("Component c = null; Debug.Log(c is Transform);", "is " + IsAs, TestName = "IsUnityType")]
        [TestCase("object o = \"a\"; Debug.Log(o is string);", "is " + IsAs, TestName = "IsString")]
        [TestCase("object o = 1; Debug.Log(o as string);", "as " + IsAs, TestName = "AsString")]
        [TestCase("Component c = null; Debug.Log(c is SUser);", "is " + IsAs, TestName = "IsBehaviour")]
        [TestCase("Component c = null; Debug.Log(c as SUser);", "as " + IsAs, TestName = "AsBehaviour")]
        [TestCase("List<IEnumerable<int>> l = null; Debug.Log(l == null);", Enumerable, TestName = "EnumerableAsTypeArgument")]
        [TestCase("Debug.Log(typeof(IEnumerable<int>));", Enumerable, TestName = "EnumerableInTypeof")]
        public void IsAnError(string body, string message)
        {
            string extra = Helper + (body.Contains("Helper2") ? "public class Helper2 { public void Run() { object o = 1; if (o is null) Debug.Log(0); } }\n" : "");
            CompileResult r = Compile(body, extra);
            var errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            if (TestContext.CurrentContext.Test.Name == "IsDeclarationOfPlainClassThroughInterfaceIsPlainClassError")
            {
                // 普通のクラスの型パターンは、普通のクラスの段のエラー（1 つだけ）
                Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
                Assert.That(errors[0], Does.Contain("普通のクラスの型パターン"));
                return;
            }
            Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
            Assert.That(errors[0], Does.Contain(message));
            // 1 行目は using、2〜4 行目は Helper、Helper2 は 5 行目。Start の中身は Helper2 がなければ 9 行目
            if (!body.Contains("Helper2"))
                Assert.That(errors[0], Does.Contain("SUser.cs(9,"), "Start の中の行");
            else
                Assert.That(errors[0], Does.Contain("SUser.cs(5,"), "普通のクラスの中の行（写しではなく元の位置）");
        }

        [TestCase("object o = new Helper(); Debug.Log(o is Helper); Debug.Log((o as Helper) != null);", TestName = "IsAsPlainClass")]
        [TestCase("IShape s = new Sq(); object o = s; Debug.Log(o is IShape); Debug.Log((o as IShape) != null);", TestName = "IsAsInterface")]
        [TestCase("object o = 1; Debug.Log(o == null); Debug.Log(o != null); Debug.Log(o.GetType() == typeof(int));", TestName = "NullComparisonAndGetType")]
        [TestCase("int n = 3; switch (n) { case > 0 and < 10: Debug.Log(1); break; case 0 or -1: Debug.Log(0); break; }", TestName = "PatternsInSwitchStatement")]
        [TestCase("var l = new List<int> { 1, 2 }; var q = l.Where(x => x > 1); foreach (int x in q) Debug.Log(x); Debug.Log(l.Where(x => x > 0).Count());", TestName = "LinqWithVar")]
        [TestCase("IEnumerable<string> k = VRC.SDK3.Persistence.PlayerData.GetKeys(VRC.SDKBase.Networking.LocalPlayer); Debug.Log(string.Join(\",\", k));", TestName = "UdonEnumerableOfString")]
        public void Compiles(string body)
        {
            CompileResult r = Compile(body, Helper);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        /// <summary>タプルのパターンは、タプルの段のエラー（1 つだけ）</summary>
        [Test]
        public void TuplePatternKeepsItsError()
        {
            CompileResult r = Compile("var t = (1, 2); Debug.Log(t is (1, 2));");
            var errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
            Assert.That(errors[0], Does.Contain("タプルのパターン（is）は未対応です"));
        }

        /// <summary>UdonSharpBehaviour から使わない型（中身を空にする）の中は、何を書いてもエラーにならない</summary>
        [Test]
        public void TypesUnrelatedToUdonSharpAreNotChecked()
        {
            string extra = "public class Unused { public IEnumerable<int> Run(object o) { if (o is not null and int n) Debug.Log(n); var s = o as string; return new List<int>(); } }\n" +
                           "public class Mono : MonoBehaviour { public IEnumerable<int> E; void Start() { Component c = null; Debug.Log(c is Transform); } }\n";
            CompileResult r = Compile("Debug.Log(1);", extra);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }
    }
}
