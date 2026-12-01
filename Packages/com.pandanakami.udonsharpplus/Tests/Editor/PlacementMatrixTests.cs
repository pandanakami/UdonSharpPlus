using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 書く場所ごとの網羅（#249）。Plus の書き換えが、どこに書いた C# のコードも壊さないことを確かめる。
    /// 列（書く場所）は UdonSharpBehaviour・U# から使う普通のクラス・U# から使わない普通のクラス・MonoBehaviour と ScriptableObject・struct、
    /// 行は「その場所だけで C# の機能を使う（1-1〜1-12）」と「U# と共用の型を使う（2-1〜2-9）」。行と列の一覧は #249 にある。
    /// ここには通るマスだけを置く（通らないマスは、直すときにそのチケットで足す）。テスト名は「列_行_書き方」
    /// </summary>
    public class PlacementMatrixTests
    {
        /// <summary>U# と共用の型。PmAnchor が使うので、どれも「U# から使う」型になる</summary>
        private const string Shared = @"using System.Collections;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;

public interface IPmShape { int A(); }
public delegate int PmDel(int x);

// U# から使う普通のクラス（PmAnchor が使う）
public class PmPlain : IPmShape
{
    public int V = 1;
    public IPmShape F;
    public IPmShape[] Arr = new IPmShape[1];
    public List<int> L = new List<int>();
    public Dictionary<string, int> D = new Dictionary<string, int>();
    public System.Func<int, int> Fn;
    public PmDel Dl;
    public int A() { return V; }
    public IPmShape Self() { return this; }
    public IPmShape[] Many() { return new IPmShape[] { this }; }
    public int Sum(IPmShape o) { return A() + o.A(); }
    public List<int> MakeList() { return new List<int> { 1 }; }
    public int Count(List<int> l) { return l.Count; }
    public int Apply(System.Func<int, int> f) { return f(V); }
    public (int, string) Tup() { return (V, ""a""); }
    public T Id<T>(T v) { return v; }
    public static PmPlain operator +(PmPlain a, PmPlain b) { var r = new PmPlain(); r.V = a.V + b.V; return r; }
}

public class PmBox<T>
{
    public T Val;
    public PmBox(T v) { Val = v; }
    public T Get() { return Val; }
}

// U# から使う UdonSharpBehaviour
public class PmPeer : UdonSharpBehaviour, IPmShape
{
    public int V = 1;
    public IPmShape F;
    public IPmShape[] Arr = new IPmShape[1];
    [System.NonSerialized] public List<int> L = new List<int>();
    [System.NonSerialized] public Dictionary<string, int> D = new Dictionary<string, int>();
    public System.Func<int, int> Fn;
    public PmDel Dl;
    public int A() { return V; }
    public IPmShape Self() { return this; }
    public IPmShape[] Many() { return new IPmShape[] { this }; }
    public int Sum(IPmShape o) { return A() + o.A(); }
    public List<int> MakeList() { return new List<int> { 1 }; }
    public int Count(List<int> l) { return l.Count; }
    public int Apply(System.Func<int, int> f) { return f(V); }
    public (int, string) Tup() { return (V, ""a""); }
    public T Id<T>(T v) { return v; }
    public IEnumerator Co() { yield return null; }
}

// 上の型を U# から使う（「U# から使う」にするため）
public class PmAnchor : UdonSharpBehaviour
{
    public PmPeer peer;
    private void Start()
    {
        var s = new PmPlain();
        IPmShape i = s;
        Debug.Log(i.A() + s.Sum(s) + s.Self().A() + s.Many().Length + s.Count(s.MakeList()) + s.Apply(x => x) + s.Tup().Item1 + s.Id(1) + (s + s).V + s.L.Count + s.D.Count);
        var b = new PmBox<int>(1);
        Debug.Log(b.Get());
        PmDel d = x => x;
        Debug.Log(d(1));
        Debug.Log(peer.A());
    }
}
";

        private const string Usings = "using System.Collections;\nusing System.Collections.Generic;\nusing System.Linq;\nusing UdonSharp;\nusing UnityEngine;\nusing Cysharp.Threading.Tasks;\n";

        private static void AssertCompiles(string source)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("PmShared.cs", Shared), new TestSource("PmUser.cs", source));
            Assert.That(r.HasErrors, Is.False, string.Join("\n", r.Diagnostics) + "\n----\n" + source);
        }

        // ---- 列：UdonSharpBehaviour の中（#262） ----

        [TestCase("public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this, new PmOwnImpl() }; foreach (var x in a) Debug.Log(x.A()); object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "Usb_1_1_InterfaceOwn")]
        [TestCase("public IPmOwn Get() { return new PmOwnImpl(); } public IPmOwn[] All() { return new IPmOwn[] { this }; } public int A() { return 2; }", "IPmOwn r = Get(); Debug.Log(r.A() + Get().A() + All()[0].A()); var v = Get(); Debug.Log(v.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "Usb_1_1_InterfaceReturningMethod")]
        [TestCase("IPmOwn _f; IPmOwn[] _arr = new IPmOwn[2]; int Use(IPmOwn x) { return x.A(); }", "_f = new PmOwnImpl(); _arr[0] = _f; Debug.Log(Use(_f) + Use(new PmOwnImpl()) + _arr[0].A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "", TestName = "Usb_1_1_InterfaceFieldAndParameter")]
        [TestCase("", "var p = new PmPc(2); p.P = 3; Debug.Log(p.Get() + p.P + PmPc.Make().X);", "public class PmPc { public int X; public int P { get; set; } public PmPc(int x) { X = x; } public int Get() { return X; } public static PmPc Make() { return new PmPc(1); } }\n", "", TestName = "Usb_1_2_PlainClass")]
        [TestCase("", "var b = new PmGb<int>(1); var s = new PmGb<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "public class PmGb<T> { public T V; public PmGb(T v) { V = v; } public T Get() { return V; } }\n", "", TestName = "Usb_1_3_GenericClass")]
        [TestCase("T Id<T>(T v) { return v; } static T Pick<T>(T a, T b) { return a; }", "Debug.Log(Id(1) + Id(\"a\") + Pick(1, 2));", "", "", TestName = "Usb_1_3_GenericMethod")]
        [TestCase("List<int> _l = new List<int>(); Dictionary<string, int> _d = new Dictionary<string, int>(); List<int> Make() { return new List<int> { 1 }; } int Count(List<int> l) { return l.Count; }", "_l.Add(1); _d[\"a\"] = 1; foreach (var x in _l) Debug.Log(x); foreach (var kv in _d) Debug.Log(kv.Key + kv.Value); Debug.Log(Count(Make()) + _l.Count + _d.Count);", "", "", TestName = "Usb_1_4_ListAndDictionary")]
        [TestCase("List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0));", "", "", TestName = "Usb_1_5_LambdaAndLinq")]
        [TestCase("", "var a = new { X = 1, Name = \"a\" }; Debug.Log(a.X + a.Name + a);", "", "", TestName = "Usb_1_6_AnonymousType")]
        [TestCase("(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "Usb_1_7_Tuple")]
        [TestCase("", "var v = new PmOv(1) + new PmOv(2); int i = v; PmOv w = (PmOv)3; Debug.Log(i + w.X);", "public class PmOv { public int X; public PmOv(int x) { X = x; } public static PmOv operator +(PmOv a, PmOv b) { return new PmOv(a.X + b.X); } public static implicit operator int(PmOv v) { return v.X; } public static explicit operator PmOv(int x) { return new PmOv(x); } }\n", "", TestName = "Usb_1_8_Operators")]
        [TestCase("IEnumerator Co() { yield return null; yield return new WaitForSeconds(1f); yield return StartCoroutine(Child()); } IEnumerator Child() { yield return null; }", "StartCoroutine(Co()); StopAllCoroutines();", "", "", TestName = "Usb_1_9_Coroutine")]
        [TestCase("async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; } async UniTaskVoid Run() { var x = await Add(1, 2); Debug.Log(x); await UniTask.Delay(100); }", "Run().Forget();", "", "", TestName = "Usb_1_10_UniTask")]
        [TestCase("System.Func<int, int> _f; PmOwnDel _d; int Twice(int v) { return v * 2; }", "_f = x => x + 1; _d = Twice; System.Action a = delegate { Debug.Log(1); }; int Local(int v) => v * 3; System.Func<int, int> g = Local; Debug.Log(_f(1) + _d(2) + g(3)); a(); if (_f != null) _f(1);", "public delegate int PmOwnDel(int x);\n", "", TestName = "Usb_1_11_Delegates")]
        [TestCase("", "int k = 3; switch (k) { case > 2 and < 5: Debug.Log(k); break; case 1 or 2: break; }", "", "", TestName = "Usb_1_12_PatternSwitch")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "Usb_2_1_PlainMembers")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); IPmShape s = q; Debug.Log(s.A() + q.Sum(q));", "", "", TestName = "Usb_2_2_PlainInterfaceVariableAndParameter")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); IPmShape r = q.Self(); Debug.Log(r.A() + q.Self().A() + q.Many()[0].A()); var v = q.Self(); Debug.Log(v.A());", "", "", TestName = "Usb_2_2_PlainInterfaceReturn")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); q.F = q; q.Arr[0] = q; IPmShape f = q.F; IPmShape[] a = q.Arr; Debug.Log(f.A() + a[0].A());", "", "", TestName = "Usb_2_2_PlainInterfaceFieldAndArray")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); q.L.Add(1); q.D[\"a\"] = 1; List<int> l = q.L; Dictionary<string, int> d = q.D; Debug.Log(l.Count + d.Count + q.Count(q.MakeList()) + q.Count(new List<int>()));", "", "", TestName = "Usb_2_3_PlainListAndDictionary")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "Usb_2_4_PlainDelegateFieldAndParameter")]
        [TestCase("public PmPeer peer;", "var q = new PmPlain(); var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1);", "", "", TestName = "Usb_2_5_PlainTupleReturn")]
        [TestCase("public PmPeer peer;", "var q = peer; q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "Usb_2_1_BehaviourMembers")]
        [TestCase("public PmPeer peer;", "var q = peer; IPmShape s = q; Debug.Log(s.A() + q.Sum(q));", "", "", TestName = "Usb_2_2_BehaviourInterfaceVariableAndParameter")]
        [TestCase("public PmPeer peer;", "var q = peer; IPmShape r = q.Self(); Debug.Log(r.A() + q.Self().A() + q.Many()[0].A()); var v = q.Self(); Debug.Log(v.A());", "", "", TestName = "Usb_2_2_BehaviourInterfaceReturn")]
        [TestCase("public PmPeer peer;", "var q = peer; q.F = q; q.Arr[0] = q; IPmShape f = q.F; IPmShape[] a = q.Arr; Debug.Log(f.A() + a[0].A());", "", "", TestName = "Usb_2_2_BehaviourInterfaceFieldAndArray")]
        [TestCase("public PmPeer peer;", "var q = peer; q.L.Add(1); q.D[\"a\"] = 1; List<int> l = q.L; Dictionary<string, int> d = q.D; Debug.Log(l.Count + d.Count + q.Count(q.MakeList()) + q.Count(new List<int>()));", "", "", TestName = "Usb_2_3_BehaviourListAndDictionary")]
        [TestCase("public PmPeer peer;", "var q = peer; q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "Usb_2_4_BehaviourDelegateFieldAndParameter")]
        [TestCase("public PmPeer peer;", "var q = peer; var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1);", "", "", TestName = "Usb_2_5_BehaviourTupleReturn")]
        [TestCase("", "PmDel d = x => x * 2; Debug.Log(d(2));", "", "", TestName = "Usb_2_4_OwnDelegateType")]
        [TestCase("", "var q = new PmPlain(); Debug.Log(q.Id(1) + q.Id(\"a\"));", "", "", TestName = "Usb_2_6_PlainGenericMethod")]
        [TestCase("", "var b = new PmBox<int>(1); var s = new PmBox<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "", "", TestName = "Usb_2_6_GenericClass")]
        [TestCase("", "var v = new PmPlain() + new PmPlain(); Debug.Log(v.V);", "", "", TestName = "Usb_2_7_PlainOperator")]
        public void InUdonSharpBehaviour(string members, string body, string extra, string implements)
        {
            string bases = implements == "" ? "UdonSharpBehaviour" : "UdonSharpBehaviour, " + implements;
            AssertCompiles(Usings + extra + "\npublic class PmUser : " + bases + "\n{\n    " + members + "\n\n    private void Start()\n    {\n        " + body + "\n    }\n}\n");
        }

        // ---- 列：U# から使う普通のクラスの中（#263） ----

        /// <summary>PmUser（UdonSharpBehaviour）が使う普通のクラス PmPlainUser の中に書く</summary>
        [TestCase("public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this, new PmOwnImpl() }; foreach (var x in a) Debug.Log(x.A()); object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "PlainUsed_1_1_InterfaceOwn")]
        [TestCase("public IPmOwn Get() { return new PmOwnImpl(); } public IPmOwn[] All() { return new IPmOwn[] { this }; } public int A() { return 2; }", "IPmOwn r = Get(); Debug.Log(r.A() + Get().A() + All()[0].A()); var v = Get(); Debug.Log(v.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "PlainUsed_1_1_InterfaceReturningMethod")]
        [TestCase("IPmOwn _f; IPmOwn[] _arr = new IPmOwn[2]; int Use(IPmOwn x) { return x.A(); }", "_f = new PmOwnImpl(); _arr[0] = _f; Debug.Log(Use(_f) + Use(new PmOwnImpl()) + _arr[0].A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "", TestName = "PlainUsed_1_1_InterfaceFieldAndParameter")]
        [TestCase("", "var p = new PmPc(2); p.P = 3; Debug.Log(p.Get() + p.P + PmPc.Make().X);", "public class PmPc { public int X; public int P { get; set; } public PmPc(int x) { X = x; } public int Get() { return X; } public static PmPc Make() { return new PmPc(1); } }\n", "", TestName = "PlainUsed_1_2_PlainClass")]
        [TestCase("public int P { get; set; } public PmPlainUser() { P = 1; } static int Next(int n) { return n + 1; }", "P = 2; Debug.Log(P + Next(1) + this.P);", "", "", TestName = "PlainUsed_1_2_OwnConstructorPropertyStaticMethod")]
        [TestCase("", "var b = new PmGb<int>(1); var s = new PmGb<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "public class PmGb<T> { public T V; public PmGb(T v) { V = v; } public T Get() { return V; } }\n", "", TestName = "PlainUsed_1_3_GenericClass")]
        [TestCase("T Id<T>(T v) { return v; } static T Pick<T>(T a, T b) { return a; }", "Debug.Log(Id(1) + Id(\"a\") + Pick(1, 2));", "", "", TestName = "PlainUsed_1_3_GenericMethod")]
        [TestCase("List<int> _l = new List<int>(); Dictionary<string, int> _d = new Dictionary<string, int>(); List<int> Make() { return new List<int> { 1 }; } int Count(List<int> l) { return l.Count; }", "_l.Add(1); _d[\"a\"] = 1; foreach (var x in _l) Debug.Log(x); foreach (var kv in _d) Debug.Log(kv.Key + kv.Value); Debug.Log(Count(Make()) + _l.Count + _d.Count);", "", "", TestName = "PlainUsed_1_4_ListAndDictionary")]
        [TestCase("List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0));", "", "", TestName = "PlainUsed_1_5_LambdaAndLinq")]
        [TestCase("", "var a = new { X = 1, Name = \"a\" }; Debug.Log(a.X + a.Name + a);", "", "", TestName = "PlainUsed_1_6_AnonymousType")]
        [TestCase("(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "PlainUsed_1_7_Tuple")]
        [TestCase("", "var v = new PmOv(1) + new PmOv(2); int i = v; PmOv w = (PmOv)3; Debug.Log(i + w.X);", "public class PmOv { public int X; public PmOv(int x) { X = x; } public static PmOv operator +(PmOv a, PmOv b) { return new PmOv(a.X + b.X); } public static implicit operator int(PmOv v) { return v.X; } public static explicit operator PmOv(int x) { return new PmOv(x); } }\n", "", TestName = "PlainUsed_1_8_Operators")]
        [TestCase("public int V = 1; public static PmPlainUser operator +(PmPlainUser a, PmPlainUser b) { var r = new PmPlainUser(); r.V = a.V + b.V; return r; }", "var v = this + new PmPlainUser(); Debug.Log(v.V);", "", "", TestName = "PlainUsed_1_8_OwnOperator")]
        [TestCase("System.Func<int, int> _f; PmOwnDel _d; int Twice(int v) { return v * 2; }", "_f = x => x + 1; _d = Twice; System.Action a = delegate { Debug.Log(1); }; int Local(int v) => v * 3; System.Func<int, int> g = Local; Debug.Log(_f(1) + _d(2) + g(3)); a(); if (_f != null) _f(1);", "public delegate int PmOwnDel(int x);\n", "", TestName = "PlainUsed_1_11_Delegates")]
        [TestCase("", "int k = 3; switch (k) { case > 2 and < 5: Debug.Log(k); break; case 1 or 2: break; }", "", "", TestName = "PlainUsed_1_12_PatternSwitch")]
        [TestCase("", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "PlainUsed_2_1_PlainMembers")]
        [TestCase("", "var q = new PmPlain(); IPmShape s = q; Debug.Log(s.A() + q.Sum(q));", "", "", TestName = "PlainUsed_2_2_PlainInterfaceVariableAndParameter")]
        [TestCase("", "var q = new PmPlain(); IPmShape r = q.Self(); Debug.Log(r.A() + q.Self().A() + q.Many()[0].A()); var v = q.Self(); Debug.Log(v.A());", "", "", TestName = "PlainUsed_2_2_PlainInterfaceReturn")]
        [TestCase("", "var q = new PmPlain(); q.F = q; q.Arr[0] = q; IPmShape f = q.F; IPmShape[] a = q.Arr; Debug.Log(f.A() + a[0].A());", "", "", TestName = "PlainUsed_2_2_PlainInterfaceFieldAndArray")]
        [TestCase("", "var q = new PmPlain(); q.L.Add(1); q.D[\"a\"] = 1; List<int> l = q.L; Dictionary<string, int> d = q.D; Debug.Log(l.Count + d.Count + q.Count(q.MakeList()) + q.Count(new List<int>()));", "", "", TestName = "PlainUsed_2_3_PlainListAndDictionary")]
        [TestCase("", "var q = new PmPlain(); q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "PlainUsed_2_4_PlainDelegateFieldAndParameter")]
        [TestCase("", "var q = new PmPlain(); var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1);", "", "", TestName = "PlainUsed_2_5_PlainTupleReturn")]
        [TestCase("", "var q = new PmPlain(); Debug.Log(q.Id(1) + q.Id(\"a\"));", "", "", TestName = "PlainUsed_2_6_PlainGenericMethod")]
        [TestCase("", "var q = peer; q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "PlainUsed_2_1_BehaviourMembers")]
        [TestCase("", "var q = peer; IPmShape s = q; Debug.Log(s.A() + q.Sum(q));", "", "", TestName = "PlainUsed_2_2_BehaviourInterfaceVariableAndParameter")]
        [TestCase("", "var q = peer; IPmShape r = q.Self(); Debug.Log(r.A() + q.Self().A() + q.Many()[0].A()); var v = q.Self(); Debug.Log(v.A());", "", "", TestName = "PlainUsed_2_2_BehaviourInterfaceReturn")]
        [TestCase("", "var q = peer; q.F = q; q.Arr[0] = q; IPmShape f = q.F; IPmShape[] a = q.Arr; Debug.Log(f.A() + a[0].A());", "", "", TestName = "PlainUsed_2_2_BehaviourInterfaceFieldAndArray")]
        [TestCase("", "var q = peer; q.L.Add(1); q.D[\"a\"] = 1; Debug.Log(q.L.Count + q.D.Count + q.Count(q.MakeList()));", "", "", TestName = "PlainUsed_2_3_BehaviourListWithoutListVariables")]
        [TestCase("", "var q = peer; q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "PlainUsed_2_4_BehaviourDelegateFieldAndParameter")]
        [TestCase("IPmShape _s; IPmShape[] _arr = new IPmShape[1]; int Use(IPmShape x) { return x.A(); }", "_s = new PmPlain(); _arr[0] = peer; Debug.Log(Use(_s) + Use(peer) + _arr[0].A());", "", "", TestName = "PlainUsed_2_2_OwnFieldOfSharedInterface")]
        [TestCase("", "PmDel d = x => x * 2; Debug.Log(d(2));", "", "", TestName = "PlainUsed_2_4_OwnDelegateType")]
        [TestCase("", "var b = new PmBox<int>(1); var s = new PmBox<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "", "", TestName = "PlainUsed_2_6_GenericClass")]
        [TestCase("", "var v = new PmPlain() + new PmPlain(); Debug.Log(v.V);", "", "", TestName = "PlainUsed_2_7_PlainOperator")]
        [TestCase("public int A() { return 3; }", "IPmShape s = this; IPmShape[] a = new IPmShape[] { this, new PmPlain(), peer }; Debug.Log(s.A() + a[2].A());", "", "IPmShape", TestName = "PlainUsed_2_9_ImplementsSharedInterface")]
        public void InUsedPlainClass(string members, string body, string extra, string implements)
        {
            string bases = implements == "" ? "" : " : " + implements;
            AssertCompiles(Usings + extra + "\npublic class PmPlainUser" + bases + "\n{\n    public PmPeer peer;\n    " + members + "\n\n    public void Run()\n    {\n        " + body + "\n    }\n}\n\npublic class PmUser : UdonSharpBehaviour\n{\n    public PmPeer peer;\n\n    private void Start()\n    {\n        var u = new PmPlainUser();\n        u.peer = peer;\n        u.Run();\n    }\n}\n");
        }

        /// <summary>PmUser（UdonSharpBehaviour）が使う static クラス PmStaticUser の中に書く</summary>
        [TestCase("static IPmOwn Get() { return new PmOwnImpl(); }", "IPmOwn o = new PmOwnImpl(); IPmOwn r = Get(); var v = Get(); Debug.Log(o.A() + r.A() + v.A() + Get().A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", TestName = "StaticUsed_1_1_InterfaceVariableAndReturn")]
        [TestCase("", "var l = new List<int> { 1, 2 }; System.Func<int, int> f = x => x + 1; Debug.Log(l.Where(x => x > 1).Sum() + f(1));", "", TestName = "StaticUsed_1_5_LambdaAndLinq")]
        [TestCase("static (int x, int y) Get() { return (1, 2); }", "var (a, b) = Get(); Debug.Log(a + b + Get().x);", "", TestName = "StaticUsed_1_7_Tuple")]
        [TestCase("", "var q = new PmPlain(); IPmShape s = q; IPmShape r = q.Self(); q.L.Add(1); var (n, t) = q.Tup(); Debug.Log(s.A() + r.A() + q.L.Count + n + t + q.Apply(x => x) + q.Id(1));", "", TestName = "StaticUsed_2_SharedTypes")]
        public void InUsedStaticClass(string members, string body, string extra)
        {
            AssertCompiles(Usings + extra + "\npublic static class PmStaticUser\n{\n    " + members + "\n\n    public static void Run()\n    {\n        " + body + "\n    }\n}\n\npublic class PmUser : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        PmStaticUser.Run();\n    }\n}\n");
        }

        // ---- 列：U# から使わない普通のクラスの中（#264） ----

        /// <summary>どの UdonSharpBehaviour からも使わない普通のクラス PmPlainUnused の中に書く。U# では未対応の書き方も、C# として通ればよい</summary>
        [TestCase("public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this, new PmOwnImpl() }; foreach (var x in a) Debug.Log(x.A()); object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A()); if (b is IPmOwn p) Debug.Log(p.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "PlainUnused_1_1_InterfaceOwnImplementedBySelf")]
        [TestCase("public IPmOwn Get() { return new PmOwnImpl(); } public IPmOwn[] All() { return new IPmOwn[] { this }; } public int A() { return 2; }", "IPmOwn r = Get(); Debug.Log(r.A() + Get().A() + All()[0].A()); var v = Get(); Debug.Log(v.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "PlainUnused_1_1_InterfaceReturningMethod")]
        [TestCase("public IPmOwn Prop { get; set; }", "IPmOwn o = null; Debug.Log(o?.A()); Debug.Log(Prop.A()); object b = null; if (b is IPmOwn p) Debug.Log(p.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "", TestName = "PlainUnused_1_1_InterfaceNullConditionalPropertyAndPattern")]
        [TestCase("", "IPmProp g = new PmPropImpl(); Debug.Log(g.P);", "public interface IPmProp { int P { get; } }\npublic class PmPropImpl : IPmProp { public int P => 1; }\n", "", TestName = "PlainUnused_1_1_InterfaceProperty")]
        [TestCase("", "var p = new PmPc(2) { X = 3 }; p.P = 3; Debug.Log(p.Get() + p.P + PmPc.Make().X + \"\" + p);", "public class PmPc { public int X; public int P { get; set; } public PmPc(int x) { X = x; } public int Get() { return X; } public static PmPc Make() { return new PmPc(1); } public override string ToString() { return \"pc\"; } }\n", "", TestName = "PlainUnused_1_2_PlainClassInitializerAndToString")]
        [TestCase("public int P { get; set; } static int _n; static PmPlainUnused() { _n = 1; } public PmPlainUnused() { P = 1; } static int Next() { return ++_n; }", "P = 2; Debug.Log(P + Next() + this.P);", "", "", TestName = "PlainUnused_1_2_StaticFieldAndStaticConstructor")]
        [TestCase("abstract class Nb { public abstract int F(); } class Nd : Nb { public override int F() { return 1; } }", "Nb n = new Nd(); PmBase b = new PmDer(); Debug.Log(n.F() + b.V() + typeof(PmDer).Name);", "public class PmBase { public virtual int V() { return 1; } } public class PmDer : PmBase { public override int V() { return 2; } }\n", "", TestName = "PlainUnused_1_2_InheritanceAbstractNested")]
        [TestCase("int[] _a = new int[2]; public int this[int i] { get { return _a[i]; } set { _a[i] = value; } } public override bool Equals(object o) { return o is PmPlainUnused; } public override int GetHashCode() { return 1; }", "this[0] = 1; Debug.Log(this[0] + GetHashCode() + (Equals(this) ? 1 : 0));", "", "", TestName = "PlainUnused_1_2_EqualsGetHashCodeIndexer")]
        [TestCase("", "var p = new PmPt { X = 1 }; p.X++; Debug.Log(p.X);", "public struct PmPt { public int X; }\n", "", TestName = "PlainUnused_1_2_Struct")]
        [TestCase("", "var b = new PmGb<int>(1); var s = new PmGb<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "public class PmGb<T> { public T V; public PmGb(T v) { V = v; } public T Get() { return V; } }\n", "", TestName = "PlainUnused_1_3_GenericClass")]
        [TestCase("T Id<T>(T v) { return v; } static T Pick<T>(T a, T b) where T : System.IComparable<T> { return a.CompareTo(b) > 0 ? a : b; }", "Debug.Log(Id(1) + Id(\"a\") + Pick(1, 2));", "", "", TestName = "PlainUnused_1_3_GenericMethodWithConstraint")]
        [TestCase("List<int> _l = new List<int>(); Dictionary<string, int> _d = new Dictionary<string, int>(); List<int> Make() { return new List<int> { 1 }; } int Count(List<int> l) { return l.Count; }", "_l.Add(1); _d[\"a\"] = 1; foreach (var x in _l) Debug.Log(x); foreach (var kv in _d) Debug.Log(kv.Key + kv.Value); var h = new HashSet<int> { 1 }; var q = new Queue<int>(); q.Enqueue(1); Debug.Log(Count(Make()) + _l.Count + _d.Count + h.Count + q.Dequeue());", "", "", TestName = "PlainUnused_1_4_Collections")]
        [TestCase("List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0) + _l.OrderBy(x => x).First() + (from x in _l where x > 0 select x).Count());", "", "", TestName = "PlainUnused_1_5_LambdaAndLinq")]
        [TestCase("", "var a = new { X = 1, Name = \"a\" }; Debug.Log(a.X + a.Name + a);", "", "", TestName = "PlainUnused_1_6_AnonymousType")]
        [TestCase("(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "PlainUnused_1_7_Tuple")]
        [TestCase("", "(int a, int b) p = (1, 2); p.Item2 = 4; Debug.Log(p.a);", "", "", TestName = "PlainUnused_1_7_TupleItemAssignment")]
        [TestCase("", "var v = new PmOv(1) + new PmOv(2); int i = v; PmOv w = (PmOv)3; Debug.Log(i + w.X + (v == w ? 1 : 0));", "public class PmOv { public int X; public PmOv(int x) { X = x; } public static PmOv operator +(PmOv a, PmOv b) { return new PmOv(a.X + b.X); } public static bool operator ==(PmOv a, PmOv b) { return a.X == b.X; } public static bool operator !=(PmOv a, PmOv b) { return a.X != b.X; } public override bool Equals(object o) { return o is PmOv x && x.X == X; } public override int GetHashCode() { return X; } public static implicit operator int(PmOv v) { return v.X; } public static explicit operator PmOv(int x) { return new PmOv(x); } }\n", "", TestName = "PlainUnused_1_8_OperatorsWithEquality")]
        [TestCase("public IEnumerator Co() { yield return null; yield return new WaitForSeconds(1f); } IEnumerable<int> Seq() { yield return 1; yield return 2; }", "var e = Co(); e.MoveNext(); Debug.Log(Seq().Sum());", "", "", TestName = "PlainUnused_1_9_IteratorMethods")]
        [TestCase("async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; } async UniTaskVoid Go() { var x = await Add(1, 2); Debug.Log(x); System.Func<UniTask> f = async () => await UniTask.Yield(); await f(); }", "Go().Forget();", "", "", TestName = "PlainUnused_1_10_UniTask")]
        [TestCase("System.Func<int, int> _f; PmOwnDel _d; int Twice(int v) { return v * 2; }", "_f = x => x + 1; _d = Twice; System.Action a = delegate { Debug.Log(1); }; int Local(int v) => v * 3; System.Func<int, int> g = Local; Debug.Log(_f(1) + _d(2) + g(3)); a(); if (_f != null) _f(1);", "public delegate int PmOwnDel(int x);\n", "", TestName = "PlainUnused_1_11_Delegates")]
        [TestCase("System.Action _a; void M() { }", "_a += M; _a += () => { }; _a -= M; _a(); System.Action<int> p = Debug.Log; p(1);", "", "", TestName = "PlainUnused_1_11_MulticastAndMethodGroup")]
        [TestCase("public event System.Action OnX;", "OnX?.Invoke();", "", "", TestName = "PlainUnused_1_11_EventNullConditionalInvoke")]
        [TestCase("", "int k = 3; switch (k) { case > 2 and < 5: Debug.Log(k); break; case 1 or 2: break; } var s = k switch { 1 => \"a\", _ => \"b\" }; Debug.Log(s);", "", "", TestName = "PlainUnused_1_12_PatternSwitch")]
        [TestCase("", "object o = 1; switch (o) { case int i when i > 0: Debug.Log(i); break; case string t: break; } if (o is int n && n > 0) Debug.Log(n);", "", "", TestName = "PlainUnused_1_12_ObjectPatternSwitch")]
        [TestCase("void R(ref int a, out int b, params int[] c) { a++; b = c.Length; }", "int a = 1; R(ref a, out var b, 1, 2); try { throw new System.Exception(); } catch (System.Exception e) { Debug.Log(e.Message); } finally { } using (var sw = new System.IO.StringWriter()) { sw.Write(a + b); }", "", "", TestName = "PlainUnused_1_RefOutParamsTryUsing")]
        [TestCase("", "var go = new GameObject(); var t = go.GetComponent<Transform>(); Debug.Log(t.position);", "", "", TestName = "PlainUnused_1_UnityObjects")]
        [TestCase("", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "PlainUnused_2_1_PlainMembers")]
        [TestCase("", "var q = new PmPlain(); Debug.Log(q.Sum(q));", "", "", TestName = "PlainUnused_2_2_PlainInterfaceParameter")]
        [TestCase("", "var q = new PmPlain(); q.Self(); q.Many();", "", "", TestName = "PlainUnused_2_2_PlainInterfaceReturnIgnored")]
        [TestCase("", "var q = new PmPlain(); q.L.Add(1); q.D[\"a\"] = 1; List<int> l = q.L; Dictionary<string, int> d = q.D; Debug.Log(l.Count + d.Count + q.Count(q.MakeList()) + q.Count(new List<int>()));", "", "", TestName = "PlainUnused_2_3_PlainListAndDictionary")]
        [TestCase("", "var q = new PmPlain(); q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "PlainUnused_2_4_PlainDelegateFieldAndParameter")]
        [TestCase("", "var q = new PmPlain(); var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1 + q.Tup().Item2);", "", "", TestName = "PlainUnused_2_5_PlainTupleReturn")]
        [TestCase("", "var q = new PmPlain(); Debug.Log(q.Id(1) + q.Id(\"a\"));", "", "", TestName = "PlainUnused_2_6_PlainGenericMethod")]
        [TestCase("public PmPeer peer; ", "var q = peer; q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "PlainUnused_2_1_BehaviourMembers")]
        [TestCase("public PmPeer peer; ", "var q = peer; Debug.Log(q.Sum(q));", "", "", TestName = "PlainUnused_2_2_BehaviourInterfaceParameter")]
        [TestCase("public PmPeer peer; ", "var q = peer; q.Self(); q.Many();", "", "", TestName = "PlainUnused_2_2_BehaviourInterfaceReturnIgnored")]
        [TestCase("public PmPeer peer; ", "var q = peer; q.Fn = x => x + 1; q.Dl = x => x; System.Func<int, int> f = q.Fn; PmDel d = q.Dl; Debug.Log(f(1) + d(1) + q.Apply(x => x * 2));", "", "", TestName = "PlainUnused_2_4_BehaviourDelegateFieldAndParameter")]
        [TestCase("", "PmDel d = x => x * 2; Debug.Log(d(2));", "", "", TestName = "PlainUnused_2_4_OwnDelegateType")]
        [TestCase("", "var b = new PmBox<int>(1); var s = new PmBox<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "", "", TestName = "PlainUnused_2_6_GenericClass")]
        [TestCase("", "var v = new PmPlain() + new PmPlain(); Debug.Log(v.V);", "", "", TestName = "PlainUnused_2_7_PlainOperator")]
        [TestCase("public PmPeer peer; public int A() { return 3; }", "IPmShape s = this; IPmShape[] a = new IPmShape[] { this, new PmPlain(), peer }; Debug.Log(s.A() + a[2].A());", "", "IPmShape", TestName = "PlainUnused_2_9_ImplementsSharedInterface")]
        public void InUnusedPlainClass(string members, string body, string extra, string implements)
        {
            string bases = implements == "" ? "" : " : " + implements;
            AssertCompiles(Usings + extra + "\npublic class PmPlainUnused" + bases + "\n{\n    " + members + "\n\n    public void Run()\n    {\n        " + body + "\n    }\n}\n");
        }

        /// <summary>どの UdonSharpBehaviour からも使わない static クラス PmStaticUnused の中に書く</summary>
        [TestCase("static List<int> _l = new List<int>(); static Dictionary<string, int> _d = new Dictionary<string, int>();", "_l.Add(1); _d[\"a\"] = 1; Debug.Log(_l.Count + _d.Count);", "", TestName = "StaticUnused_1_4_StaticCollectionFields")]
        [TestCase("", "var l = new List<int> { 1, 2 }; System.Func<int, int> f = x => x + 1; Debug.Log(l.Where(x => x > 1).Sum() + f(1));", "", TestName = "StaticUnused_1_5_LambdaAndLinq")]
        [TestCase("static (int x, int y) Get() { return (1, 2); }", "var (a, b) = Get(); Debug.Log(a + b + Get().x);", "", TestName = "StaticUnused_1_7_Tuple")]
        [TestCase("public static int Twice(this int v) { return v * 2; }", "Debug.Log(3.Twice());", "", TestName = "StaticUnused_1_ExtensionMethod")]
        [TestCase("", "var q = new PmPlain(); IPmShape s = q; IPmShape r = q.Self(); q.L.Add(1); var (n, t) = q.Tup(); Debug.Log(s.A() + r.A() + q.L.Count + n + t + q.Apply(x => x) + q.Id(1));", "", TestName = "StaticUnused_2_SharedTypes")]
        public void InUnusedStaticClass(string members, string body, string extra)
        {
            AssertCompiles(Usings + extra + "\npublic static class PmStaticUnused\n{\n    " + members + "\n\n    public static void Run()\n    {\n        " + body + "\n    }\n}\n");
        }

        // ---- 列：MonoBehaviour・ScriptableObject・エディタ用クラスの中（#265） ----

        /// <summary>
        /// UdonSharpBehaviour でも普通のクラスでもないクラス PmOther の中に書く。Plus はこのクラスに手を入れないので、C# として通ればよい。
        /// エディタ用クラス（UnityEditor.Editor）は Assembly-CSharp に置いた形として #if UNITY_EDITOR で囲む（U# のコンパイルは UNITY_EDITOR を定義するので、中身も入る）
        /// </summary>
        [TestCase("MonoBehaviour", "public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this }; object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A()); if (b is IPmOwn p) Debug.Log(p.A()); Debug.Log(a[0].A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "MonoBehaviour_1_1_InterfaceImplementedBySelf")]
        [TestCase("MonoBehaviour", "", "IPmMono o = gameObject.AddComponent<PmMonoImpl>(); Debug.Log(o.A());", "public interface IPmMono { int A(); }\npublic class PmMonoImpl : MonoBehaviour, IPmMono { public int A() { return 1; } }\n", "", TestName = "MonoBehaviour_1_1_InterfaceImplementedByMonoBehaviour")]
        [TestCase("MonoBehaviour", "public IPmOwn Get() { return this; } public int A() { return 2; }", "IPmOwn r = Get(); var v = Get(); Debug.Log(r.A() + v.A() + Get().A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "MonoBehaviour_1_1_InterfaceReturningMethod")]
        [TestCase("MonoBehaviour", "public IPmOwn Prop { get; set; }", "IPmOwn o = null; Debug.Log(o?.A()); Debug.Log(Prop.A()); object b = null; if (b is IPmOwn p) Debug.Log(p.A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "", TestName = "MonoBehaviour_1_1_InterfaceNullConditionalPropertyAndPattern")]
        [TestCase("MonoBehaviour", "", "IPmProp g = new PmPropImpl(); Debug.Log(g.P);", "public interface IPmProp { int P { get; } }\npublic class PmPropImpl : IPmProp { public int P => 1; }\n", "", TestName = "MonoBehaviour_1_1_InterfaceProperty")]
        [TestCase("MonoBehaviour", "", "var p = new PmPc(2) { X = 3 }; p.P = 3; Debug.Log(p.Get() + p.P + PmPc.Make().X + \"\" + p);", "public class PmPc { public int X; public int P { get; set; } public PmPc(int x) { X = x; } public int Get() { return X; } public static PmPc Make() { return new PmPc(1); } public override string ToString() { return \"pc\"; } }\n", "", TestName = "MonoBehaviour_1_2_PlainClassInitializerAndToString")]
        [TestCase("MonoBehaviour", "public int P { get; set; } static int _n; static PmOther() { _n = 1; } static int Next() { return ++_n; }", "P = 2; Debug.Log(P + Next() + this.P);", "", "", TestName = "MonoBehaviour_1_2_StaticFieldAndStaticConstructor")]
        [TestCase("MonoBehaviour", "abstract class Nb { public abstract int F(); } class Nd : Nb { public override int F() { return 1; } }", "Nb n = new Nd(); PmBase b = new PmDer(); Debug.Log(n.F() + b.V() + typeof(PmDer).Name);", "public class PmBase { public virtual int V() { return 1; } } public class PmDer : PmBase { public override int V() { return 2; } }\n", "", TestName = "MonoBehaviour_1_2_InheritanceAbstractNested")]
        [TestCase("MonoBehaviour", "int[] _a = new int[2]; public int this[int i] { get { return _a[i]; } set { _a[i] = value; } } public override bool Equals(object o) { return o is PmOther; } public override int GetHashCode() { return 1; }", "this[0] = 1; Debug.Log(this[0] + GetHashCode() + (Equals(this) ? 1 : 0));", "", "", TestName = "MonoBehaviour_1_2_EqualsGetHashCodeIndexer")]
        [TestCase("MonoBehaviour", "", "var p = new PmPt { X = 1 }; p.X++; Debug.Log(p.X);", "public struct PmPt { public int X; }\n", "", TestName = "MonoBehaviour_1_2_Struct")]
        [TestCase("MonoBehaviour", "", "var b = new PmGb<int>(1); var s = new PmGb<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "public class PmGb<T> { public T V; public PmGb(T v) { V = v; } public T Get() { return V; } }\n", "", TestName = "MonoBehaviour_1_3_GenericClass")]
        [TestCase("MonoBehaviour", "T Id<T>(T v) { return v; } static T Pick<T>(T a, T b) where T : System.IComparable<T> { return a.CompareTo(b) > 0 ? a : b; }", "Debug.Log(Id(1) + Id(\"a\") + Pick(1, 2));", "", "", TestName = "MonoBehaviour_1_3_GenericMethodWithConstraint")]
        [TestCase("MonoBehaviour", "List<int> _l = new List<int>(); Dictionary<string, int> _d = new Dictionary<string, int>(); List<int> Make() { return new List<int> { 1 }; } int Count(List<int> l) { return l.Count; }", "_l.Add(1); _d[\"a\"] = 1; foreach (var x in _l) Debug.Log(x); foreach (var kv in _d) Debug.Log(kv.Key + kv.Value); var h = new HashSet<int> { 1 }; var q = new Queue<int>(); q.Enqueue(1); Debug.Log(Count(Make()) + _l.Count + _d.Count + h.Count + q.Dequeue());", "", "", TestName = "MonoBehaviour_1_4_Collections")]
        [TestCase("MonoBehaviour", "List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); _l.ForEach(x => Debug.Log(x)); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0) + _l.OrderBy(x => x).First() + (from x in _l where x > 0 select x).Count());", "", "", TestName = "MonoBehaviour_1_5_LambdaAndLinq")]
        [TestCase("MonoBehaviour", "", "var a = new { X = 1, Name = \"a\" }; Debug.Log(a.X + a.Name + a);", "", "", TestName = "MonoBehaviour_1_6_AnonymousType")]
        [TestCase("MonoBehaviour", "(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "MonoBehaviour_1_7_Tuple")]
        [TestCase("MonoBehaviour", "", "var v = new PmOv(1) + new PmOv(2); int i = v; PmOv w = (PmOv)3; Debug.Log(i + w.X + (v == w ? 1 : 0));", "public class PmOv { public int X; public PmOv(int x) { X = x; } public static PmOv operator +(PmOv a, PmOv b) { return new PmOv(a.X + b.X); } public static bool operator ==(PmOv a, PmOv b) { return a.X == b.X; } public static bool operator !=(PmOv a, PmOv b) { return a.X != b.X; } public override bool Equals(object o) { return o is PmOv x && x.X == X; } public override int GetHashCode() { return X; } public static implicit operator int(PmOv v) { return v.X; } public static explicit operator PmOv(int x) { return new PmOv(x); } }\n", "", TestName = "MonoBehaviour_1_8_OperatorsWithEquality")]
        [TestCase("MonoBehaviour", "public IEnumerator Co() { yield return null; yield return new WaitForSeconds(1f); } IEnumerable<int> Seq() { yield return 1; yield return 2; }", "var e = Co(); e.MoveNext(); Debug.Log(Seq().Sum());", "", "", TestName = "MonoBehaviour_1_9_IteratorMethods")]
        [TestCase("MonoBehaviour", "async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; } async UniTaskVoid Go() { var x = await Add(1, 2); Debug.Log(x); }", "Go().Forget();", "", "", TestName = "MonoBehaviour_1_10_UniTaskMethods")]
        [TestCase("MonoBehaviour", "System.Func<int, int> _f; System.Action _a;", "if (_f != null) Debug.Log(_f(1)); if (_a != null) _a();", "", "", TestName = "MonoBehaviour_1_11_DelegateFieldInvoke")]
        [TestCase("MonoBehaviour", "public UnityEngine.Events.UnityEvent ev = new UnityEngine.Events.UnityEvent();", "ev.Invoke();", "", "", TestName = "MonoBehaviour_1_11_UnityEvent")]
        [TestCase("MonoBehaviour", "", "int k = 3; switch (k) { case > 2 and < 5: Debug.Log(k); break; case 1 or 2: break; } var s = k switch { 1 => \"a\", _ => \"b\" }; Debug.Log(s);", "", "", TestName = "MonoBehaviour_1_12_PatternSwitch")]
        [TestCase("MonoBehaviour", "", "object o = 1; switch (o) { case int i when i > 0: Debug.Log(i); break; case string t: break; } if (o is int n && n > 0) Debug.Log(n);", "", "", TestName = "MonoBehaviour_1_12_ObjectPatternSwitch")]
        [TestCase("MonoBehaviour", "void R(ref int a, out int b, params int[] c) { a++; b = c.Length; }", "int a = 1; R(ref a, out var b, 1, 2); try { throw new System.Exception(); } catch (System.Exception e) { Debug.Log(e.Message); } finally { } using (var sw = new System.IO.StringWriter()) { sw.Write(a + b); }", "", "", TestName = "MonoBehaviour_1_RefOutParamsTryUsing")]
        [TestCase("MonoBehaviour", "", "var go = new GameObject(); var t = go.GetComponent<Transform>(); Debug.Log(t.position);", "", "", TestName = "MonoBehaviour_1_UnityObjects")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "MonoBehaviour_2_1_PlainMembers")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); Debug.Log(q.Sum(q));", "", "", TestName = "MonoBehaviour_2_2_PlainInterfaceParameter")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); q.Self(); q.Many();", "", "", TestName = "MonoBehaviour_2_2_PlainInterfaceReturnIgnored")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); q.L.Add(1); q.D[\"a\"] = 1; List<int> l = q.L; Dictionary<string, int> d = q.D; Debug.Log(l.Count + d.Count + q.Count(q.MakeList()) + q.Count(new List<int>()));", "", "", TestName = "MonoBehaviour_2_3_PlainListAndDictionary")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); System.Func<int, int> f = q.Fn; PmDel d = q.Dl; if (f != null) Debug.Log(f(1)); if (d != null) Debug.Log(d(1));", "", "", TestName = "MonoBehaviour_2_4_PlainDelegateFieldRead")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1 + q.Tup().Item2);", "", "", TestName = "MonoBehaviour_2_5_PlainTupleReturn")]
        [TestCase("MonoBehaviour", "", "var q = new PmPlain(); Debug.Log(q.Id(1) + q.Id(\"a\"));", "", "", TestName = "MonoBehaviour_2_6_PlainGenericMethod")]
        [TestCase("MonoBehaviour", "public PmPeer peer; ", "var q = peer; q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "MonoBehaviour_2_1_BehaviourMembers")]
        [TestCase("MonoBehaviour", "public PmPeer peer; ", "var q = peer; Debug.Log(q.Sum(q));", "", "", TestName = "MonoBehaviour_2_2_BehaviourInterfaceParameter")]
        [TestCase("MonoBehaviour", "public PmPeer peer; ", "var q = peer; q.Self(); q.Many();", "", "", TestName = "MonoBehaviour_2_2_BehaviourInterfaceReturnIgnored")]
        [TestCase("MonoBehaviour", "", "var b = new PmBox<int>(1); var s = new PmBox<string>(\"a\"); Debug.Log(b.Get() + s.Get());", "", "", TestName = "MonoBehaviour_2_6_GenericClass")]
        [TestCase("MonoBehaviour", "", "var v = new PmPlain() + new PmPlain(); Debug.Log(v.V);", "", "", TestName = "MonoBehaviour_2_7_PlainOperator")]
        [TestCase("MonoBehaviour", "public int A() { return 3; }", "IPmShape s = this; IPmShape[] a = new IPmShape[] { this }; Debug.Log(s.A() + a[0].A());", "", "IPmShape", TestName = "MonoBehaviour_2_9_ImplementsSharedInterface")]
        [TestCase("ScriptableObject", "public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this }; object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A()); if (b is IPmOwn p) Debug.Log(p.A()); Debug.Log(a[0].A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "ScriptableObject_1_1_InterfaceImplementedBySelf")]
        [TestCase("ScriptableObject", "abstract class Nb { public abstract int F(); } class Nd : Nb { public override int F() { return 1; } }", "Nb n = new Nd(); PmBase b = new PmDer(); Debug.Log(n.F() + b.V() + typeof(PmDer).Name);", "public class PmBase { public virtual int V() { return 1; } } public class PmDer : PmBase { public override int V() { return 2; } }\n", "", TestName = "ScriptableObject_1_2_InheritanceAbstractNested")]
        [TestCase("ScriptableObject", "List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); _l.ForEach(x => Debug.Log(x)); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0) + _l.OrderBy(x => x).First() + (from x in _l where x > 0 select x).Count());", "", "", TestName = "ScriptableObject_1_5_LambdaAndLinq")]
        [TestCase("ScriptableObject", "(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "ScriptableObject_1_7_Tuple")]
        [TestCase("ScriptableObject", "System.Func<int, int> _f; System.Action _a;", "if (_f != null) Debug.Log(_f(1)); if (_a != null) _a();", "", "", TestName = "ScriptableObject_1_11_DelegateFieldInvoke")]
        [TestCase("ScriptableObject", "", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "ScriptableObject_2_1_PlainMembers")]
        [TestCase("ScriptableObject", "", "var q = new PmPlain(); Debug.Log(q.Sum(q));", "", "", TestName = "ScriptableObject_2_2_PlainInterfaceParameter")]
        [TestCase("ScriptableObject", "public int A() { return 3; }", "IPmShape s = this; IPmShape[] a = new IPmShape[] { this }; Debug.Log(s.A() + a[0].A());", "", "IPmShape", TestName = "ScriptableObject_2_9_ImplementsSharedInterface")]
        [TestCase("UnityEditor.Editor", "public int A() { return 2; }", "IPmOwn o = this; IPmOwn[] a = new IPmOwn[] { this }; object b = o; if (b is IPmOwn) Debug.Log(((IPmOwn)b).A()); Debug.Log((b as IPmOwn).A()); if (b is IPmOwn p) Debug.Log(p.A()); Debug.Log(a[0].A());", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "IPmOwn", TestName = "EditorClass_1_1_InterfaceImplementedBySelf")]
        [TestCase("UnityEditor.Editor", "abstract class Nb { public abstract int F(); } class Nd : Nb { public override int F() { return 1; } }", "Nb n = new Nd(); PmBase b = new PmDer(); Debug.Log(n.F() + b.V() + typeof(PmDer).Name);", "public class PmBase { public virtual int V() { return 1; } } public class PmDer : PmBase { public override int V() { return 2; } }\n", "", TestName = "EditorClass_1_2_InheritanceAbstractNested")]
        [TestCase("UnityEditor.Editor", "List<int> _l = new List<int> { 1, 2, 3 };", "_l.RemoveAll(x => x > 2); _l.Sort((a, b) => b - a); _l.ForEach(x => Debug.Log(x)); Debug.Log(_l.Where(x => x > 1).Select(x => x * 2).Sum() + _l.Count(x => x > 0) + _l.OrderBy(x => x).First() + (from x in _l where x > 0 select x).Count());", "", "", TestName = "EditorClass_1_5_LambdaAndLinq")]
        [TestCase("UnityEditor.Editor", "(int x, int y) Get() { return (1, 2); }", "var t = (1, \"a\"); var (n, s) = (2, \"b\"); (int a, int b) p = (1, 2); int i = 1, j = 2; (i, j) = (j, i); var r = Get(); Debug.Log(n + s + t.Item1 + (t == (1, \"a\")) + p.a + p.b + i + r.x + Get().y);", "", "", TestName = "EditorClass_1_7_Tuple")]
        [TestCase("UnityEditor.Editor", "System.Func<int, int> _f; System.Action _a;", "if (_f != null) Debug.Log(_f(1)); if (_a != null) _a();", "", "", TestName = "EditorClass_1_11_DelegateFieldInvoke")]
        [TestCase("UnityEditor.Editor", "", "var q = new PmPlain(); q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "EditorClass_2_1_PlainMembers")]
        [TestCase("UnityEditor.Editor", "", "var q = new PmPlain(); Debug.Log(q.Sum(q));", "", "", TestName = "EditorClass_2_2_PlainInterfaceParameter")]
        [TestCase("UnityEditor.Editor", "public int A() { return 3; }", "IPmShape s = this; IPmShape[] a = new IPmShape[] { this }; Debug.Log(s.A() + a[0].A());", "", "IPmShape", TestName = "EditorClass_2_9_ImplementsSharedInterface")]
        public void InOtherClass(string baseType, string members, string body, string extra, string implements)
        {
            bool editor = baseType.StartsWith("UnityEditor.");
            string bases = baseType + (implements == "" ? "" : ", " + implements);
            AssertCompiles(Usings + extra + (editor ? "\n#if UNITY_EDITOR" : "") + "\npublic class PmOther : " + bases + "\n{\n    " + members + "\n\n    public void Run()\n    {\n        " + body + "\n    }\n}\n" + (editor ? "#endif\n" : ""));
        }

        // ---- 列：struct の中（#266） ----

        /// <summary>U# と関係のない struct PmStruct の中に書く（UdonSharpBehaviour から struct を使うのはエラー。StructErrors）。C# として通ればよい</summary>
        [TestCase("int Use(IPmOwn x) { return 0; }", "IPmOwn o = null; Debug.Log(Use(o));", "public interface IPmOwn { int A(); }\npublic class PmOwnImpl : IPmOwn { public int A() { return 1; } }\n", "", TestName = "Struct_1_1_InterfaceDeclarationAndParameterWithoutCall")]
        [TestCase("public int P { get; set; } static int _n; static PmStruct() { _n = 1; } public PmStruct(int p) { P = p; } static int Next() { return ++_n; }", "P = 2; Debug.Log(P + Next() + this.P);", "", "", TestName = "Struct_1_2_ConstructorPropertyStaticField")]
        [TestCase("int[] _a; public int this[int i] { get { return _a[i]; } set { _a[i] = value; } } public override bool Equals(object o) { return o is PmStruct; } public override int GetHashCode() { return 1; }", "_a = new int[2]; this[0] = 1; Debug.Log(this[0] + GetHashCode() + (Equals(this) ? 1 : 0));", "", "", TestName = "Struct_1_2_EqualsGetHashCodeIndexer")]
        [TestCase("", "var p = new PmPt { X = 1 }; p.X++; Debug.Log(p.X);", "public struct PmPt { public int X; }\n", "", TestName = "Struct_1_2_OtherStruct")]
        [TestCase("T Id<T>(T v) { return v; } static T Pick<T>(T a, T b) where T : System.IComparable<T> { return a.CompareTo(b) > 0 ? a : b; }", "Debug.Log(Id(1) + Id(\"a\") + Pick(1, 2));", "", "", TestName = "Struct_1_3_GenericMethodWithConstraint")]
        [TestCase("List<int> _l; Dictionary<string, int> _d;", "_l = new List<int>(); _d = new Dictionary<string, int>(); _l.Add(1); _d[\"a\"] = 1; foreach (var x in _l) Debug.Log(x); var h = new HashSet<int> { 1 }; Debug.Log(_l.Count + _d.Count + h.Count);", "", "", TestName = "Struct_1_4_Collections")]
        [TestCase("", "var l = new List<int> { 1, 2, 3 }; l.RemoveAll(x => x > 2); l.Sort((a, b) => b - a); Debug.Log(l.Where(x => x > 1).Sum());", "", "", TestName = "Struct_1_5_LambdaAndLinq")]
        [TestCase("public IEnumerator Co() { yield return null; yield return new WaitForSeconds(1f); } IEnumerable<int> Seq() { yield return 1; yield return 2; }", "var e = Co(); e.MoveNext(); Debug.Log(Seq().Sum());", "", "", TestName = "Struct_1_9_IteratorMethods")]
        [TestCase("async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; }", "Add(1, 2).Forget();", "", "", TestName = "Struct_1_10_UniTaskMethods")]
        [TestCase("", "int k = 3; switch (k) { case > 2 and < 5: Debug.Log(k); break; case 1 or 2: break; } var s = k switch { 1 => \"a\", _ => \"b\" }; Debug.Log(s);", "", "", TestName = "Struct_1_12_PatternSwitch")]
        [TestCase("", "object o = 1; switch (o) { case int i when i > 0: Debug.Log(i); break; case string t: break; } if (o is int n && n > 0) Debug.Log(n);", "", "", TestName = "Struct_1_12_ObjectPatternSwitch")]
        [TestCase("void R(ref int a, out int b, params int[] c) { a++; b = c.Length; }", "int a = 1; R(ref a, out var b, 1, 2); try { throw new System.Exception(); } catch (System.Exception e) { Debug.Log(e.Message); } finally { } using (var sw = new System.IO.StringWriter()) { sw.Write(a + b); }", "", "", TestName = "Struct_1_RefOutParamsTryUsing")]
        [TestCase("", "var go = new GameObject(); var t = go.GetComponent<Transform>(); Debug.Log(t.position);", "", "", TestName = "Struct_1_UnityObjects")]
        [TestCase("public PmPeer peer; ", "var q = peer; q.V = 2; Debug.Log(q.A() + q.V);", "", "", TestName = "Struct_2_1_BehaviourMembers")]
        [TestCase("public PmPeer peer; ", "var q = peer; Debug.Log(q.Sum(q));", "", "", TestName = "Struct_2_2_BehaviourInterfaceParameter")]
        [TestCase("public PmPeer peer; ", "var q = peer; q.Self(); q.Many();", "", "", TestName = "Struct_2_2_BehaviourInterfaceReturnIgnored")]
        [TestCase("public PmPeer peer; ", "var q = peer; var (n, s) = q.Tup(); (int, string) t = q.Tup(); Debug.Log(n + s + t.Item1 + q.Tup().Item2);", "", "", TestName = "Struct_2_5_BehaviourTupleReturn")]
        public void InUnrelatedStruct(string members, string body, string extra, string implements)
        {
            string bases = implements == "" ? "" : " : " + implements;
            AssertCompiles(Usings + extra + "\npublic struct PmStruct" + bases + "\n{\n    " + members + "\n\n    public void Run()\n    {\n        " + body + "\n    }\n}\n");
        }
    }
}
