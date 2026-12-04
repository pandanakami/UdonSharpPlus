using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 型の種類・宣言の形ごとの網羅（#274）。それぞれの形を、UdonSharpBehaviour から使う／U# から使わない普通のクラスの中だけで使う／
    /// MonoBehaviour の中で使う、の 3 か所に書く。U# と関係のない場所では C# として通り、UdonSharpBehaviour から使うと通るか、
    /// 分かりやすいエラーになることを確かめる。record・init には、Unity で使うときと同じく IsExternalInit を自分で宣言する
    /// </summary>
    public class TypeFormTests
    {
        private static CompileResult Compile(string source) => UdonSharpTestCompiler.Compile(new TestSource("TUser.cs", source));

        public static readonly object[] Compiling =
        {
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec(int A, string B);
public class TUnused
{

    public void Run()
    {
        var r = new TRec(1, ""b""); var r2 = r with { A = 2 }; Debug.Log(r2.A + r.B + (r == r2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RecordInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec(int A, string B);
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var r = new TRec(1, ""b""); var r2 = r with { A = 2 }; Debug.Log(r2.A + r.B + (r == r2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RecordInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec2 { public int A { get; init; } public int Twice() { return A * 2; } }
public class TUnused
{

    public void Run()
    {
        var r = new TRec2 { A = 2 }; Debug.Log(r.Twice());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RecordClassWithBodyInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec2 { public int A { get; init; } public int Twice() { return A * 2; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var r = new TRec2 { A = 2 }; Debug.Log(r.Twice());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RecordClassWithBodyInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit { public int V { get; init; } }
public class TUnused
{

    public void Run()
    {
        var i = new TInit { V = 3 }; Debug.Log(i.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InitOnlyPropertyInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit { public int V { get; init; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var i = new TInit { V = 3 }; Debug.Log(i.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InitOnlyPropertyInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit2 { public int V { get; init; } public TInit2(int v) { V = v; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var i = new TInit2(3); Debug.Log(i.V);
    }
}

").SetName("InitOnlyPropertyViaConstructorFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit2 { public int V { get; init; } public TInit2(int v) { V = v; } }
public class TUnused
{

    public void Run()
    {
        var i = new TInit2(3); Debug.Log(i.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InitOnlyPropertyViaConstructorInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit2 { public int V { get; init; } public TInit2(int v) { V = v; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var i = new TInit2(3); Debug.Log(i.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InitOnlyPropertyViaConstructorInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public interface IRShape { int Area(); }
public class RSq : IRShape { public int Area() { return 4; } }
public record TRec3 { public event Action OnX; public int Run() { OnX?.Invoke(); var t = (a: 1, b: 2); t.a = 3; Func<int, int> f = x => x; IRShape s = new RSq(); return f(t.a) + s.Area(); } }

public class TUnused
{

    public void Run()
    {
        var r = new TRec3(); Debug.Log(r.Run());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RecordWithUnsupportedMembersUnusedInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public interface IRShape { int Area(); }
public class RSq : IRShape { public int Area() { return 4; } }
public record TRec3 { public event Action OnX; public int Run() { OnX?.Invoke(); var t = (a: 1, b: 2); t.a = 3; Func<int, int> f = x => x; IRShape s = new RSq(); return f(t.a) + s.Area(); } }
public class TUser : UdonSharpBehaviour { private void Start() { IRShape s = new RSq(); Debug.Log(s.Area()); } }

").SetName("RecordWithUnsupportedMembersOnlyDeclared"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec4(int A);
public class TUser : UdonSharpBehaviour { public int n; private void Start() { Debug.Log(n); } }

").SetName("RecordStructLikePositionalUsedInBehaviourFieldType"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUser : UdonSharpBehaviour
{
    public delegate int Calc(int v);
    private void Start()
    {
        Calc c = v => v + 1; Debug.Log(c(1));
    }
}

").SetName("NestedDelegateInBehaviourFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public enum Kind { X, Y } public Kind K = Kind.Y; }
public class TUnused
{

    public void Run()
    {
        var o = new TOuter(); Debug.Log((int)o.K + (int)TOuter.Kind.X);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NestedEnumInPlainClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public enum Kind { X, Y } public Kind K = Kind.Y; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var o = new TOuter(); Debug.Log((int)o.K + (int)TOuter.Kind.X);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NestedEnumInPlainClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public class In { public int V = 3; } public In Make() { return new In(); } }
public class TUnused
{

    public void Run()
    {
        var o = new TOuter(); Debug.Log(o.Make().V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NestedClassInPlainClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public class In { public int V = 3; } public In Make() { return new In(); } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var o = new TOuter(); Debug.Log(o.Make().V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NestedClassInPlainClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public abstract class TBase { public abstract int F(); } public class TDer : TBase { public override int F() { return 2; } }
public class TUnused
{

    public void Run()
    {
        TBase b = new TDer(); Debug.Log(b.F());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("AbstractPlainClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public abstract class TBase { public abstract int F(); } public class TDer : TBase { public override int F() { return 2; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        TBase b = new TDer(); Debug.Log(b.F());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("AbstractPlainClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public sealed class TSealed { public int V = 1; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var s = new TSealed(); Debug.Log(s.V);
    }
}

").SetName("SealedPlainClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public sealed class TSealed { public int V = 1; }
public class TUnused
{

    public void Run()
    {
        var s = new TSealed(); Debug.Log(s.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("SealedPlainClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public sealed class TSealed { public int V = 1; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var s = new TSealed(); Debug.Log(s.V);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("SealedPlainClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TUtil { public static int Twice(int x) { return x * 2; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        Debug.Log(TUtil.Twice(2));
    }
}

").SetName("StaticClassWithStaticMethodFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TUtil { public static int Twice(int x) { return x * 2; } }
public class TUnused
{

    public void Run()
    {
        Debug.Log(TUtil.Twice(2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticClassWithStaticMethodInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TUtil { public static int Twice(int x) { return x * 2; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        Debug.Log(TUtil.Twice(2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticClassWithStaticMethodInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TState { public static int Count; }
public class TUnused
{

    public void Run()
    {
        TState.Count++; Debug.Log(TState.Count);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticClassWithStaticFieldInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TState { public static int Count; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        TState.Count++; Debug.Log(TState.Count);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticClassWithStaticFieldInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public partial class TPart { public int A = 1; } public partial class TPart { public int B() { return A + 1; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var p = new TPart(); Debug.Log(p.B());
    }
}

").SetName("PartialPlainClassInTwoPartsFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public partial class TPart { public int A = 1; } public partial class TPart { public int B() { return A + 1; } }
public class TUnused
{

    public void Run()
    {
        var p = new TPart(); Debug.Log(p.B());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("PartialPlainClassInTwoPartsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public partial class TPart { public int A = 1; } public partial class TPart { public int B() { return A + 1; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var p = new TPart(); Debug.Log(p.B());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("PartialPlainClassInTwoPartsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TExt { public static int Twice(this int x) { return x * 2; } public static string Tag(this TExtTarget t) { return ""t"" + t.V; } } public class TExtTarget { public int V = 1; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        Debug.Log(3.Twice() + new TExtTarget().Tag());
    }
}

").SetName("ExtensionMethodClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TExt { public static int Twice(this int x) { return x * 2; } public static string Tag(this TExtTarget t) { return ""t"" + t.V; } } public class TExtTarget { public int V = 1; }
public class TUnused
{

    public void Run()
    {
        Debug.Log(3.Twice() + new TExtTarget().Tag());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ExtensionMethodClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TExt { public static int Twice(this int x) { return x * 2; } public static string Tag(this TExtTarget t) { return ""t"" + t.V; } } public class TExtTarget { public int V = 1; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        Debug.Log(3.Twice() + new TExtTarget().Tag());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ExtensionMethodClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
[AttributeUsage(AttributeTargets.Field)] public class TMarkAttribute : Attribute { public string Name; public TMarkAttribute(string n) { Name = n; } }
public class TUser : UdonSharpBehaviour
{
    [TMark(""x"")] public int _v;
    private void Start()
    {
        Debug.Log(_v);
    }
}

").SetName("CustomAttributeOnBehaviourFieldFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
[Serializable] public class TData { public int V = 1; }
public class TUser : UdonSharpBehaviour
{
    [NonSerialized] public TData _d = new TData();
    private void Start()
    {
        Debug.Log(_d.V);
    }
}

").SetName("SerializablePlainClassAsBehaviourFieldFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TPoint { public int X; public TPoint(int x) { X = x; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        TPoint p = new(2); List<int> l = new(); l.Add(p.X); Debug.Log(l.Count);
    }
}

").SetName("TargetTypedNewFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TPoint { public int X; public TPoint(int x) { X = x; } }
public class TUnused
{

    public void Run()
    {
        TPoint p = new(2); List<int> l = new(); l.Add(p.X); Debug.Log(l.Count);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("TargetTypedNewInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TPoint { public int X; public TPoint(int x) { X = x; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        TPoint p = new(2); List<int> l = new(); l.Add(p.X); Debug.Log(l.Count);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("TargetTypedNewInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUnused
{

    public void Run()
    {
        object o = 3; if (o is not null and int n) Debug.Log(n); int k = 4; if (k is > 1 and < 9 or 0) Debug.Log(k);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("IsNotAndOrPatternsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TMono : MonoBehaviour
{

    private void Start()
    {
        object o = 3; if (o is not null and int n) Debug.Log(n); int k = 4; if (k is > 1 and < 9 or 0) Debug.Log(k);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("IsNotAndOrPatternsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        Func<int, int> f = static x => x * 2; Debug.Log(f(2));
    }
}

").SetName("StaticLambdaFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUnused
{

    public void Run()
    {
        Func<int, int> f = static x => x * 2; Debug.Log(f(2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticLambdaInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TMono : MonoBehaviour
{

    private void Start()
    {
        Func<int, int> f = static x => x * 2; Debug.Log(f(2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("StaticLambdaInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
#nullable enable
public class TNull { public string? Name; public string Get() { return Name ?? """"; } }
#nullable restore
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var t = new TNull(); Debug.Log(t.Get());
    }
}

").SetName("NullableReferenceAnnotationsFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
#nullable enable
public class TNull { public string? Name; public string Get() { return Name ?? """"; } }
#nullable restore
public class TUnused
{

    public void Run()
    {
        var t = new TNull(); Debug.Log(t.Get());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NullableReferenceAnnotationsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
#nullable enable
public class TNull { public string? Name; public string Get() { return Name ?? """"; } }
#nullable restore
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var t = new TNull(); Debug.Log(t.Get());
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("NullableReferenceAnnotationsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TBox<T> where T : class { public T V; public TBox(T v) { V = v; } } public static class TPick { public static T First<T>(T a, T b) where T : IComparable { return a; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var b = new TBox<string>(""s""); Debug.Log(b.V + TPick.First(1, 2));
    }
}

").SetName("GenericConstraintsFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TBox<T> where T : class { public T V; public TBox(T v) { V = v; } } public static class TPick { public static T First<T>(T a, T b) where T : IComparable { return a; } }
public class TUnused
{

    public void Run()
    {
        var b = new TBox<string>(""s""); Debug.Log(b.V + TPick.First(1, 2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("GenericConstraintsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TBox<T> where T : class { public T V; public TBox(T v) { V = v; } } public static class TPick { public static T First<T>(T a, T b) where T : IComparable { return a; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var b = new TBox<string>(""s""); Debug.Log(b.V + TPick.First(1, 2));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("GenericConstraintsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TArgs { public static int Add(int a, int b = 2) { return a + b; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        Debug.Log(TArgs.Add(1) + TArgs.Add(b: 3, a: 1));
    }
}

").SetName("DefaultAndNamedArgumentsFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TArgs { public static int Add(int a, int b = 2) { return a + b; } }
public class TUnused
{

    public void Run()
    {
        Debug.Log(TArgs.Add(1) + TArgs.Add(b: 3, a: 1));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("DefaultAndNamedArgumentsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TArgs { public static int Add(int a, int b = 2) { return a + b; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        Debug.Log(TArgs.Add(1) + TArgs.Add(b: 3, a: 1));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("DefaultAndNamedArgumentsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TParams { public static int Sum(params int[] xs) { int s = 0; foreach (int x in xs) s += x; return s; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        Debug.Log(TParams.Sum(1, 2, 3));
    }
}

").SetName("ParamsFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TParams { public static int Sum(params int[] xs) { int s = 0; foreach (int x in xs) s += x; return s; } }
public class TUnused
{

    public void Run()
    {
        Debug.Log(TParams.Sum(1, 2, 3));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ParamsInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TParams { public static int Sum(params int[] xs) { int s = 0; foreach (int x in xs) s += x; return s; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        Debug.Log(TParams.Sum(1, 2, 3));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ParamsInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TRef { public void Inc(ref int x) { x++; } public bool Try(out int v) { v = 1; return true; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var t = new TRef(); int a = 1; t.Inc(ref a); t.Try(out int v); Debug.Log(a + v);
    }
}

").SetName("RefAndOutOnPlainClassMethodFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TRef { public void Inc(ref int x) { x++; } public bool Try(out int v) { v = 1; return true; } }
public class TUnused
{

    public void Run()
    {
        var t = new TRef(); int a = 1; t.Inc(ref a); t.Try(out int v); Debug.Log(a + v);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RefAndOutOnPlainClassMethodInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TRef { public void Inc(ref int x) { x++; } public bool Try(out int v) { v = 1; return true; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var t = new TRef(); int a = 1; t.Inc(ref a); t.Try(out int v); Debug.Log(a + v);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("RefAndOutOnPlainClassMethodInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TIn { public static int Get(in int x) { return x; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        int a = 2; Debug.Log(TIn.Get(in a));
    }
}

").SetName("InParameterFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TIn { public static int Get(in int x) { return x; } }
public class TUnused
{

    public void Run()
    {
        int a = 2; Debug.Log(TIn.Get(in a));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InParameterInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TIn { public static int Get(in int x) { return x; } }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        int a = 2; Debug.Log(TIn.Get(in a));
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("InParameterInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TConst { public const int K = 3; public readonly int R = 2; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var c = new TConst(); Debug.Log(TConst.K + c.R);
    }
}

").SetName("ConstAndReadonlyFieldsInPlainClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TConst { public const int K = 3; public readonly int R = 2; }
public class TUnused
{

    public void Run()
    {
        var c = new TConst(); Debug.Log(TConst.K + c.R);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ConstAndReadonlyFieldsInPlainClassInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TConst { public const int K = 3; public readonly int R = 2; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var c = new TConst(); Debug.Log(TConst.K + c.R);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("ConstAndReadonlyFieldsInPlainClassInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TProp { private int _v; public int V { get => _v; set { _v = value < 0 ? 0 : value; } } public int Double => _v * 2; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var p = new TProp(); p.V = 3; Debug.Log(p.Double);
    }
}

").SetName("PropertyWithLogicAndExpressionBodiedMembersFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TProp { private int _v; public int V { get => _v; set { _v = value < 0 ? 0 : value; } } public int Double => _v * 2; }
public class TUnused
{

    public void Run()
    {
        var p = new TProp(); p.V = 3; Debug.Log(p.Double);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("PropertyWithLogicAndExpressionBodiedMembersInUnusedClass"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TProp { private int _v; public int V { get => _v; set { _v = value < 0 ? 0 : value; } } public int Double => _v * 2; }
public class TMono : MonoBehaviour
{

    private void Start()
    {
        var p = new TProp(); p.V = 3; Debug.Log(p.Double);
    }
}
public class TUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }

").SetName("PropertyWithLogicAndExpressionBodiedMembersInMonoBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public abstract class TBaseB : UdonSharpBehaviour { public abstract int F(); public virtual int G() { return 1; } }
public class TUser : TBaseB
{
    public override int F() { return 2; }
    private void Start()
    {
        Debug.Log(F() + G());
    }
}

").SetName("AbstractBehaviourBaseFromBehaviour"),
        };

        [TestCaseSource(nameof(Compiling))]
        public void Compiles(string source)
        {
            CompileResult r = Compile(source);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        public static readonly object[] Errors =
        {
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec(int A, string B);
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var r = new TRec(1, ""b""); var r2 = r with { A = 2 }; Debug.Log(r2.A + r.B + (r == r2));
    }
}

", @"'TRec' : record は未対応です。普通のクラス（class）にしてください").SetName("RecordFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public record TRec2 { public int A { get; init; } public int Twice() { return A * 2; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var r = new TRec2 { A = 2 }; Debug.Log(r.Twice());
    }
}

", @"'TRec2' : record は未対応です。普通のクラス（class）にしてください").SetName("RecordClassWithBodyFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
public class TInit { public int V { get; init; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var i = new TInit { V = 3 }; Debug.Log(i.V);
    }
}

", @"普通のクラスのオブジェクト初期化子（new X { a = 1 }）は未対応です").SetName("InitOnlyPropertyFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUser : UdonSharpBehaviour
{
    public enum Mode { A, B }
    private void Start()
    {
        Mode m = Mode.B; Debug.Log((int)m);
    }
}

", @"Nested type declarations are not currently supported by U#").SetName("NestedEnumInBehaviourFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public class TUser : UdonSharpBehaviour
{
    public class Inner { public int V; }
    private void Start()
    {
        var n = new Inner(); n.V = 2; Debug.Log(n.V);
    }
}

", @"'Inner' : 入れ子のクラスは未対応です。名前空間の直下に宣言してください").SetName("NestedClassInBehaviourFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TImpl : TUser.INested { public int A() { return 1; } }
public class TUser : UdonSharpBehaviour
{
    public interface INested { int A(); }
    private void Start()
    {
        INested x = new TImpl(); Debug.Log(x.A());
    }
}

", @"Nested type declarations are not currently supported by U#").SetName("NestedInterfaceInBehaviourFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public enum Kind { X, Y } public Kind K = Kind.Y; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var o = new TOuter(); Debug.Log((int)o.K + (int)TOuter.Kind.X);
    }
}

", @"'TOuter.Kind' : クラスの中の型宣言は未対応です").SetName("NestedEnumInPlainClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class TOuter { public class In { public int V = 3; } public In Make() { return new In(); } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        var o = new TOuter(); Debug.Log(o.Make().V);
    }
}

", @"'In' : 入れ子のクラスは未対応です。名前空間の直下に宣言してください").SetName("NestedClassInPlainClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public abstract class TBase { public abstract int F(); } public class TDer : TBase { public override int F() { return 2; } }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        TBase b = new TDer(); Debug.Log(b.F());
    }
}

", @"'TDer.F' : override は未対応です").SetName("AbstractPlainClassFromBehaviour"),
            new TestCaseData(@"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public static class TState { public static int Count; }
public class TUser : UdonSharpBehaviour
{

    private void Start()
    {
        TState.Count++; Debug.Log(TState.Count);
    }
}

", @"'TState.Count' : static フィールドは非対応です（UdonSharp と同じ）").SetName("StaticClassWithStaticFieldFromBehaviour"),
        };

        [TestCaseSource(nameof(Errors))]
        public void ReportsAnError(string source, string message)
        {
            CompileResult r = Compile(source);
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error") && d.Contains(message)),
                "expected: " + message + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }
    }
}
