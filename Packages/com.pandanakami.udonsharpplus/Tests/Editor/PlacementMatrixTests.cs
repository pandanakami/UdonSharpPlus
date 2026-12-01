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
    }
}
