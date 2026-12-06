using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Image;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #292 のパネル：await loader.DownloadImage(...).ToUniTask() で、画像の読み込みの完了を待つ。
    // 成功・失敗のイベントで続きが動くこと、値（同じもの）が返ること、待っている途中で Dispose しても再開すること、
    // WhenAll に並べられること、自分で書いた OnImageLoadSuccess も動くことを見る。
    // 画像は、このリポジトリの Website/banner.png（1280×256。raw.githubusercontent.com は VRChat の画像の読み込みで使える）。読み込みにはネットが要る
    public class ImageRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // s1280x256：読み込めて、値（同じもの）の Result の大きさ。f：1 フレーム以上あとに再開した。
        // eDownloadError：ないファイルは、失敗のイベントで再開し、Error が分かる。
        // x：待っている途中で Dispose しても（失敗のイベントで）再開した。
        // wa2：WhenAll に 2 つ並べて、両方読み込めた。u3：自分で書いた OnImageLoadSuccess が、成功の数（3 回）だけ呼ばれた
        private const string Expected = "s1280x256;f;eDownloadError;x;wa2;u3;";
        private const string Name = "#292 ToUniTask (image download)";

        public Text display;
        public VRCUrl image;
        public VRCUrl missing;

        private string _log = "";
        private VRCImageDownloader _loader;
        private int _success;
        private bool _disposedResumed;

        public override void OnImageLoadSuccess(IVRCImageDownload result) { _success++; }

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

        private async UniTask Main()
        {
            _log = "";
            _success = 0;
            _disposedResumed = false;
            resultReady = false;
            if (_loader != null)
                _loader.Dispose();
            _loader = new VRCImageDownloader();

            int f0 = Time.frameCount;
            IVRCImageDownload d = _loader.DownloadImage(image, null, this, null);
            var r = await d.ToUniTask();
            _log += "s" + (r == d && r.State == VRCImageDownloadState.Complete && r.Result != null ? r.Result.width + "x" + r.Result.height : r.State.ToString()) + ";";
            _log += (Time.frameCount > f0 ? "f" : "same frame") + ";";

            var e = await _loader.DownloadImage(missing, null, this, null).ToUniTask();
            _log += "e" + e.Error.ToString() + ";";

            IVRCImageDownload x = _loader.DownloadImage(image, null, this, null);
            WaitDisposed(x);
            x.Dispose();
            await UniTask.WaitUntil(() => _disposedResumed);
            _log += "x;";

            var (a, b) = await UniTask.WhenAll(_loader.DownloadImage(image, null, this, null).ToUniTask(), _loader.DownloadImage(image, null, this, null).ToUniTask());
            _log += "wa" + ((a.State == VRCImageDownloadState.Complete ? 1 : 0) + (b.State == VRCImageDownloadState.Complete ? 1 : 0)) + ";";

            await UniTask.Yield();
            _log += "u" + _success + ";";
            Report();
        }

        private async UniTask WaitDisposed(IVRCImageDownload x)
        {
            await x.ToUniTask();
            _disposedResumed = true;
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
