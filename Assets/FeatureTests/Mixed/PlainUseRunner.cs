using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;

namespace FeatureTests.Mixed
{
    // #283（#271 の軸 6-3）：UdonSharpBehaviour が使う普通のクラスの中で、UdonSharpBehaviour の List・Dictionary・タプルの戻り値を使う形（#268）と、
    // フィールドの初期化子の値・初期化子のない public のフィールドの値（#277）を、普通の C# と比べる

    public interface IPuShape { int Area(); }

    public class PuSquare : IPuShape
    {
        public int side;
        public PuSquare(int side) { this.side = side; }
        public int Area() => side * side;
    }

    public class PuThing
    {
        public int v;
        public List<int> items = new List<int> { 1 };
        public PuThing(int v) { this.v = v; }
    }

    // UdonSharpBehaviour の List・Dictionary・タプルの戻り値を、自分の変数・フィールドに入れて使う（#268）
    public class PuUser
    {
        public PlainUseRunner peer;
        private List<int> _mine;
        private Dictionary<string, int> _dict;

        public string Run()
        {
            List<int> l = peer.L;
            l.Add(4);
            Dictionary<string, int> d = peer.D;
            d["b"] = 2;
            List<int> m = peer.MakeList();
            m.Add(9);
            _mine = peer.L;
            _mine.Add(5);
            _dict = peer.D;
            _dict["c"] = 3;
            int c = peer.Count(_mine.Where(x => x > 2).ToList()) + peer.Count(new List<int> { 1, 2 });
            var (n, s) = peer.Tup();
            (int, string) t = peer.Tup();
            var u = peer.Tup();
            string r = l.Count + "," + peer.L.Count + "," + string.Join("", peer.L) + "," + d.Count + "," + peer.D["c"] + "," + m.Count + "," + peer.MakeList().Count + "," + c + "," + n + s + t.Item1 + t.Item2 + u.Item1 + peer.Tup().Item2;
            peer.L = new List<int> { 7 };
            r += "," + peer.L.Count + "," + _mine.Count;
            peer.L = _mine;
            return r + "," + peer.L.Count;
        }
    }

    public class PuGeneric<T>
    {
        public PlainUseRunner peer;
        public T value;
        public string Run()
        {
            List<int> l = peer.L;
            var (n, s) = peer.Tup();
            return value + ":" + l.Count + n + s;
        }
    }

    public partial class PuPartial { public PlainUseRunner peer; }

    public partial class PuPartial
    {
        public string Run()
        {
            List<int> l = peer.L;
            (int, string) t = peer.Tup();
            return l.Sum() + t.Item2;
        }
    }

    public static class PuUtil
    {
        public static string Run(PlainUseRunner peer)
        {
            List<int> l = peer.L;
            Dictionary<string, int> d = peer.D;
            var (n, s) = peer.Tup();
            return l.Max() + "," + d.Keys.Count + "," + n + s;
        }

        public static int Twice(int x) => x * 2;
    }

    public abstract class PuBase : UdonSharpBehaviour
    {
        protected List<int> baseItems = new List<int> { 7, 8 };
        protected int baseNum = PuUtil.Twice(5);
        protected (int, string) basePair = (6, "f");
    }

    public class PlainUseRunner : PuBase
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // 普通の C# での結果（エディタで Scenario() を普通の C# として実行したもの）
        private const string Expected = "I1=3,6,2,2;I2=3,1,3,True,2,4;I3=2b,9,2,13;I4=2,2,9,9;I5=15,10,6f;N1=True,True,True,True,True,True,True,True;N2=4,2,2,1,1;P1=5,5,12345,3,3,3,2,5,8t8t8t,1,5,5;P2=g:58t,15t,5,3,8t;";

        private const int K = 3;

        public Text display;

        // 初期化子のあるフィールド（#277）
        private List<int> _items = new List<int> { 1, 2, 3 };
        private Dictionary<string, int> _counts = new Dictionary<string, int> { { "a", 1 }, { "b", 2 } };
        private PuThing _thing = new PuThing(K);
        private PuThing[] _things = { new PuThing(1), null, new PuThing(2) };
        private (int, string) _pair = (2, "b");
        private IPuShape _shape = new PuSquare(K);
        private IPuShape[] _shapes = { new PuSquare(2), new PuSquare(3) };
        private List<int>[] _lists = { new List<int> { 1 }, new List<int> { 2, 3 } };
        private Dictionary<string, List<int>> _nested = new Dictionary<string, List<int>> { { "x", new List<int> { 4, 5 } } };
        private int _computed = PuUtil.Twice(K) + K;
        private List<PuThing> _thingList = new List<PuThing> { new PuThing(4) };

