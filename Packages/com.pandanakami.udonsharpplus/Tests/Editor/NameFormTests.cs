using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 名前空間・名前ごとの網羅（#275）。生成する名前（__cls_…・__if_…・__Tuple_…）は型の完全名から作るので、名前空間・同じ名前の型・
    /// using の別名・using static・global::・日本語の名前・キーワードの名前（@int など）・同じ名前のジェネリック・名前の途中の __ で通ることを確かめる。
    /// __ で始まる名前は、生成する名前とぶつかることがあるので使わない（README）
    /// </summary>
    public class NameFormTests
    {
        public static readonly object[] Cases =
        {
            new TestCaseData(@"using UdonSharp; using UnityEngine; using NsA;
namespace NsA
{
    public interface IShape { int Area(); }
    public class Square : IShape { public int S = 2; public int Area() { return S * S; } }
    public class Box<T> { public T V; public Box(T v) { V = v; } }
    public delegate int Op(int x);
    public enum Kind { A, B }
}
public class NUser : UdonSharpBehaviour { private void Start() { IShape s = new Square(); var b = new Box<int>(1); Op o = x => x; Debug.Log(s.Area() + b.V + o(1) + (int)Kind.B); } }
").SetName("N1_TypesInANamespaceUsedFromAGlobalBehaviour"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
namespace Outer { namespace Inner { public interface IShape { int Area(); } public class Square : IShape { public int Area() { return 4; } } } }
namespace Outer.Inner.Deep
{
    public class NUser : UdonSharpBehaviour { private void Start() { IShape s = new Square(); var t = (1, 2); System.Func<int, int> f = x => x; Debug.Log(s.Area() + t.Item1 + f(1)); } }
}
").SetName("N2_BehaviourInANestedNamespace"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
namespace NsA { public interface IShape { int Area(); } public class Item : IShape { public int Area() { return 1; } } public class Box<T> { public T V; public Box(T v) { V = v; } } public delegate int Op(int x); public enum Kind { A, B } }
namespace NsB { public interface IShape { int Area(); } public class Item : IShape { public int Area() { return 2; } } public class Box<T> { public T V; public Box(T v) { V = v; } } public delegate int Op(int x); public enum Kind { C, D } }
public class NUser : UdonSharpBehaviour
{
    private void Start()
    {
        NsA.IShape a = new NsA.Item(); NsB.IShape b = new NsB.Item();
        var ba = new NsA.Box<int>(1); var bb = new NsB.Box<string>(""s"");
        NsA.Op oa = x => x + 1; NsB.Op ob = x => x + 2;
        Debug.Log(a.Area() + b.Area() + ba.V + bb.V + oa(1) + ob(1) + (int)NsA.Kind.B + (int)NsB.Kind.D);
    }
}
").SetName("N3_SameSimpleNamesInTwoNamespaces"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class Item { public int V = 1; }
public interface IShape { int Area(); }
public class Sq : IShape { public int Area() { return 3; } }
namespace NsA { public class Item { public int V = 2; } public interface IShape { int Area(); } public class Sq : IShape { public int Area() { return 5; } } }
public class NUser : UdonSharpBehaviour { private void Start() { var a = new Item(); var b = new NsA.Item(); IShape s = new Sq(); NsA.IShape t = new NsA.Sq(); Debug.Log(a.V + b.V + s.Area() + t.Area()); } }
").SetName("N4_SameNameInTheGlobalNamespaceAndInANamespace"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
using Sq = NsA.Square;
using Shape = NsA.IShape;
using IntList = System.Collections.Generic.List<int>;
using IntBox = NsA.Box<int>;
namespace NsA { public interface IShape { int Area(); } public class Square : IShape { public int Area() { return 4; } } public class Box<T> { public T V; public Box(T v) { V = v; } } }
public class NUser : UdonSharpBehaviour { private IntList _l = new IntList(); private void Start() { Shape s = new Sq(); var b = new IntBox(2); _l.Add(s.Area()); Debug.Log(_l.Count + b.V); } }
").SetName("N5_UsingAliases"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
using static NsA.Util;
using static UnityEngine.Mathf;
namespace NsA { public static class Util { public static int Twice(int x) { return x * 2; } public static int Inc(this int x) { return x + 1; } public const int K = 3; } }
public class NUser : UdonSharpBehaviour { private void Start() { Debug.Log(Twice(K) + 1.Inc() + Max(1, 2)); } }
").SetName("N6_UsingStatic"),
            new TestCaseData(@"namespace NsA { public interface IShape { int Area(); } public class Square : global::NsA.IShape { public int Area() { return 4; } } }
public class NUser : global::UdonSharp.UdonSharpBehaviour
{
    private global::System.Collections.Generic.List<int> _l = new global::System.Collections.Generic.List<int>();
    private void Start() { global::NsA.IShape s = new global::NsA.Square(); _l.Add(s.Area()); System.Func<int, int> f = x => x; global::UnityEngine.Debug.Log(_l.Count + f(1)); }
}
").SetName("N7_GlobalAndFullyQualifiedNamesWithoutUsing"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface IA { int A(); }
public interface IB { int B(); }
public class C1 : IA, IB { public int A() { return 1; } public int B() { return 2; } }
public class C2 : IA { public int A() { return 3; } }
public static class Helpers { public static int Sum(IA x, IB y) { return x.A() + y.B(); } }
public class NUser : UdonSharpBehaviour { private void Start() { var c = new C1(); IA a = new C2(); Debug.Log(Helpers.Sum(c, c) + a.A()); } }
").SetName("N8_SeveralPlainClassesInterfacesAndABehaviourInOneFileWhoseNameDiffersFromThePlainClasses"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface IA { int A(); }
public class C1 : IA { public int A() { return 1; } }
public class NUser : UdonSharpBehaviour { public NOther other; private void Start() { IA a = new C1(); Debug.Log(a.A() + other.Get()); } }
public class NOther : UdonSharpBehaviour { public int Get() { IA a = new C1(); var t = (1, 2); return a.A() + t.Item2; } }
").SetName("N9_TwoBehavioursInOneFile"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface I__Shape { int Ar__ea(); }
public class My__Square : I__Shape { public int s__ize = 2; public int Ar__ea() { return s__ize * s__ize; } }
public class Box__<T> { public T V; public Box__(T v) { V = v; } }
public class NUser : UdonSharpBehaviour { private int __field = 1; private int Do__It() { return 1; } private void Start() { I__Shape s = new My__Square(); var b = new Box__<int>(2); Debug.Log(s.Ar__ea() + b.V + __field + Do__It()); } }
").SetName("N10_NamesWithDoubleUnderscores"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface I形 { int 面積(); }
public class 四角 : I形 { public int 辺 = 2; public int 面積() { return 辺 * 辺; } }
public class 箱<T> { public T 中身; public 箱(T v) { 中身 = v; } }
public class NUser : UdonSharpBehaviour { private int 点数 = 1; private void Start() { I形 s = new 四角(); var b = new 箱<int>(2); var t = (数: 1, 名前: ""a""); Debug.Log(s.面積() + b.中身 + t.数 + 点数); } }
").SetName("N12_JapaneseIdentifiers"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface @interface { int @int(); }
public class @class : @interface { public int @event = 2; public int @int() { return @event; } }
public class NUser : UdonSharpBehaviour { private void Start() { @interface s = new @class(); int @if = 1; System.Func<int, int> @delegate = @x => @x; Debug.Log(s.@int() + @if + @delegate(1)); } }
").SetName("N13_KeywordIdentifiersWith"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class Box { public int V = 1; }
public class Box<T> { public T V; public Box(T v) { V = v; } }
public class Box<T, U> { public T A; public U B; public Box(T a, U b) { A = a; B = b; } }
public class NUser : UdonSharpBehaviour { private void Start() { var a = new Box(); var b = new Box<int>(2); var c = new Box<int, string>(3, ""c""); Debug.Log(a.V + b.V + c.A + c.B); } }
").SetName("N14_GenericAndNonGenericClassesWithTheSameName"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
namespace NsA { public interface IGet { int Get(); } public class A1 : IGet { public int Get() { return 1; } } }
namespace NsB { public interface IGet { int Get(); } public class B1 : IGet { public int Get() { return 2; } } }
public class NUser : UdonSharpBehaviour { private void Start() { NsA.IGet a = new NsA.A1(); NsB.IGet b = new NsB.B1(); Debug.Log(a.Get() + b.Get()); } }
").SetName("N15_SameMethodSignatureInInterfacesOfTwoNamespaces"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
namespace Shapes { public class Shapes { public int V = 1; } public interface IShapes { int Get(); } public class Impl : IShapes { public int Get() { return 2; } } }
public class NUser : UdonSharpBehaviour { private void Start() { var s = new Shapes.Shapes(); Shapes.IShapes i = new Shapes.Impl(); Debug.Log(s.V + i.Get()); } }
").SetName("N16_TypeWithTheSameNameAsItsNamespace"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
namespace Game { public class Random { public int Next() { return 4; } } public class Debug { public static void Log(object o) { UnityEngine.Debug.Log(o); } } }
public class NUser : UdonSharpBehaviour { private void Start() { var r = new Game.Random(); Game.Debug.Log(r.Next()); UnityEngine.Debug.Log(UnityEngine.Random.Range(0, 1)); } }
").SetName("N17_PlainClassNamedLikeAUnityEngineType"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface @interface { int Get(); }
public class Impl : @interface { public int Get() { return 2; } }
public class NUser : UdonSharpBehaviour { private void Start() { @interface s = new Impl(); Debug.Log(s.Get()); } }
").SetName("K1_InterfaceNamedInterface"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface IShape { int @int(); }
public class Impl : IShape { public int @int() { return 2; } }
public class NUser : UdonSharpBehaviour { private void Start() { IShape s = new Impl(); Debug.Log(s.@int()); } }
").SetName("K2_InterfaceMethodNamedInt"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class @class { public int V = 2; public int Get() { return V; } }
public class NUser : UdonSharpBehaviour { private void Start() { var c = new @class(); Debug.Log(c.Get()); } }
").SetName("K3_ClassNamedClass"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class Thing { public int @event = 2; public int Get() { return @event; } }
public class NUser : UdonSharpBehaviour { private void Start() { var c = new Thing(); c.@event = 3; Debug.Log(c.Get() + c.@event); } }
").SetName("K4_FieldNamedEventInPlainClass"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class NUser : UdonSharpBehaviour { private void Start() { int @if = 1; System.Func<int, int> @delegate = @x => @x + @if; Debug.Log(@delegate(1)); } }
").SetName("K5_LocalIfAndLambdaParameterX"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class Thing { public int @return() { return 1; } }
public class NUser : UdonSharpBehaviour { private void Start() { var t = new Thing(); Debug.Log(t.@return()); } }
").SetName("K6_MethodNamedReturnInPlainClass"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class NUser : UdonSharpBehaviour { private int @base() { return 1; } private void Start() { Debug.Log(@base()); } }
").SetName("K7_BehaviourMethodNamedBase"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public delegate int @delegate(int x);
public class NUser : UdonSharpBehaviour { private void Start() { @delegate d = x => x + 1; Debug.Log(d(1)); } }
").SetName("K8_DelegateTypeNamedDelegate"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class NUser : UdonSharpBehaviour { private void Start() { var t = (@int: 1, @string: ""a""); Debug.Log(t.@int + t.@string); } }
").SetName("K9_TupleElementNamedInt"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class @object<T> { public T V; public @object(T v) { V = v; } }
public class NUser : UdonSharpBehaviour { private void Start() { var o = new @object<int>(1); Debug.Log(o.V); } }
").SetName("K10_GenericClassNamedObjectWithTypeParameter"),
            new TestCaseData(@"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class NUser : UdonSharpBehaviour { private List<int> @params = new List<int>(); private void Start() { @params.Add(1); foreach (var @in in @params) Debug.Log(@in); } }
").SetName("K11_ListFieldNamedParams"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public class NUser : UdonSharpBehaviour { private void Start() { var a = new { @class = 1, @new = ""n"" }; Debug.Log(a.@class + a.@new); } }
").SetName("K12_AnonymousTypeMemberNamedClass"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public enum @enum { @default, @case }
public class NUser : UdonSharpBehaviour { private void Start() { @enum e = @enum.@case; Debug.Log((int)e); } }
").SetName("K13_EnumNamedEnum"),
            new TestCaseData(@"using UdonSharp; using UnityEngine;
public interface IShape { int Scale(int @class, int @event = 1); }
public class Impl : IShape { public int Scale(int @class, int @event = 1) { return @class * @event; } }
public class NUser : UdonSharpBehaviour, IShape { public int Scale(int @class, int @event = 1) { return @class + @event; } private void Start() { IShape a = new Impl(); IShape b = this; Debug.Log(a.Scale(2, 3) + b.Scale(@class: 1)); } }
").SetName("K14_InterfaceMethodWithKeywordParameterNames"),
        };

        [TestCaseSource(nameof(Cases))]
        public void Compiles(string source)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("NUser.cs", source));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }
    }
}
