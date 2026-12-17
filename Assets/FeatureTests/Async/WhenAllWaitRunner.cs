using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;

namespace FeatureTests.Async
{
    // #311 のパネル：UniTask.WhenAll・WhenAny の引数に、UniTask.Delay・DelayFrame・NextFrame・WaitUntil・WaitWhile をそのまま書く。
    // 待ちの子はコルーチンにならず、WhenAll・WhenAny が毎フレーム見る。文の await と同じく、どれも少なくとも 1 フレーム待つ
    public class WhenAllWaitRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // df3：WhenAll(1 フレームの子, DelayFrame(3)) は 3 フレーム。dfl5：WhenAll(5 フレームの子, DelayFrame(1)) は 5 フレーム。
        // nf1：WhenAll(NextFrame(), NextFrame()) は 1 フレーム。d：WhenAll(Delay(300), 1 フレームの子) は 0.3 秒以上（1 秒未満）。
        // wu：WaitUntil の条件が 1 フレームだけ成り立っても、見逃さずに終わる（2 秒の WhenAny で、先に終わる）。
        // ww：WaitWhile は、条件が外れたフレーム（3〜4 フレーム）で終わる。wu1：待ち始めに成り立っている WaitUntil も 1 フレーム待つ（文の await と同じ）。
        // any1-2：WhenAny(DelayFrame(10), DelayFrame(2), 5 フレームの子) は 1 番、2 フレーム。anyt1：WhenAny(終わらない子, Delay(200)) は 1 番（タイムアウト）。
        // tok：止まったトークンを渡した Delay は、WhenAll ごと止める（続きは動かない）。arg2：DelayFrame(k) の k は、待ち始めに 1 回だけ読む。
        // tw：VRCTween の ToUniTask() と DelayFrame を混ぜて並べる
        private const string Expected = "df3;dfl5;nf1;d;wu;ww;wu1;any1-2;anyt1;tok;arg2;tw;";
        private const string Name = "#311 WhenAll / WhenAny with waits";

        public Text display;

        private string _log = "";
        private bool _flag, _busy, _ready, _after;
        private int _k;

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

        private async UniTask Frames(int n)
        {
            await UniTask.DelayFrame(n);
        }

        private async UniTask Forever()
        {
            await UniTask.WaitUntil(() => false);
        }

        // 2 フレーム後に 1 フレームだけ _flag を立てる
        private async UniTask Pulse()
        {
            await UniTask.DelayFrame(2);
            _flag = true;
            await UniTask.DelayFrame(1);
            _flag = false;
        }

        private async UniTask Latch()
        {
            await UniTask.WhenAll(Pulse(), UniTask.WaitUntil(() => _flag));
        }

        private async UniTask Busy(int n)
        {
            _busy = true;
            await UniTask.DelayFrame(n);
            _busy = false;
        }

        private async UniTask Bump()
        {
            _k = 10;
            await UniTask.DelayFrame(1);
        }

        private async UniTask Cancelled(CancellationToken token)
        {
            await UniTask.WhenAll(Frames(1), UniTask.Delay(5000, cancellationToken: token));
            _after = true;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            _after = false;
            await UniTask.Yield();

            int f0 = Time.frameCount;
            await UniTask.WhenAll(Frames(1), UniTask.DelayFrame(3));
            _log += "df" + (Time.frameCount - f0) + ";";

            f0 = Time.frameCount;
            await UniTask.WhenAll(Frames(5), UniTask.DelayFrame(1));
            _log += "dfl" + (Time.frameCount - f0) + ";";

            f0 = Time.frameCount;
            await UniTask.WhenAll(UniTask.NextFrame(), UniTask.NextFrame());
            _log += "nf" + (Time.frameCount - f0) + ";";

            float t0 = Time.time;
            await UniTask.WhenAll(UniTask.Delay(300), Frames(1));
            float spent = Time.time - t0;
            _log += (spent >= 0.3f && spent < 1f ? "d" : "d failed " + spent) + ";";

            int w = await UniTask.WhenAny(Latch(), UniTask.Delay(2000));
            _log += (w == 0 ? "wu" : "wu failed " + w) + ";";

            f0 = Time.frameCount;
            await UniTask.WhenAll(Busy(3), UniTask.WaitWhile(() => _busy));
            int ww = Time.frameCount - f0;
            _log += (ww >= 3 && ww <= 4 ? "ww" : "ww failed " + ww) + ";";

            _ready = true;
            f0 = Time.frameCount;
            await UniTask.WhenAll(UniTask.WaitUntil(() => _ready));
            _log += "wu" + (Time.frameCount - f0) + ";";

            f0 = Time.frameCount;
            int a = await UniTask.WhenAny(UniTask.DelayFrame(10), UniTask.DelayFrame(2), Frames(5));
            _log += "any" + a + "-" + (Time.frameCount - f0) + ";";

            int t = await UniTask.WhenAny(Forever(), UniTask.Delay(200));
            _log += "anyt" + t + ";";

            var cts = new CancellationTokenSource();
            cts.CancelAfter(200);
            t0 = Time.realtimeSinceStartup;
            bool c = await Cancelled(cts.Token).SuppressCancellationThrow();
            spent = Time.realtimeSinceStartup - t0;
            _log += (c && !_after && spent < 2f ? "tok" : "tok failed " + c + _after + " " + spent) + ";";

            _k = 2;
            f0 = Time.frameCount;
            await UniTask.WhenAll(UniTask.DelayFrame(_k), Bump());
            _log += "arg" + (Time.frameCount - f0) + ";";

            var h = VRCTween.TweenPosition(gameObject, transform.position, 0.2f, VRCTweenEase.Linear);
            await UniTask.WhenAll(h.ToUniTask(), UniTask.DelayFrame(1));
            _log += (!h.IsActive ? "tw" : "tw failed") + ";";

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