        // 初期化子のない public のフィールド（C# では null）
        public IPuShape[] noShapes;
        public IPuShape noShape;
        public PuThing noThing;
        public PuThing[] noThings;
        [VRC.Udon.Serialization.OdinSerializer.OdinSerialize] /* UdonSharp auto-upgrade: serialization */ public Action<int> noAction;
        [VRC.Udon.Serialization.OdinSerializer.OdinSerialize] /* UdonSharp auto-upgrade: serialization */ public Func<int, int>[] noFuncs;
        public (int, string)[] noPairs;
        [HideInInspector] public IPuShape[] hiddenShapes;

        // 普通のクラスから使う（#268）
        [NonSerialized] public List<int> L = new List<int> { 1, 2, 3 };
        [NonSerialized] public Dictionary<string, int> D = new Dictionary<string, int> { { "a", 1 } };
        public List<int> MakeList() => new List<int> { 1, 2 };
        public int Count(List<int> xs) => xs.Count;
        public (int, string) Tup() => (8, "t");

        private void Start() { Run(); }

        public override void Interact() { Run(); }

        private string Scenario()
        {
            string s = "";

            // I：フィールドの初期化子の値
            s += "I1=" + _items.Count + "," + _items.Sum() + "," + _counts.Count + "," + _counts["b"] + ";";
            s += "I2=" + _thing.v + "," + _thing.items.Count + "," + _things.Length + "," + (_things[1] == null) + "," + _things[2].v + "," + _thingList[0].v + ";";
            s += "I3=" + _pair.Item1 + _pair.Item2 + "," + _shape.Area() + "," + _shapes.Length + "," + _shapes.Sum(x => x.Area()) + ";";
            s += "I4=" + _lists.Length + "," + _lists[1].Count + "," + _nested["x"].Sum() + "," + _computed + ";";
            s += "I5=" + baseItems.Sum() + "," + baseNum + "," + basePair.Item1 + basePair.Item2 + ";";

            // N：初期化子のない public のフィールドは null
            s += "N1=" + (noShapes == null) + "," + (noShape == null) + "," + (noThing == null) + "," + (noThings == null) + "," + (noAction == null) + "," + (noFuncs == null) + "," + (noPairs == null) + "," + (hiddenShapes == null) + ";";

            // 初期化子の値を変えても、ほかのフィールドに影響しない（同じ参照を持たない）
            _items.Add(4);
            _thing.items.Add(2);
            _things[0].items.Add(3);
            s += "N2=" + _items.Count + "," + _thing.items.Count + "," + _things[0].items.Count + "," + _things[2].items.Count + "," + _thingList[0].items.Count + ";";

            // P：普通のクラスの中で、UdonSharpBehaviour の List・Dictionary・タプルの戻り値を使う（#268）
            L = new List<int> { 1, 2, 3 };
            D = new Dictionary<string, int> { { "a", 1 } };
            var user = new PuUser();
            user.peer = this;
            s += "P1=" + user.Run() + ";";
            var g = new PuGeneric<string>();
            g.peer = this;
            g.value = "g";
            var p = new PuPartial();
            p.peer = this;
            s += "P2=" + g.Run() + "," + p.Run() + "," + PuUtil.Run(this) + ";";
            return s;
        }

        public void Run()
        {
            string actual = Scenario();
            bool ok = actual == Expected;
            string text = "#283 plain-class use & initializers\n" + (ok ? "RESULT: OK (same as C#)" : "RESULT: NG") + "\n\n";
            string[] e = Expected.Split(';');
            string[] a = actual.Split(';');
            int n = Mathf.Max(e.Length, a.Length);
            for (int i = 0; i < n; i++)
            {
                string ei = i < e.Length ? e[i] : "<none>";
                string ai = i < a.Length ? a[i] : "<none>";
                text += ei == ai ? $"OK  {ai}\n" : $"NG  {ai}\n    expected {ei}\n";
            }
            resultName = "#283 plain-class use & initializers"; resultOk = ok; resultText = actual; resultReady = true;
            Debug.Log("[FeatureTests] #283 plain-class use " + (ok ? "OK" : "NG") + " | " + actual);
            if (display != null)
                display.text = text;
        }
    }
}
