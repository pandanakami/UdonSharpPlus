using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 書き換えるフィールド（List・Dictionary・タプル・普通のクラス・インタフェース・デリゲート・コルーチン・async）が同じ UdonSharpBehaviour にあっても、
    /// 同期する変数の並び（UASM の .sync の行）が、同期するフィールドだけのときと同じ（#284）。実際の同期は FeatureTests の ClientCheck（ボタン 19・20）で確かめる
    /// </summary>
    public class SyncLayoutTests
    {
        private const string Synced =
            "    [UdonSynced] private int _n;\n" +
            "    [UdonSynced] public string Label = \"\";\n" +
            "    [UdonSynced] private int[] _arr = new int[3];\n" +
            "    [UdonSynced, FieldChangeCallback(nameof(Pos))] private Vector3 _pos;\n" +
            "    public Vector3 Pos { get => _pos; set { _pos = value; } }\n" +
            "    [UdonSynced(UdonSyncMode.Linear)] private float _f;\n";

        private const string Lowered =
            "    private List<int> _history = new List<int>();\n" +
            "    private Dictionary<string, int> _seen = new Dictionary<string, int>();\n" +
            "    private (int, string) _last = (0, \"\");\n" +
            "    public SlNote Note = new SlNote();\n" +
            "    public SlNote[] Notes;\n" +
            "    private ISlShape _shape = new SlSquare();\n" +
            "    public ISlShape[] Shapes;\n" +
            "    public Action<int> OnValue;\n" +
            "    private Coroutine _co;\n" +
            "    private IEnumerator Wait() { yield return new WaitForSeconds(1f); _n++; }\n" +
            "    private async UniTask Later() { await UniTask.Delay(10); _n++; }\n" +
            "    public override void OnDeserialization() { _history.Add(_n); _seen[Label] = _n; _last = (_n, Label); Note.count++; if (OnValue != null) OnValue(_n); _co = StartCoroutine(Wait()); Later().Forget(); Debug.Log(_shape.Area()); }\n";

        private const string Types =
            "public class SlNote { public int count; }\n" +
            "public interface ISlShape { int Area(); }\n" +
            "public class SlSquare : ISlShape { public int Area() { return 4; } }\n";

        private static string Source(string mode, string members) =>
            "using System; using System.Collections; using System.Collections.Generic; using Cysharp.Threading.Tasks; using UdonSharp; using UnityEngine; using VRC.SDKBase;\n" +
            Types +
            "[UdonBehaviourSyncMode(BehaviourSyncMode." + mode + ")]\n" +
            "public class SlSync : UdonSharpBehaviour\n{\n" + members + "}\n";

        private static string[] SyncLines(string source)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SlSync.cs", source));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
            return r["SlSync"].Uasm.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith(".sync")).ToArray();
        }

        [TestCase("Manual")]
        [TestCase("Continuous")]
        public void LoweredFieldsDoNotChangeTheSyncedVariables(string mode)
        {
            string[] only = SyncLines(Source(mode, Synced));
            string[] mixed = SyncLines(Source(mode, Synced + Lowered));
            Assert.That(only.Length, Is.EqualTo(5), string.Join("\n", only));
            Assert.That(mixed, Is.EqualTo(only));
        }

        /// <summary>
        /// #290 の待ち（RequestSerializationAsync・LoadStringAsync の受け取り券の一覧、ToUniTask の UniTask のフィールドとトークンのフィールド（名前__ct）、
        /// CancellationTokenSource の int[][]）が足すフィールドも、同期する変数の並びを変えない（#301）
        /// </summary>
        [Test]
        public void ExternalWaitFieldsDoNotChangeTheSyncedVariables()
        {
            const string waits =
                "    public VRC.SDKBase.VRCUrl url;\n" +
                "    private System.Threading.CancellationTokenSource _cts = new System.Threading.CancellationTokenSource();\n" +
                "    private UniTask<VRC.SDK3.StringLoading.IVRCStringDownload> _load;\n" +
                "    private UniTask<VRC.Udon.Common.SerializationResult> _save;\n" +
                "    public void Begin() { _load = this.LoadStringAsync(url, _cts.Token); _save = this.RequestSerializationAsync(); }\n" +
                "    private async UniTask Run() { var s = await _load; var q = await _save; await this.RequestSerializationAsync(_cts.Token); _n = s.Result.Length + q.byteCount; }\n";
            string[] only = SyncLines(Source("Manual", Synced));
            string[] mixed = SyncLines(Source("Manual", Synced + Lowered + waits));
            Assert.That(mixed, Is.EqualTo(only));
        }
    }
}
