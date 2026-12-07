using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #293 のパネル：await this.LoadStringAsync(url) で、文字列の読み込みの完了を待つ。
    // 成功・失敗のイベントで続きが動くこと、別の URL を並べても値が取り違えられないこと、同じ URL を 2 つ待てること、
    // UniTask のフィールドに入れて WhenAll に並べられること、自分で書いた OnStringLoadSuccess も動くことを見る。
    // 読み込むのは、このリポジトリの LICENSE・source.json（raw.githubusercontent.com）。読み込みにはネットが要る。
    // 文字列の読み込みは 1 つずつ約 5 秒おきに進むので、6 つで 30 秒ほどかかる
    public class StringRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // sMIT：読み込めて、値の Url が渡したもので、Result が LICENSE。f：1 フレーム以上あとに再開した。
        // e404：ないファイルは、失敗のイベントで再開し、ErrorCode が分かる。
        // wa：WhenAll に別の URL を 2 つ（1 つは UniTask のフィールド）並べて、それぞれに自分の URL の値が返った。
        // same2：同じ URL を 2 つ並べて、両方読み込めた。u5：自分で書いた OnStringLoadSuccess が、成功の数（5 回）だけ呼ばれた
        private const string Expected = "sMIT;f;e404;wa;same2;u5;";
        private const string Name = "#293 LoadStringAsync (string loading)";

        public Text display;
        public VRCUrl license;
        public VRCUrl source;
        public VRCUrl missing;

        private string _log = "";
        private int _success;
        private UniTask<IVRCStringDownload> _t;

        public override void OnStringLoadSuccess(IVRCStringDownload result) { _success++; }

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
            resultReady = false;

            int f0 = Time.frameCount;
            var r = await this.LoadStringAsync(license);
            _log += "s" + (r.Url == license && r.Result != null && r.Result.StartsWith("MIT License") ? "MIT" : r.Error) + ";";
            _log += (Time.frameCount > f0 ? "f" : "same frame") + ";";
            var e = await this.LoadStringAsync(missing);            _log += "e" + e.ErrorCode + ";";

            _t = this.LoadStringAsync(source);
            var (a, b) = await UniTask.WhenAll(this.LoadStringAsync(license), _t);
            bool aOk = a.Url == license && a.Result != null && a.Result.StartsWith("MIT License");
            bool bOk = b.Url == source && b.Result != null && b.Result.Contains("com.pandanakami.listing");
            _log += (aOk && bOk ? "wa" : "wa a=" + aOk + " b=" + bOk) + ";";

            var (x, y) = await UniTask.WhenAll(this.LoadStringAsync(license), this.LoadStringAsync(license));
            _log += "same" + ((x.Result != null ? 1 : 0) + (y.Result != null ? 1 : 0)) + ";";

            await UniTask.Yield();
            _log += "u" + _success + ";";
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
