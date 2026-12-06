using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Rendering;

namespace FeatureTests.Async
{
    // #295（#291）のパネル：await X.ToUniTask() で、GPU の読み出し（VRCAsyncGPUReadback）の完了を待つ。
    // 完了のイベント（OnAsyncGpuReadbackComplete）で続きが動くこと、値（同じ要求）が返ること、同時に 2 つ待てること、WhenAll・WhenAny に並べられること（#298）、
    // もう終わった要求は待たずに続くこと、自分で書いた OnAsyncGpuReadbackComplete も動くことを見る
    public class ToUniTaskRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // r4x4c：値（読み出した要求の大きさと、最初の画素が赤）。f：1 フレーム以上あとに再開した。
        // ab2：2 つを同時に待って、両方再開した（終わった数）。d0：もう終わった要求は、待たずに同じフレームで続く。
        // wa8：WhenAll に 2 つの ToUniTask を並べて、両方終わった値（幅の合計）が返った（#298）。
        // wyd：WhenAny に 2 つの ToUniTask を並べて、終わったほうの値が返った（#298）。
        // v4s：ToUniTask を変数に入れて await し、値が返った。もう待った変数をまた WhenAll に並べても、同じ要求が返った（#298）。
        // fd4：ToUniTask をフィールドに入れて await し、値が返った（#298）。
        // e11：自分で書いた OnAsyncGpuReadbackComplete が、読み出しの数（11 回）だけ呼ばれた
        private const string Expected = "r4x4c;f;ab2;wa8;wyd;v4s;fd4;d0;e11;";
        private const string Name = "#295 ToUniTask (GPU readback)";

        public Text display;
        public Texture tex;

        private string _log = "";
        private UniTask<VRCAsyncGPUReadbackRequest> _tf;
        private int _events;
        private int _both;

        public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request) { _events++; }

        // エディタの Play では、C# の側（プロキシ）の Start も動く。C# の側には完了のイベントが届かず（e0 になる）、ログが紛らわしいので、Udon のときだけ動かす
        private void Start()
        {
#if COMPILER_UDONSHARP
            Main().Forget();
#endif
        }

        public override void Interact()
        {
#if COMPILER_UDONSHARP
            Main().Forget();
#endif
        }

        private async UniTask Main()
        {
            _log = "";
            _events = 0;
            _both = 0;
            resultReady = false;

            int f0 = Time.frameCount;
            var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            var pixels = new Color32[r.width * r.height];
            bool read = r.done && !r.hasError && r.TryGetData(pixels, 0);
            _log += "r" + r.width + "x" + r.height + (read && pixels[0].r == 255 && pixels[0].g == 0 ? "c" : "?") + ";";
            _log += (Time.frameCount > f0 ? "f" : "same frame " + (Time.frameCount - f0)) + ";";

            A();
            B();
            await UniTask.WaitUntil(() => _both == 2);
            _log += "ab" + _both + ";";

            var (wa, wb) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask());
            _log += "wa" + (wa.done && wb.done ? wa.width + wb.width : -1) + ";";

            VRCAsyncGPUReadbackRequest p1 = VRCAsyncGPUReadback.Request(tex, 0, this);
            VRCAsyncGPUReadbackRequest p2 = VRCAsyncGPUReadback.Request(tex, 0, this);
            var (wi, w1, w2) = await UniTask.WhenAny(p1.ToUniTask(), p2.ToUniTask());
            VRCAsyncGPUReadbackRequest won = wi == 0 ? w1 : w2;
            _log += "wy" + (won != null && won.done ? "d" : "?") + ";";
            await UniTask.WaitUntil(() => p1.done && p2.done);

            var tv = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            var tu = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            var rv = await tv;
            var (x1, x2) = await UniTask.WhenAll(tv, tu);
            _log += "v" + (rv.done ? rv.width : -1) + (x1 == rv && x2.done ? "s" : "?") + ";";

            _tf = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            var rf = await _tf;
            _log += "fd" + (rf.done ? rf.width : -1) + ";";

            VRCAsyncGPUReadbackRequest q = VRCAsyncGPUReadback.Request(tex, 0, this);
            await UniTask.WaitUntil(() => q.done);
            int f1 = Time.frameCount;
            await q.ToUniTask();
            _log += "d" + (Time.frameCount - f1) + ";";

            await UniTask.Yield();
            _log += "e" + _events + ";";
            Report();
        }

        private async UniTask A()
        {
            await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            _both++;
        }

        private async UniTask B()
        {
            VRCAsyncGPUReadbackRequest b = VRCAsyncGPUReadback.Request(tex, 0, this);
            await b.ToUniTask();
            _both++;
        }

        private void Report()
        {
            bool ok = _log == Expected;
            string text = Name + "\n" + (ok ? "RESULT: OK" : "RESULT: NG") + "\n\n";
            string[] e = Expected.Split(';');
            string[] a = _log.Split(';');
            int n = Mathf.Max(e.Length, a.Length);
            for (int i = 0; i < n; i++)
            {
                string ei = i < e.Length ? e[i] : "<none>";
                string ai = i < a.Length ? a[i] : "<none>";
                text += ei == ai ? $"OK  {ai}\n" : $"NG  {ai}\n    expected {ei}\n";
            }
            resultName = Name; resultOk = ok; resultText = _log; resultReady = true;
            Debug.Log("[FeatureTests] " + Name + " " + (ok ? "OK" : "NG") + " | " + _log);
            if (display != null)
                display.text = text;
        }
    }
}
