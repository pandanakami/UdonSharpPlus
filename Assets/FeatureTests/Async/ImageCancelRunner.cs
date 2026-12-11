using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Image;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #308 のパネル：画像の読み込みの await d.ToUniTask(token) をキャンセルすると、待ちが止まるだけでなく、まだ読み込み中なら読み込みも Dispose する。
    // 画像は #292 のパネルと同じ Website/banner.png。読み込みにはネットが要る（VRChat の決まりで順番待ちがあるので、少し時間がかかる）
    public class ImageCancelRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // kl：try の中で 0.1 秒で止めると、catch に来て、読み込みは Dispose されている（State が Unloaded）。
        // pre：もう止まったトークンなら、その場で（同じフレームに）Dispose して catch に来る。
        // sup：SuppressCancellationThrow() は true を受け取り、読み込みは Dispose されている。
        // all：WhenAll は、トークンを渡した子を全部 Dispose し、渡していない子は止めない（あとで読み込める）。
        // ev：Dispose した読み込み（kl・pre・sup・all の 2 つで 5 つ）も、自分で書いた OnImageLoadError に State == Unloaded で届く。
        // ok：止めたあとでも、止まらないトークンの読み込みは最後まで読み込める
        private const string Expected = "kl;pre;sup;all;ev5;ok;";
        private const string Name = "#308 ToUniTask(token) cancel disposes image download";

        public Text display;
        public VRCUrl image;

        private string _log = "";
        private VRCImageDownloader _loader;
        private int _unloaded;
        private bool _allAfter;

        public override void OnImageLoadError(IVRCImageDownload result)
        {
            if (result.State == VRCImageDownloadState.Unloaded)
                _unloaded++;
        }

        // エディタの Play では、C# の側（プロキシ）の Start も動く。紛らわしいので、Udon のときだけ動かす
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

        private IVRCImageDownload Load() => _loader.DownloadImage(image, null, this, null);

        private bool Unloaded(IVRCImageDownload d) => d.State == VRCImageDownloadState.Unloaded;

        private CancellationTokenSource After(int ms)
        {
            var cts = new CancellationTokenSource();
            cts.CancelAfter(ms);
            return cts;
        }

        private async UniTask AllChild(IVRCImageDownload a, IVRCImageDownload b, IVRCImageDownload c, CancellationToken token)
        {
            var (x, y, z) = await UniTask.WhenAll(a.ToUniTask(token), b.ToUniTask(token), c.ToUniTask());
            _allAfter = x != null && y != null && z != null;
        }

        private async UniTask Main()
        {
            _log = "";
            _unloaded = 0;
            _allAfter = false;
            resultReady = false;
            if (_loader != null)
                _loader.Dispose();
            _loader = new VRCImageDownloader();

            bool caught = false;
            IVRCImageDownload d = Load();
            try
            {
                await d.ToUniTask(After(100).Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && Unloaded(d) ? "kl" : "kl failed " + caught + d.State) + ";";

            caught = false;
            var dead = new CancellationTokenSource();
            dead.Cancel();
            d = Load();
            int f0 = Time.frameCount;
            try
            {
                await d.ToUniTask(dead.Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && Unloaded(d) && Time.frameCount == f0 ? "pre" : "pre failed " + caught + d.State + (Time.frameCount - f0)) + ";";

            d = Load();
            var (c, cr) = await d.ToUniTask(After(100).Token).SuppressCancellationThrow();
            _log += (c && cr == null && Unloaded(d) ? "sup" : "sup failed " + c + d.State) + ";";

            IVRCImageDownload a = Load(), b = Load(), e = Load();
            bool ac = await AllChild(a, b, e, After(100).Token).SuppressCancellationThrow();
            bool eAlive = !Unloaded(e);
            var r = await e.ToUniTask();
            _log += (ac && Unloaded(a) && Unloaded(b) && eAlive && r.State == VRCImageDownloadState.Complete && !_allAfter
                ? "all" : "all failed " + ac + a.State + b.State + eAlive + r.State + _allAfter) + ";";

            await UniTask.DelayFrame(2);
            _log += "ev" + _unloaded + ";";

            var live = new CancellationTokenSource();
            d = Load();
            var ok = await d.ToUniTask(live.Token);
            _log += (ok.State == VRCImageDownloadState.Complete && ok.Result != null ? "ok" : "ok failed " + ok.State) + ";";

            Report();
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
