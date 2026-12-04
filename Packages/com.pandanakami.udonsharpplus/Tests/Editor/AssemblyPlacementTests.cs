using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// コードを置くアセンブリ（asmdef）ごとの網羅（#272）。
    ///
    /// UdonSharp は、Assembly-CSharp と U# Assembly Definition を付けた asmdef のソースを 1 つのコンパイルにまとめ（シンボルはアセンブリごと）、
    /// ほかのアセンブリ（U# のない asmdef・Plugins の Assembly-CSharp-firstpass）は、読み込まれた dll として参照するだけ。
    /// Editor フォルダー（Assembly-CSharp-Editor）は、コンパイルにも参照にも入らない（ここでは確かめない）。
    /// - U# の asmdef：別のパス（Assets の別のフォルダー・Packages の中）と、そのアセンブリだけのシンボルのファイルにする
    /// - U# のない asmdef：ExternalAssembly（dll にして読み込む）にする
    /// </summary>
    public class AssemblyPlacementTests
    {
        private static void AssertCompiles(params TestSource[] sources)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(sources);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        private static void AssertError(string message, params TestSource[] sources)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(sources);
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error") && d.Contains(message)),
                "expected: " + message + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        // ---- U# の asmdef（Assembly-CSharp と同じコンパイル）--------------------------------------------------

        /// <summary>U# の asmdef に置く型（U# でも使う形を一通り）。MYLIB はこのアセンブリだけのシンボル</summary>
        internal const string Library = @"using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

namespace MyLib
{
    public interface IShape { int Area(); }
    public delegate int Op(int x);
    public enum Kind { A, B }
    public class Square : IShape
    {
        public int S = 2;
        public List<int> L = new List<int> { 1 };
        public int Area() { return S * S; }
        public (int, string) Pair() { return (S, ""s""); }
        public int Apply(Op op) { return op(S); }
    }
    public class Box<T> { public T Val; public Box(T v) { Val = v; } public T Get() { return Val; } }
    public static class Util
    {
        public const int K = 3;
#if MYLIB
        public static int Twice(int x) { return x * 2; }
#endif
        public static int Inc(this int x) { return x + 1; }
    }
    public class Circle : UdonSharpBehaviour, IShape
    {
        public int R = 1;
        public int Area() { return 3 * R * R; }
    }

    // U# と関係のない型（#267）。中では U# で未対応の書き方も使える
    public class LibMono : MonoBehaviour
    {
        public event System.Action OnD;
        void Start() { System.Func<int, int> f = x => x; OnD?.Invoke(); var t = (a: 1, b: 2); t.a = f(3); IShape s = new Square(); Debug.Log(s.Area() + t.a); }
    }
    public class LibUnused : IShape
    {
        public event System.Action OnD;
        public int this[int i] => i;
        public int Area() { OnD?.Invoke(); return this[1]; }
    }
}
";

        /// <summary>Assembly-CSharp の UdonSharpBehaviour から、U# の asmdef の型を使う</summary>
        internal const string User = @"using UdonSharp;
using UnityEngine;
using MyLib;

public class AsmUser : UdonSharpBehaviour
{
    public Circle circle;
    private void Start()
    {
        IShape s = new Square();
        IShape[] all = { s, circle };
        var sq = new Square();
        var (n, str) = sq.Pair();
        var b = new Box<int>(2);
        Op op = x => x + 1;
        int sum = 0;
        foreach (IShape x in all) sum += x.Area();
        sq.L.Add(2);
        Debug.Log(sum + n + str + b.Get() + sq.Apply(op) + Util.Twice(Util.K) + 1.Inc() + (int)Kind.B + sq.L.Count);
#if MYLIB
        Debug.Log(""MYLIB is only defined in the library assembly"");
        this.Undefined();
#endif
    }
}
";

        [TestCase("Assets/MyLib/Library.cs", TestName = "UdonSharpAsmdef_InAssets")]
        [TestCase("Packages/com.example.mylib/Runtime/Library.cs", TestName = "UdonSharpAsmdef_InPackages")]
        public void UdonSharpAsmdefTypesCanBeUsedFromAssemblyCSharp(string path)
        {
            AssertCompiles(new TestSource(path, Library, new[] { "MYLIB" }), new TestSource("AsmUser.cs", User));
        }

        /// <summary>2 つの U# の asmdef：インタフェースを置くもの（LibA）と、それを実装するビヘイビアを置くもの（LibB）。Assembly-CSharp から振り分けて呼ぶ</summary>
        [Test]
        public void InterfaceAcrossTwoUdonSharpAsmdefs()
        {
            const string libA = "namespace LibA { public interface ICounter { int Count(); } public class PlainCounter : ICounter { public int N = 2; public int Count() { return N; } } }";
            const string libB = "using UdonSharp;\nnamespace LibB { public class BehaviourCounter : UdonSharpBehaviour, LibA.ICounter { public int Count() { return 5; } } }";
            const string user = @"using UdonSharp;
using UnityEngine;

public class CounterUser : UdonSharpBehaviour
{
    public LibB.BehaviourCounter other;
    private void Start()
    {
        LibA.ICounter[] all = { new LibA.PlainCounter(), other };
        int sum = 0;
        foreach (var c in all) sum += c.Count();
        Debug.Log(sum);
    }
}
";
            AssertCompiles(new TestSource("Packages/com.example.liba/Runtime/LibA.cs", libA, new[] { "LIB_A" }),
                new TestSource("Assets/LibB/BehaviourCounter.cs", libB, new[] { "LIB_B" }),
                new TestSource("CounterUser.cs", user));
        }

        /// <summary>別のアセンブリの、同じ名前の型（名前空間が違う）。生成する名前（__cls_…・__if_…）は完全名から作るので、ぶつからない</summary>
        [Test]
        public void SameTypeNameInTwoAssemblies()
        {
            const string lib = "namespace MyLib { public interface IThing { int Get(); } public class Thing : IThing { public int Get() { return 1; } } }";
            const string user = @"using UdonSharp;
using UnityEngine;

public interface IThing { int Get(); }
public class Thing : IThing { public int Get() { return 2; } }

public class ThingUser : UdonSharpBehaviour
{
    private void Start()
    {
        IThing a = new Thing();
        MyLib.IThing b = new MyLib.Thing();
        Debug.Log(a.Get() + b.Get());
    }
}
";
            AssertCompiles(new TestSource("Assets/MyLib/Thing.cs", lib, new[] { "MYLIB" }), new TestSource("ThingUser.cs", user));
        }

        // ---- U# のない asmdef（dll として参照するだけ）-----------------------------------------------------

        /// <summary>U# のない asmdef に置く型</summary>
        private const string External = @"using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

namespace ExtLib
{
    public class ExtPlain { public int V = 1; public int Get() { return V; } }
    public static class ExtStatic { public const int K = 3; public static int Twice(int x) { return x * 2; } public static int Ext(this int x) { return x + 1; } }
    public enum ExtEnum { A, B, C }
    public interface IExt { int Area(); }
    public struct ExtStruct { public int X; }
    public class ExtBox<T> { public T Val; public ExtBox(T v) { Val = v; } }
    public delegate int ExtDel(int x);
    public class ExtBase { public int B = 1; }
    public class ExtMono : MonoBehaviour { public int M; }
    public class ExtBehaviour : UdonSharpBehaviour { public int U; }
    public static class ExtCollections { public static List<int> MakeList() { return new List<int> { 1 }; } }
}
";

        private static string Behaviour(string body, string extra = "") =>
            "using UdonSharp;\nusing UnityEngine;\nusing ExtLib;\n\n" + extra + "\npublic class ExtUser : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        " + body + "\n    }\n}\n";

        /// <summary>U# のない asmdef の型のうち、UdonSharpBehaviour から使えるもの（const）と、使わない型の中でだけ使う形</summary>
        [TestCase("Debug.Log(1);", "", TestName = "External_ReferencedButNotUsed")]
        [TestCase("Debug.Log(ExtStatic.K);", "", TestName = "External_Const")]
        [TestCase("var h = new Helper(); Debug.Log(h.Run());", "public class Helper { public int Run() { return ExtStatic.K * 2; } }\n", TestName = "External_ConstInUsedPlainClass")]
        [TestCase("var s = new Sq(); Debug.Log(s.Area());", "public class Sq : IExt { public int Area() { return 4; } }\n", TestName = "External_PlainClassImplementsExternalInterfaceUsedDirectly")]
        [TestCase("Debug.Log(1);",
            "public class Unused { public int Run() { var p = new ExtPlain(); IExt e = null; ExtDel d = x => x; var b = new ExtBox<int>(1); var s = new ExtStruct(); return p.Get() + ExtStatic.Twice(1) + d(1) + b.Val + s.X + 3.Ext() + (e == null ? 0 : e.Area()); } }\n" +
            "public class Mono : MonoBehaviour { public ExtMono m; void Start() { var p = new ExtPlain(); ExtDel d = x => x; Debug.Log(p.Get() + d(1)); } }\n",
            TestName = "External_OnlyInTypesUnrelatedToUdonSharp")]
        // enum の値を定数のまま int にするのは、UdonSharp でも通る（#280 のエラーにしない）
        [TestCase("Debug.Log((int)ExtEnum.B); int k = (int)ExtLib.ExtEnum.C; const int K = (int)ExtEnum.A; Debug.Log(k + K + nameof(ExtEnum));", "", TestName = "External_EnumAsIntConstant")]
        [TestCase("int n = 1; switch (n) { case (int)ExtEnum.A: Debug.Log(0); break; case (int)ExtEnum.B: Debug.Log(1); break; }", "", TestName = "External_EnumConstantInCaseLabel")]
        public void ExternalTypesThatCompile(string body, string extra)
        {
            using (new ExternalAssembly(External))
                AssertCompiles(new TestSource("ExtUser.cs", Behaviour(body, extra)));
        }

        /// <summary>
        /// U# のない asmdef の型のうち、UdonSharpBehaviour から使うと UdonSharp のエラーになるもの（README の「アセンブリ（asmdef）」のとおり）。
        /// 普通のクラスなどは書き換えの対象にならず、UdonSharp からは Udon にない外部の型に見える
        /// </summary>
        [TestCase("var p = new ExtPlain(); Debug.Log(p.Get());", "", "Method is not exposed to Udon: 'new ExtPlain()'", TestName = "External_PlainClass")]
        [TestCase("Debug.Log(ExtStatic.Twice(2));", "", "Method is not exposed to Udon: 'ExtStatic.Twice(2)'", TestName = "External_StaticMethod")]
        [TestCase("Debug.Log(3.Ext());", "", "Method is not exposed to Udon: '3.Ext()'", TestName = "External_ExtensionMethod")]
        [TestCase("var s = new ExtStruct(); s.X = 1; Debug.Log(s.X);", "", "is not exposed to Udon: 's.X'", TestName = "External_Struct")]
        [TestCase("var b = new ExtBox<int>(1); Debug.Log(b.Val);", "", "Method is not exposed to Udon: 'new ExtBox<int>(1)'", TestName = "External_GenericClass")]
        [TestCase("Debug.Log(ExtCollections.MakeList().Count);", "", "Method is not exposed to Udon: 'ExtCollections.MakeList()'", TestName = "External_ListReturn")]
        [TestCase("Debug.Log(m.M);", "", "Field is not exposed to Udon: 'm.M'", TestName = "External_MonoBehaviourField")]
        [TestCase("Debug.Log(b.U);", "", "Field is not exposed to Udon: 'b.U'", TestName = "External_UdonSharpBehaviourInNonUdonSharpAssembly")]
        [TestCase("var h = new Helper(); Debug.Log(h.Run());", "public class Helper { public int Run() { return new ExtPlain().Get(); } }\n", "Method is not exposed to Udon: 'new global::ExtLib.ExtPlain()'", TestName = "External_PlainClassFromUsedPlainClass")]
        [TestCase("var d = new Der(); Debug.Log(d.D);", "public class Der : ExtBase { public int D = 2; }\n", "ExtBase を継承したクラスは、UdonSharpBehaviour の中で使えません", TestName = "External_DerivedFromExternalClass")]
        // enum・インタフェース・デリゲートは Udon にない外部の型で、UdonSharp のままだと UASM の組み立ての TypeResolverException（#285）・
        // 内部の例外・ラムダの node type のエラーになり、原因が分からないので、本パッケージのエラーにする（#280）
        [TestCase("ExtEnum e = ExtEnum.B; if (e == ExtEnum.C) Debug.Log((int)e); switch (e) { case ExtEnum.A: break; }", "", "'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で", TestName = "External_Enum")]
        [TestCase("var h = new Helper(); Debug.Log(h.Run());", "public class Helper { public ExtEnum E; public int Run() { return ExtStatic.K + (int)E; } }\n", "'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で", TestName = "External_EnumInUsedPlainClass")]
        [TestCase("var e = ExtEnum.B; Debug.Log(e == ExtEnum.C);", "", "'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で", TestName = "External_EnumInVar")]
        [TestCase("Debug.Log(ExtEnum.B.ToString());", "", "'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で", TestName = "External_EnumValueMethod")]
        [TestCase("Debug.Log(ExtLib.ExtEnum.B);", "", "'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で", TestName = "External_EnumBoxedQualified")]
        [TestCase("IExt e = null; Debug.Log(e == null);", "", "'IExt' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）のインタフェースで", TestName = "External_InterfaceVariable")]
        [TestCase("IExt e = this; Debug.Log(e.Area());", "", "'IExt' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）のインタフェースで", TestName = "External_InterfaceImplementedByBehaviour")]
        [TestCase("IExt e = new Sq(); Debug.Log(e.Area());", "public class Sq : IExt { public int Area() { return 4; } }\n", "'IExt' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）のインタフェースで", TestName = "External_InterfaceImplementedByPlainClass")]
        [TestCase("ExtDel d = x => x; Debug.Log(d(1));", "", "'ExtDel' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）のデリゲート型で", TestName = "External_DelegateLambda")]
        [TestCase("Run(null);", "", "'ExtDel' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）のデリゲート型で", TestName = "External_DelegateParameter")]
        public void ExternalTypesThatAreErrors(string body, string extra, string message)
        {
            string fields = body.Contains("m.M") ? "public ExtMono m; " : body.Contains("b.U") ? "public ExtBehaviour b; "
                : body.Contains("Run(null)") ? "private void Run(ExtDel d) { } " : "";
            string source = Behaviour(body, extra).Replace("    private void Start()", "    " + fields + "\n    private void Start()");
            if (body.Contains("IExt e = this"))
                source = source.Replace(": UdonSharpBehaviour", ": UdonSharpBehaviour, IExt").Replace("    private void Start()", "    public int Area() { return 1; }\n    private void Start()");
            using (new ExternalAssembly(External))
                AssertError(message, new TestSource("ExtUser.cs", source));
        }
    }
}
