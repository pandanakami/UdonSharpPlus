using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #304 のパネル：await X.SuppressCancellationThrow() で、キャンセルされても止まらず、キャンセルされたかを値で受け取る
    public class SuppressRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // dc：CancelAfter(200) で止まる Delay(5000) が、true を返して続く（5 秒待たない）。dn：止まらない Delay は false。
        // pre：もう止まったトークンは、待たずに（同じフレームで）true。tw：終わらない tween の ToUniTask(token) も true で続く。
        // str：もう止まったトークンの LoadStringAsync は、頼まずに (true, null)。
        // ch：子の async メソッドの中で止まると、親は止まらずに true で続く。chn：止まらない子は false。
        // val：値を返す子が止まると (true, 既定の値)。valn：止まらなければ (false, 値)。
        // gc：孫の中で止まると、子も止まり、受け止めた親は true で続く。
        // tail：受け止めたあとの、受け止めない待ちは、今までどおり止まると続かない
        private const string Expected = "dc;dn;pre;tw;str;ch;chn;val;valn;gc;tail;";
        private const string Name = "#304 SuppressCancellationThrow";

        public Text display;
        public VRCUrl license;

        private string _log = "";
        private bool _tailA, _tailB, _innerDone, _outerDone;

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

        private async UniTask Child(CancellationToken token)
        {
            await UniTask.Delay(5000, cancellationToken: token);
        }

        private async UniTask<int> Value(CancellationToken token)
        {
            await UniTask.Delay(300, cancellationToken: token);
            return 3;
        }

        private async UniTask Inner(CancellationToken token)
        {
            await UniTask.Delay(5000, cancellationToken: token);
            _innerDone = true;
        }

        private async UniTask Outer(CancellationToken token)
        {
            await Inner(token);
            _outerDone = true;
        }

        private async UniTask Tail(CancellationToken token)
        {
            bool c = await UniTask.Delay(5000, cancellationToken: token).SuppressCancellationThrow();
            _tailA = c;
            await UniTask.Delay(10, cancellationToken: token);
            _tailB = true;
        }

        private CancellationTokenSource Cancelled()
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            return cts;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            await UniTask.Yield();

            float t0 = Time.realtimeSinceStartup;
            var c1 = new CancellationTokenSource();
            c1.CancelAfter(200);
            bool dc = await UniTask.Delay(5000, cancellationToken: c1.Token).SuppressCancellationThrow();
            float spent = Time.realtimeSinceStartup - t0;
            _log += (dc && spent < 2f ? "dc" : "dc failed " + dc + " " + spent) + ";";

            var c2 = new CancellationTokenSource();
            bool dn = await UniTask.Delay(100, cancellationToken: c2.Token).SuppressCancellationThrow();
            _log += (!dn ? "dn" : "dn failed") + ";";

            var c3 = Cancelled();
            int f0 = Time.frameCount;
            bool pre = await UniTask.Delay(1000, cancellationToken: c3.Token).SuppressCancellationThrow();
            _log += (pre && Time.frameCount == f0 ? "pre" : "pre failed " + pre + " " + (Time.frameCount - f0)) + ";";

            var c4 = new CancellationTokenSource();
            c4.CancelAfter(200);
            var forever = VRCTween.TweenPosition(gameObject, transform.position, 0.3f, VRCTweenEase.Linear).SetLoops(-1, VRCTweenLoopType.Restart);
            bool tw = await forever.ToUniTask(c4.Token).SuppressCancellationThrow();
            forever.Kill();
            _log += (tw ? "tw" : "tw failed") + ";";

            var (sc, sd) = await this.LoadStringAsync(license, c3.Token).SuppressCancellationThrow();
            _log += (sc && sd == null ? "str" : "str failed " + sc + " " + (sd != null)) + ";";

            var c5 = new CancellationTokenSource();
            c5.CancelAfter(200);
            t0 = Time.realtimeSinceStartup;
            bool ch = await Child(c5.Token).SuppressCancellationThrow();
            spent = Time.realtimeSinceStartup - t0;
            _log += (ch && spent < 2f ? "ch" : "ch failed " + ch + " " + spent) + ";";

            var c6 = new CancellationTokenSource();
            bool chn = await Child(c6.Token).SuppressCancellationThrow();
            _log += (!chn ? "chn" : "chn failed") + ";";

            var c7 = new CancellationTokenSource();
            c7.CancelAfter(100);
            var (vk, vv) = await Value(c7.Token).SuppressCancellationThrow();
            _log += (vk && vv == 0 ? "val" : "val failed " + vk + " " + vv) + ";";

            var (nk, nv) = await Value(c6.Token).SuppressCancellationThrow();
            _log += (!nk && nv == 3 ? "valn" : "valn failed " + nk + " " + nv) + ";";

            var c8 = new CancellationTokenSource();
            c8.CancelAfter(200);
            bool gc = await Outer(c8.Token).SuppressCancellationThrow();
            _log += (gc && !_innerDone && !_outerDone ? "gc" : "gc failed " + gc + _innerDone + _outerDone) + ";";

            var c9 = new CancellationTokenSource();
            c9.CancelAfter(200);
            Tail(c9.Token);
            await UniTask.Delay(1000);
            _log += (_tailA && !_tailB ? "tail" : "tail failed " + _tailA + _tailB) + ";";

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
