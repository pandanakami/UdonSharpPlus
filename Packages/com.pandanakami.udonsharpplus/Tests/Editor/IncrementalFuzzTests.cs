using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 変更分だけの書き換え（#204）の自動の比べ（#248）。ほかのファイルに左右されるもの（型番号・補助メソッド・普通のクラスの写し・
    /// ジェネリックの写し・生成したクラスの置き場所と中身 など）を狙って入れた小さな材料に、ランダムな編集を重ね、
    /// 毎回、変更分だけの結果が全部のときと 1 文字も違わないことを確かめる。
    ///
    /// 見つかった形は材料・編集に足す。そのとき、同じ仕組みで起きうるほかの形がないかも考えて、それも足す。
    /// FeatureTests を材料にした自動の比べ（FeatureTestsFuzzTests。Explicit）は、push の前の最終確認で、Editor/ の下を変えたときだけ流す（#254）
    ///
    /// 自動の比べ（RandomEditsMatchTheFullLowering）は長い（3 個で約 6 分）ので、カテゴリー RandomEdits を付け、CI（.github/workflows/test.yml）では -testCategory で外す（#260）。
    /// 手元の全部のテスト・都度の確かめ・push の前の最終確認では流す（運用は Wiki の「テストの運用」）
    /// </summary>
    public class IncrementalFuzzTests
    {
        private const string Head = "using System.Collections;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\n";

        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine("Temp", "UdonSharpPlusTests", "IncFuzz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            IncrementalLowering.CachePathOverride = Path.Combine(_root, "cache.json");
            IncrementalLowering.EnabledOverride = true;
            IncrementalLowering.LaunchDoneOverride = false;
        }

        [TearDown]
        public void TearDown()
        {
            IncrementalLowering.CachePathOverride = null;
            IncrementalLowering.EnabledOverride = null;
            IncrementalLowering.LaunchDoneOverride = null;
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        // ---- 材料 ----------------------------------------------------------------------------------

        private static string Behaviour(string name, string features, string extra = "") =>
            Head + $"public class {name} : UdonSharpBehaviour\n{{\n    public int count = 3;\n    /*MEMBERS*/\n    private void Start() {{ Run(); }}\n" +
            $"    public void Run()\n    {{\n        int v = count;\n{features}        /*EDIT*/\n        Debug.Log(v);\n    }}\n{extra}}}\n";

        /// <summary>
        /// 材料のファイル。並びは U# に渡す順（生成したクラスは、使うファイルのうち最初のものに置く）。
        /// FzB0 は、生成したクラスを多く使う「置き場所」になる（1 つのファイルに複数の生成したクラスが並ぶ形。#241 の印の件）
        /// </summary>
        internal static List<(string File, string Text)> Corpus() => CorpusFiles()
            // ほかとつながらないビヘイビア。実際のプロジェクトにも多く、関係するファイルの割合（4 割を超えると全部にする）を実際に近くし、比べる段を増やす
            .Concat(Enumerable.Range(0, 13).Select(i => ($"FzPad{i}.cs", Behaviour($"FzPad{i}", $"        v += {i};\n"))))
            .ToList();

        private static List<(string File, string Text)> CorpusFiles() => new List<(string, string)>
        {
            ("FzB0.cs", Behaviour("FzB0",
                "        var p = new { A = v, B = \"b\" }; v += p.A;\n" +
                "        var t = (v, 1.5f); v += (int)t.Item2;\n" +
                "        System.Func<int, int> f = x => x + 1; v = f(v);\n" +
                "        System.Func<string, int> g = s => s.Length; v += g(\"ab\");\n" +
                "        var l = new System.Collections.Generic.List<int> { v, 2 }; v += System.Linq.Enumerable.Count(l, x => x > 1);\n")),
            ("FzIfaces.cs", "public interface IFzShape { int Area(); }\npublic interface IFzHit { int Power(); }\npublic interface IFzHit2 { int Power(); }\n"),
            ("FzCounter.cs", "public class FzCounter\n{\n    public int Value = 1;\n    public int Double => Value * 2;\n    public void Add(int n) { Value += n; }\n    /*COUNTER*/\n}\n"),
            ("FzWrap.cs", "public class FzWrap\n{\n    private FzCounter _c = new FzCounter();\n    public int Bump(int n) { _c.Add(n); return _c.Value; }\n}\n"),
            ("FzShapes.cs", "public class FzSquare : IFzShape { public int S = 2; public int Area() { return S * S; } }\n" +
                "public class FzCircle : IFzShape { public int R = 3; public int Area() { return R * R * 3; } }\n" +
                "public class FzBox<T> : IFzShape\n{\n    private T _v; private int _n;\n    public FzBox(T v, int n) { _v = v; _n = n; }\n    public T Get() { return _v; }\n    public int Area() { return _n; }\n}\n" +
                // どこでも使っていないジェネリックのクラス（インタフェースのあるもの・ないもの）。編集で、初めて使う・最後の使いをやめるが起きる（#252）
                "public class FzRing<T> : IFzShape { private T _v; public FzRing(T v) { _v = v; } public int Area() { return 7; } }\n" +
                "public class FzPlain<T> { private T _v; public FzPlain(T v) { _v = v; } public T Get() { return _v; } }\n"),
            ("FzHits.cs", "public class FzHitA : IFzHit { public int Power() { return 1; } }\npublic class FzHitB : IFzHit2 { public int Power() { return 2; } }\n" +
                "public class FzHitBox<T> : IFzHit { private T _v; public FzHitBox(T v) { _v = v; } public T Get() { return _v; } public int Power() { return 3; } }\n"),
            // ジェネリックメソッドの写しは、宣言したこのファイルに置く。拡張メソッド（v.Same()）は、呼ぶ側にクラスの名前が出ない
            ("FzUtil.cs", "public static class FzUtil\n{\n    public static T Pick<T>(T a, T b, bool first) { return first ? a : b; }\n    public static T Same<T>(this T v) { return v; }\n" +
                "    public static int Twice(int x) { return x * 2; }\n    /*UTIL*/\n}\n"),
            ("FzCalc.cs", "public class FzCalc\n{\n    public int Apply(int v)\n    {\n        System.Func<int, int> f = x => x + 1;\n        /*CALC*/\n        return f(v);\n    }\n}\n"),
            ("FzBaseB.cs", Head + "public abstract class FzBaseB : UdonSharpBehaviour\n{\n    public int baseCount = 4;\n    public virtual int V() { return baseCount; }\n}\n"),
            ("FzB1.cs", Behaviour("FzB1", "        var c = new FzCounter(); c.Add(v); v = c.Value;\n        IFzShape s = new FzSquare(); v += s.Area();\n        /*EDITG*/\n")),
            // インタフェースのメソッドをもう呼んでいるビヘイビア。ジェネリックのクラスの新しい型引数を足しても、補助メソッドは増えない（#243 の型番号の枠の処理に届く。#252）
            ("FzB15.cs", Behaviour("FzB15", "        IFzShape s = new FzCircle(); v += s.Area();\n        /*EDITG*/\n")),
            ("FzB2.cs", Behaviour("FzB2", "        var w = new FzWrap(); v = w.Bump(v);\n        IFzShape b = new FzBox<int>(1, 2); v += b.Area();\n")),
            ("FzB3.cs", Behaviour("FzB3", "        var p = new { A = v, B = \"b\" }; v += p.Equals(new { A = 1, B = \"b\" }) ? 1 : 0;\n        v += new FzCalc().Apply(v);\n")),
            ("FzB4.cs", Behaviour("FzB4", "        var t = (v, 1.5f); v += t == (1, 1.5f) ? 1 : 0;\n        IFzHit h = new FzHitA(); v += h.Power();\n")),
            ("FzB5.cs", Behaviour("FzB5", "        IFzHit2 h = new FzHitB(); v += h.Power();\n        IFzHit g = new FzHitBox<int>(v); v += g.Power();\n")),
            ("FzB6.cs", Behaviour("FzB6", "        StartCoroutine(Co());\n",
                "    private IEnumerator Co() { yield return null; Debug.Log(count); yield return new WaitForSeconds(0.5f); }\n")),
            ("FzB7.cs", Behaviour("FzB7", "        Later().Forget();\n",
                "    private async UniTaskVoid Later() { await UniTask.Yield(); Debug.Log(count); await UniTask.DelayFrame(2); }\n")),
            ("FzB8.cs", Behaviour("FzB8", "        v += V();\n        v += FzUtil.Pick<int>(v, 1, true);\n        v += v.Same();\n", "    public override int V() { return base.V() + 1; }\n").Replace(": UdonSharpBehaviour", ": FzBaseB")),
            ("FzB9a.cs", Head + "public partial class FzB9 : UdonSharpBehaviour\n{\n    public int count = 9;\n    /*MEMBERS*/\n    private void Start() { Run(); }\n}\n"),
            ("FzB9b.cs", Head + "public partial class FzB9\n{\n    public void Run()\n    {\n        int v = count;\n        var c = new FzCounter(); c.Add(v);\n        /*EDIT*/\n        Debug.Log(v + c.Value);\n    }\n}\n"),
            ("FzB10.cs", Behaviour("FzB10", "        System.Func<int, int> h = x => x + v; h += x => x * 2; v = h(1);\n        if (other != null) { other.fn = x => x + 3; v += other.fn(v); }\n", "    public FzB11 other;\n")),
            ("FzB11.cs", Behaviour("FzB11", "        if (peer != null) peer.Run();\n        v += FzUtil.Twice(v);\n        if (fn != null) v = fn(v);\n", "    public FzB1 peer;\n    public System.Func<int, int> fn;\n")),
            // 生成したメンバー（写し・インタフェースの補助メソッド・中継メソッド・コルーチン）が、1 つのビヘイビアの閉じ括弧の行に並ぶ形
            ("FzB12.cs", Behaviour("FzB12",
                "        var c = new FzCounter(); c.Add(v);\n        IFzShape s = new FzCircle(); v += s.Area();\n        System.Func<int, int> f = x => x + c.Value; v = f(v);\n" +
                "        System.Func<int, int> m = Twice; v = m(v);\n        var t = (v, \"t\"); v += t.Item1;\n        StartCoroutine(Co());\n" +
                "        var l = new System.Collections.Generic.List<int> { v, 1 }; var q = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(l, x => x * 2)); v += q.Count;\n" +
                "        var p = new { A = v, B = \"b\" }; Debug.Log($\"{p}\");\n",
                "    private int Twice(int x) { return x * 2; }\n    private IEnumerator Co() { yield return null; Debug.Log(count); }\n")),
            // 呼ぶ側に、宣言したクラスの名前が出ない形（using static・using の別名）
            ("FzB13.cs", "using static FzUtil;\nusing Sq = FzSquare;\n" + Behaviour("FzB13", "        v += Twice(v);\n        var sq = new Sq(); v += sq.Area();\n        /*EDITX*/\n")),
            // 拡張メソッドだけのクラス。編集で宣言と呼ぶ側を一緒に足す（呼ぶ側にクラスの名前が出ない）
            ("FzExt.cs", "public static class FzExt\n{\n    public static int Inc(this int q) { return q + 1; }\n    /*EXT*/\n}\n"),
            // 戻り値の型だけで使うクラス（呼ぶ側に FzCounter・FzBox の名前が出ない）
            // インタフェースを実装したビヘイビアと、それをほかのビヘイビアから使う形（is・as、メソッドをデリゲートに、演算子、ネットワークのイベント）
            ("FzIDamage.cs", "public interface IFzDamage { int Damage(int n); }\n"),
            ("FzEnemy.cs", Behaviour("FzEnemy", "        v += Echo<int>(v);\n",
                "    public int hp = 5;\n    public int Damage(int n) { hp -= n; return hp; }\n    public void Ping() { count++; }\n" +
                "    public int Pub(int x) { return count + x; }\n    private int Priv(int x) { return count * x; }\n    public System.Func<int, int> MakePriv() { return Priv; }\n" +
                "    public T Echo<T>(T x) { return x; }\n    public static int operator +(FzEnemy e, int n) { return e.count * 10 + n; }\n")
                .Replace(": UdonSharpBehaviour", ": UdonSharpBehaviour, IFzDamage")),
            ("FzAttack.cs", Behaviour("FzAttack",
                "        if (any is IFzDamage) { IFzDamage d = (IFzDamage)any; v += d.Damage(1); }\n" +
                "        if (enemy != null)\n        {\n            System.Func<int, int> p = enemy.Pub; v = p(v);\n            v = enemy.MakePriv()(v);\n            v = enemy + v;\n" +
                "            enemy.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.All, nameof(FzEnemy.Ping));\n        }\n        /*EDITY*/\n",
                "    public FzEnemy enemy;\n    public UdonSharpBehaviour any;\n")),
            // 基底と派生にまたがるクロージャ・ローカル関数・プロパティ
            ("FzBaseC.cs", Head + "public abstract class FzBaseC : UdonSharpBehaviour\n{\n    public int hp = 3;\n    public virtual int V(int x) { return x + hp; }\n" +
                "    public System.Func<int, int> D() { System.Func<int, int> f = x => x * hp; return f; }\n    public int Hp2 => hp * 2;\n}\n"),
            ("FzB14.cs", Behaviour("FzB14", "        int Sq(int x) => x * x;\n        v += Sq(v);\n        v = D()(v);\n        v = D7()(v);\n        v += Hp2;\n",
                "    public override int V(int x) { return x * 100 + hp; }\n    public System.Func<int, int> D7() { int k = 9; return x => V(x) + k; }\n")
                .Replace(": UdonSharpBehaviour", ": FzBaseC")),
            // #290 の待ち（#301）。組の基底に置くもの（完了のイベント・受け取り券・トークンの表など）は組全体の使い方で決まるので、
            // 派生クラス・partial のほかの部分で待ちを足す・消すと、基底のファイルの書き換えも変わる
            ("FzWBase.cs", WaitHead + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic abstract class FzWBase : UdonSharpBehaviour\n{\n" + WaitFields +
                "    public async UniTask BaseRun()\n    {\n        await UniTask.Yield();\n        /*EDITW*/\n    }\n}\n"),
            ("FzW1.cs", WaitHead + "public class FzW1 : FzWBase\n{\n    /*MEMBERSW*/\n    private void Start() { Run().Forget(); }\n" +
                "    public async UniTask Run()\n    {\n        await UniTask.Yield();\n        /*EDITW*/\n    }\n}\n"),
            ("FzW2.cs", WaitHead + "public class FzW2 : FzWBase\n{\n    public override void OnStringLoadSuccess(IVRCStringDownload result) { n++; }\n    /*MEMBERSW*/\n" +
                "    public async UniTask Run()\n    {\n        var s = await this.LoadStringAsync(url); n = s.Result.Length;\n        /*EDITW*/\n    }\n}\n"),
            ("FzW3a.cs", WaitHead + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic partial class FzW3 : UdonSharpBehaviour\n{\n" + WaitFields +
                "    private UniTask<IVRCStringDownload> _fl;\n    /*MEMBERSW*/\n}\n"),
            ("FzW3b.cs", WaitHead + "public partial class FzW3\n{\n    public async UniTask Run()\n    {\n        _fl = this.LoadStringAsync(url, _cts.Token);\n" +
                "        var f = await _fl; n = f.Result.Length;\n        /*EDITW*/\n    }\n}\n"),
            ("FzMaker.cs","public static class FzMaker\n{\n    public static FzCounter Make() { return new FzCounter(); }\n    public static FzBox<string> Boxed() { return new FzBox<string>(\"m\", 5); }\n}\n"),
        };

        private const string WaitHead = "using System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Components;\n" +
            "using VRC.SDK3.Image;\nusing VRC.SDK3.Rendering;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDKBase;\nusing VRC.Udon.Common;\n";

        private const string WaitFields =
            "    public GameObject target; public Texture tex; public VRCUrl url; public Material mat; public int n;\n" +
            "    protected VRCImageDownloader _loader = new VRCImageDownloader();\n    protected CancellationTokenSource _cts = new CancellationTokenSource();\n";

        // ---- 編集 ----------------------------------------------------------------------------------

        internal sealed class Fuzz
        {
            public System.Random Rng;
            public List<(string File, string Text)> Files;
            public readonly List<(string File, string Inserted)> Applied = new List<(string, string)>();
            public int Counter;
            /// <summary>#290 の待ちを足す・消す編集だけにする（#301）</summary>
            public bool OnlyWaits;
        }

        private static readonly string[] Types = { "int", "string", "float" };
        private static readonly string[] Values = { "3", "\"s\"", "1.5f" };

        /// <summary>Run の中に足す文（生成したクラスを作る文か）</summary>
        private static (string Stmt, bool Generated)[] Statements(System.Random r, int n, int k)
        {
            int ti = r.Next(Types.Length);
            string t = Types[ti], val = Values[ti];
            return new[]
            {
                ($"var zA{n} = new {{ A = v, B = \"b\" }}; v += zA{n}.A;", true),
                ($"var zA{n} = new {{ A = v, B = \"b\" }}; v += zA{n}.Equals(new {{ A = 1, B = \"b\" }}) ? 1 : 0;", true),
                ($"var zA{n} = new {{ A = v, B = \"b\" }}; Debug.Log(zA{n});", true),
                ($"var zA{n} = new {{ Q = {k} }}; v += zA{n}.Q;", true),
                ($"var zT{n} = (v, 1.5f); v += (int)zT{n}.Item2;", true),
                ($"var zT{n} = (v, 1.5f); v += zT{n} == (1, 1.5f) ? 1 : 0;", true),
                ($"System.Func<int, int> zF{n} = x => x + {k}; v = zF{n}(v);", true),
                ($"System.Func<int, int> zF{n} = x => x + v; zF{n} += x => x * 2; v = zF{n}(1);", true),
                ($"System.Func<string, int> zS{n} = s => s.Length; v += zS{n}(\"ab\");", true),
                ($"var zL{n} = new System.Collections.Generic.List<int> {{ v, 2 }}; v += System.Linq.Enumerable.Count(zL{n}, x => x > {k});", true),
                ($"var zC{n} = new FzCounter(); zC{n}.Add(v); v = zC{n}.Value;", false),
                ($"var zW{n} = new FzWrap(); v = zW{n}.Bump(v);", false),
                ($"IFzShape zS{n} = new {(r.Next(2) == 0 ? "FzSquare" : "FzCircle")}(); v += zS{n}.Area();", false),
                ($"IFzShape zS{n} = new FzBox<{t}>({val}, {k}); v += zS{n}.Area();", false),
                ($"IFzHit zH{n} = new FzHitA(); v += zH{n}.Power();", false),
                ($"IFzHit2 zH{n} = new FzHitB(); v += zH{n}.Power();", false),
                ($"IFzHit zG{n} = new FzHitBox<{t}>({val}); v += zG{n}.Power();", false),
                ($"Debug.Log(FzUtil.Pick<{t}>({val}, {val}, true));", false),
                ($"Debug.Log({val}.Same());", false),
                ($"v += v.Same();", false),
                ($"var zP{n} = GetComponent<FzBaseB>(); if (zP{n} != null) v += zP{n}.V();", false),
                ($"v += new FzCalc().Apply(v);", false),
                ($"Debug.Log({k} + {n});", false),
                ($"var zR{n} = new FzCounter[] {{ new FzCounter(), new FzCounter() }}; zR{n}[0].Add(v); v += zR{n}[0].Value;", false),
                ($"var zV{n} = new System.Collections.Generic.List<IFzShape> {{ new FzSquare(), new FzBox<int>(1, {k}) }}; foreach (var e in zV{n}) v += e.Area();", false),
                ($"var zD{n} = new System.Collections.Generic.Dictionary<string, int>(); zD{n}[\"a\"] = v; v += zD{n}[\"a\"];", false),
                ($"v += v switch {{ 1 => {k}, 2 => 3, _ => 0 }};", false),
                ($"var zI{n} = new {{ A = v, B = \"b\" }}; Debug.Log($\"{{zI{n}}} {{v}}\");", true),
                ($"int zl{n}(int x) => x + {k}; v = zl{n}(v);", false),
                ($"int zm{n}(int x) => x + v; System.Func<int, int> zn{n} = zm{n}; v = zn{n}({k});", true),
                ($"IFzDamage zd{n} = GetComponent<FzEnemy>(); if (zd{n} != null) v += zd{n}.Damage({k});", false),
                ($"var zc{n} = GetComponent<FzBaseC>(); if (zc{n} != null) v = zc{n}.D()(v) + zc{n}.Hp2;", true),
                ($"v += new FzCounter().Double;", false),
                ($"v += v.Inc();", false),
                ($"v += FzMaker.Make().Value;", false),
                ($"v += FzMaker.Boxed().Area();", false),
                ($"var zK{n} = FzMaker.Make(); zK{n}.Add({k}); v += zK{n}.Value;", false),
                ($"var zM{n} = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(new System.Collections.Generic.List<int> {{ v, {k} }}, x => x > 1)); v += zM{n}.Count;", true),
            };
        }

        private const string FzTween = "VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear)";

        /// <summary>#290 の待ちを使う async メソッドの中（FzWBase・FzW1・FzW2・FzW3）で書ける文（#301）</summary>
        private static string[] WaitStatements(int n, int k) => new[]
        {
            $"var s{n} = await this.LoadStringAsync(url); n = s{n}.Result.Length;",
            $"var q{n} = await this.RequestSerializationAsync(); n = q{n}.byteCount;",
            $"var d{n} = await _loader.DownloadImage(url, mat, this, null).ToUniTask(); n = d{n}.Result != null ? 1 : 0;",
            $"var r{n} = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); n = r{n}.width;",
            $"await {FzTween}.ToUniTask();",
            $"var t{n} = await this.LoadStringAsync(url, _cts.Token); n = t{n}.Result.Length;",
            $"var u{n} = await this.RequestSerializationAsync(_cts.Token); n = u{n}.byteCount;",
            $"var c{n} = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); c{n}.CancelAfter({k}); if (c{n}.IsCancellationRequested) n = 0;",
            $"_cts.Cancel(); if (_cts.IsCancellationRequested) n = {k};",
            $"var (a{n}, b{n}) = await UniTask.WhenAll(this.LoadStringAsync(url), this.RequestSerializationAsync()); n = a{n}.Result.Length + b{n}.byteCount;",
            $"int i{n} = await UniTask.WhenAny({FzTween}.ToUniTask(), this.RequestSerializationAsync(_cts.Token)); n = i{n};",
            $"var (g{n}, h{n}) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), _loader.DownloadImage(url, mat, this, null).ToUniTask()); n = g{n}.width;",
        };

        /// <summary>#290 の待ちのクラスに足すメンバー（自分で書く完了のイベント。2 回足すと C# のエラーになり、その段は取り消す）</summary>
        private static string[] WaitMembers(int n, int k) => new[]
        {
            $"public override void OnPostSerialization(SerializationResult result) {{ n += {k}; }}",
            $"public override void OnImageLoadError(IVRCImageDownload result) {{ n += {k}; }}",
            $"public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request) {{ n += {k}; }}",
            $"private CancellationTokenSource _z{n} = new CancellationTokenSource({k});",
        };

        /// <summary>using static・using の別名があるファイル（FzB13）だけで書ける文</summary>
        private static string[] AliasStatements(int n, int k) => new[]
        {
            $"v += Twice({k});",
            $"Debug.Log(Pick(\"a\", \"b\", true));",
            $"var zq{n} = new Sq(); zq{n}.S = {k}; v += zq{n}.Area();",
            $"v += Pick<int>(v, {k}, false);",
        };

        private static readonly string[] GenericTypes = { "int", "string", "float", "double", "long", "bool" };
        private static readonly string[] GenericValues = { "3", "\"s\"", "1.5f", "2.5", "5L", "true" };

        /// <summary>
        /// インタフェースのメソッドをもう呼んでいるファイル（FzB1・FzB15）で書く、ジェネリックのクラスの文（#252）。型引数は 6 種類なので、
        /// FzBox の型番号の枠（3 つまで 4）が溢れることもある。FzRing・FzPlain は、ほかで使っていないので、初めて使う・最後の使いをやめるが起きる
        /// </summary>
        private static string[] GenericStatements(System.Random r, int n, int k)
        {
            int ti = r.Next(GenericTypes.Length);
            string t = GenericTypes[ti], val = GenericValues[ti];
            return new[]
            {
                $"IFzShape zg{n} = new FzBox<{t}>({val}, {k}); v += zg{n}.Area();",
                $"IFzShape zg{n} = new FzBox<{t}>({val}, {k}); v += zg{n}.Area();",
                $"IFzShape zr{n} = new FzRing<{t}>({val}); v += zr{n}.Area();",
                $"var zp{n} = new FzPlain<{t}>({val}); Debug.Log(zp{n}.Get());",
            };
        }

        /// <summary>FzEnemy を使うファイル（FzAttack）だけで書ける文</summary>
        private static string[] AttackStatements(int n, int k) => new[]
        {
            $"if (enemy != null) v += enemy.Damage({k});",
            $"if (any is IFzDamage) v += ((IFzDamage)any).Damage({k});",
            $"IFzDamage zq{n} = any as IFzDamage; if (zq{n} != null) v += zq{n}.Damage(1);",
            $"if (enemy != null) {{ System.Func<int, int> zp{n} = enemy.Pub; v = zp{n}(v); }}",
            $"if (enemy != null) v = enemy.MakePriv()(v);",
            $"if (enemy != null) v = enemy + {k};",
            $"if (enemy != null) v += enemy.Echo<int>({k});",
            $"if (enemy != null) enemy.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.Owner, nameof(FzEnemy.Ping));",
        };

        /// <summary>編集を 1 つ当てて、その説明を返す</summary>
        internal static string Edit(Fuzz z)
        {
            System.Random r = z.Rng;
            int n = ++z.Counter, k = r.Next(1, 50), roll = r.Next(100);
            if (z.OnlyWaits)
                roll = roll < 30 && z.Applied.Count > 0 ? 0 : 50;   // 3 割は前に足したものを消す。ほかは待ちを足す（数字は変えない）

            // 前に足したものを消す
            if (roll < 25 && z.Applied.Count > 0)
            {
                int a = r.Next(z.Applied.Count);
                var (file, inserted) = z.Applied[a];
                int idx = z.Files.FindIndex(f => f.File == file);
                z.Files[idx] = (file, z.Files[idx].Text.Replace(inserted, ""));
                z.Applied.RemoveAt(a);
                return $"remove {file}: {inserted.Trim()}";
            }
            // 数字を変える
            if (roll < 40)
            {
                for (int tries = 0; tries < 20; tries++)
                {
                    int idx = r.Next(z.Files.Count);
                    MatchCollection ms = Regex.Matches(z.Files[idx].Text, @"= (\d+);");
                    if (ms.Count == 0)
                        continue;
                    Match m = ms[r.Next(ms.Count)];
                    string text = z.Files[idx].Text;
                    z.Files[idx] = (z.Files[idx].File, text.Substring(0, m.Groups[1].Index) + k + text.Substring(m.Groups[1].Index + m.Groups[1].Length));
                    return $"literal {z.Files[idx].File}@{m.Index}={k}";
                }
            }
            string slot, ins;
            var candidates = new List<int>();
            int sub = z.OnlyWaits ? 8 : r.Next(10);
            if (z.OnlyWaits)
                roll = 0;
            if (roll < 80 && sub == 1)
            {
                // 拡張メソッドの宣言と、ほかのファイルで呼ぶ文を一緒に足す。消すときは片方ずつなので、呼ぶ側の最初と最後も起きる
                int ti = r.Next(Types.Length);
                bool generic = r.Next(2) == 0;
                string decl = generic ? $"public static T E{n}<T>(this T q) {{ return q; }} " : $"public static int E{n}(this int q) {{ return q + {k}; }} ";
                string call = generic ? $"Debug.Log({Values[ti]}.E{n}()); " : $"v += v.E{n}(); ";
                int ext = z.Files.FindIndex(f => f.Text.Contains("/*EXT*/"));
                z.Files[ext] = (z.Files[ext].File, z.Files[ext].Text.Replace("/*EXT*/", decl + "/*EXT*/"));
                z.Applied.Add((z.Files[ext].File, decl));
                int[] users = Enumerable.Range(0, z.Files.Count).Where(i => z.Files[i].Text.Contains("/*EDIT*/")).ToArray();
                int user = users[r.Next(users.Length)];
                z.Files[user] = (z.Files[user].File, z.Files[user].Text.Replace("/*EDIT*/", call + "/*EDIT*/"));
                z.Applied.Add((z.Files[user].File, call));
                return $"ext {z.Files[ext].File}: {decl.Trim()} + {z.Files[user].File}: {call.Trim()}";
            }
            if (roll < 80 && sub >= 8)
            {
                // #290 の待ちを足す（#301）。6 回に 1 回は、自分で書く完了のイベントなどのメンバー
                bool member = r.Next(6) == 0;
                string[] waits = member ? WaitMembers(n, k) : WaitStatements(n, k);
                slot = member ? "/*MEMBERSW*/" : "/*EDITW*/";
                ins = waits[r.Next(waits.Length)] + " ";
            }
            else if (roll < 80 && sub == 3)
            {
                // ジェネリックのクラスの新しい型引数・初めて使う・最後の使い（#252）
                string[] generic = GenericStatements(r, n, k);
                slot = "/*EDITG*/";
                ins = generic[r.Next(generic.Length)] + " ";
            }
            else if (roll < 80 && sub == 2)
            {
                // インタフェースを実装したビヘイビアを、ほかのビヘイビアから使う文
                string[] attack = AttackStatements(n, k);
                slot = "/*EDITY*/";
                ins = attack[r.Next(attack.Length)] + " ";
            }
            else if (roll < 80 && sub == 0)
            {
                // using static・using の別名を使う文（呼ぶ側に、宣言したクラスの名前が出ない）
                string[] alias = AliasStatements(n, k);
                slot = "/*EDITX*/";
                ins = alias[r.Next(alias.Length)] + " ";
            }
            else if (roll < 80)
            {
                // Run の中に文を足す（生成したクラスを作る文は 4 割）
                var made = Statements(r, n, k);
                int[] generated = Enumerable.Range(0, made.Length).Where(i => made[i].Generated).ToArray();
                int[] plain = Enumerable.Range(0, made.Length).Where(i => !made[i].Generated).ToArray();
                int pick = r.Next(10) < 4 ? generated[r.Next(generated.Length)] : plain[r.Next(plain.Length)];
                slot = "/*EDIT*/";
                ins = made[pick].Stmt + " ";
            }
            else if (roll < 88)
            {
                // ビヘイビアにメンバーを足す
                string[] members = { $"public int zzField{n} = {k};", $"private int ZzM{n}(int q) {{ return q + {k}; }}", $"public string ZzS{n}() {{ return \"{k}\"; }}" };
                slot = "/*MEMBERS*/";
                ins = members[r.Next(members.Length)] + " ";
            }
            else if (roll < 94)
            {
                // 普通のクラスの中にラムダを足す（デリゲートの振り分けに入る）
                string[] lambdas = { $"System.Func<int, int> g{n} = x => x * {k}; v = g{n}(v);", $"System.Func<int, int> g{n} = x => x + v; v = g{n}(1);" };
                slot = "/*CALC*/";
                ins = lambdas[r.Next(lambdas.Length)] + " ";
            }
            else if (roll < 97)
            {
                // 普通のクラスにメソッドを足す（写しが増える）
                slot = "/*COUNTER*/";
                ins = $"public int M{n}() {{ return Value + {k}; }} ";
            }
            else
            {
                // ジェネリックメソッドを宣言したファイルを変える（写しは、使う側すべての型引数で決まる）
                slot = "/*UTIL*/";
                ins = $"public static int U{n}(int q) {{ return q + {k}; }} ";
            }
            for (int i = 0; i < z.Files.Count; i++)
                if (z.Files[i].Text.Contains(slot))
                    candidates.Add(i);
            int target = candidates[r.Next(candidates.Count)];
            z.Files[target] = (z.Files[target].File, z.Files[target].Text.Replace(slot, ins + slot));
            z.Applied.Add((z.Files[target].File, ins));
            return $"add {z.Files[target].File}: {ins.Trim()}";
        }

        // ---- 比べ ----------------------------------------------------------------------------------

        private (string[] Texts, string Summary, bool Errors, string Diagnostics) Lower(string name, List<(string File, string Text)> files)
        {
            string dir = Path.Combine(_root, name);
            TestSource[] sources = files.Select(f => new TestSource(f.File, f.Text)).ToArray();
            CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, sources);
            string[] texts = sources.Select(s =>
            {
                string path = Path.Combine(dir, "Assets", "UdonSharpPlusTests", s.FileName);
                return File.Exists(path) ? File.ReadAllText(path) : s.Text;
            }).ToArray();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            return (texts, IncrementalLowering.LastSummary, r.HasErrors, string.Join("\n", r.Diagnostics.Where(d => d.StartsWith("Error", StringComparison.Ordinal))));
        }

        private static string FirstDifference(string[] inc, string[] full, List<(string File, string Text)> files)
        {
            for (int i = 0; i < full.Length; i++)
            {
                if (inc[i] == full[i])
                    continue;
                string[] a = inc[i].Split('\n'), b = full[i].Split('\n');
                int line = 0;
                while (line < a.Length && line < b.Length && a[line] == b[line])
                    line++;
                string Cut(string[] s) => line < s.Length ? s[line].Trim() : "<end>";
                string x = Cut(a), y = Cut(b);
                int at = 0;
                while (at < x.Length && at < y.Length && x[at] == y[at])
                    at++;
                int from = Math.Max(0, at - 60);
                return $"{files[i].File} line {line + 1}:\n  incremental: …{x.Substring(from, Math.Min(160, x.Length - from))}\n  full:        …{y.Substring(from, Math.Min(160, y.Length - from))}";
            }
            return null;
        }

        /// <summary>
        /// 材料にランダムな編集を steps 段重ね、毎回、変更分だけの結果が全部のときと同じかを見る。
        /// 全部の書き換えでもエラーになる編集は取り消す。変更分だけが途中で全部に切り替わった段は、出力が全部のものなので比べない
        /// </summary>
        [Category("RandomEdits")]
        [TestCase(1, 25)]
        [TestCase(2, 25)]
        [TestCase(3, 25)]
        public void RandomEditsMatchTheFullLowering(int seed, int steps) => Run(seed, steps, false);

        /// <summary>
        /// #290 の待ち（文・WhenAll・WhenAny・トークン・自分で書く完了のイベント）を、基底・派生・partial のほかの部分に足す・消す編集だけを重ねる（#301）。
        /// 普通の編集に混ぜると 1 割に満たず、25 段で 1 回も起きないことがある
        /// </summary>
        [Category("RandomEdits")]
        [TestCase(11, 20)]
        [TestCase(12, 20)]
        public void RandomWaitEditsMatchTheFullLowering(int seed, int steps) => Run(seed, steps, true);

        private void Run(int seed, int steps, bool onlyWaits)
        {
            var z = new Fuzz { Rng = new System.Random(seed), Files = Corpus(), OnlyWaits = onlyWaits };
            var base0 = Lower("base", z.Files);
            Assert.That(base0.Errors, Is.False, "材料がコンパイルできない\n" + base0.Diagnostics);
            IncrementalLowering.LaunchDoneOverride = true;

            var log = new StringBuilder();
            int incremental = 0, compared = 0, reverted = 0;
            string cache = IncrementalLowering.CachePathOverride;
            for (int step = 1; step <= steps; step++)
            {
                var before = z.Files.ToList();
                var appliedBefore = z.Applied.ToList();
                string cacheBefore = File.Exists(cache) ? File.ReadAllText(cache) : null;
                int count = z.Rng.Next(10) < 7 ? 1 : 2;
                var edits = Enumerable.Range(0, count).Select(_ => Edit(z)).ToList();
                string head = $"#{step} [{string.Join(" ; ", edits)}]";

                var inc = Lower("inc", z.Files);
                string saved = File.Exists(cache) ? File.ReadAllText(cache) : null;
                if (!inc.Summary.StartsWith("incremental", StringComparison.Ordinal))
                {
                    if (inc.Errors)
                    {
                        // 全部の書き換えでもエラーになる編集（書けない形）は取り消す。C# のエラー（呼ぶ拡張メソッドを消したなど）は
                        // 書き換えのあとの U# のコンパイルで出るので、書き換えの結果はキャッシュに入っている。ファイルと揃うよう、キャッシュも段の前に戻す
                        reverted++;
                        if (cacheBefore != null)
                            File.WriteAllText(cache, cacheBefore);
                        z.Files = before;
                        z.Applied.Clear();
                        z.Applied.AddRange(appliedBefore);
                        log.AppendLine($"ERR  {head}");
                        continue;
                    }
                    log.AppendLine($"full {head} [{inc.Summary}]");
                    continue;
                }
                incremental++;
                IncrementalLowering.EnabledOverride = false;
                var full = Lower("full", z.Files);
                IncrementalLowering.EnabledOverride = true;
                if (saved != null)
                    File.WriteAllText(cache, saved);   // 次の段は、変更分だけの段で更新したキャッシュを使う
                compared++;
                Assert.That(inc.Errors, Is.EqualTo(full.Errors), $"{head}\nエラーの有無が違う\n{inc.Diagnostics}\n{full.Diagnostics}\n\n{log}");
                string diff = FirstDifference(inc.Texts, full.Texts, z.Files);
                Assert.That(diff, Is.Null, $"{head} [{inc.Summary}]\n{diff}\n\nここまで:\n{log}");
                log.AppendLine($"SAME {head} [{inc.Summary}]");
            }
            TestContext.WriteLine($"seed={seed} steps={steps} incremental={incremental} compared={compared} reverted={reverted}\n{log}");
        }
    }
}
