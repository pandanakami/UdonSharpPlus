using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;

namespace FeatureTests.Async
{
    // #306 のパネル：await h.ToUniTask(token)（VRCTween）をキャンセルすると、待ちが止まるだけでなく、tween も Kill する
    public class TweenCancelRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // kl：try の中の 5 秒の tween を 0.2 秒で止めると、catch に来て tween は止まり、catch で戻した位置がそのまま（tween に上書きされない）。
        // ok：止まらないトークンなら、最後まで動いて続く。pre：もう止まったトークンなら、その場で Kill して catch に来る（待たない）。
        // sup：SuppressCancellationThrow() は true を受け取り、tween は止まる。var：UniTask の変数に入れて await しても止まる。
        // all：WhenAll は、トークンを渡した子を全部止め、渡していない子は止めない。any：WhenAny も同じ。
        // stop：try のない async メソッドで止まると、そのメソッドの続きは動かず、tween も止まる
        private const string Expected = "kl;ok;pre;sup;var;all;any;stop;";
        private const string Name = "#306 ToUniTask(token) cancel kills VRCTween";

        public Text display;
        public GameObject[] targets;

        private string _log = "";
        private Vector3[] _starts;
        private bool _varAfter, _allAfter, _anyAfter, _stopAfter;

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

        private VRCTweenHandle Move(int i, float seconds) =>
            VRCTween.TweenPosition(targets[i], _starts[i] + Vector3.up, seconds, VRCTweenEase.Linear);

        private void ResetAll()
        {
            for (int i = 0; i < targets.Length; i++)
                targets[i].transform.position = _starts[i];
        }

        private bool AtStart(int i) => (targets[i].transform.position - _starts[i]).magnitude < 0.001f;

        private CancellationTokenSource After(int ms)
        {
            var cts = new CancellationTokenSource();
            cts.CancelAfter(ms);
            return cts;
        }

        private async UniTask VarChild(VRCTweenHandle h, CancellationToken token)
        {
            var t = h.ToUniTask(token);
            await t;
            _varAfter = true;
        }

        private async UniTask AllChild(VRCTweenHandle a, VRCTweenHandle b, VRCTweenHandle c, CancellationToken token)
        {
            await UniTask.WhenAll(a.ToUniTask(token), b.ToUniTask(token), c.ToUniTask());
            _allAfter = true;
        }

        private async UniTask AnyChild(VRCTweenHandle a, VRCTweenHandle b, CancellationToken token)
        {
            int i = await UniTask.WhenAny(a.ToUniTask(token), b.ToUniTask());
            _anyAfter = i >= 0;
        }

        private async UniTask StopChild(VRCTweenHandle h, CancellationToken token)
        {
            await h.ToUniTask(token);
            _stopAfter = true;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            _varAfter = _allAfter = _anyAfter = _stopAfter = false;
            if (_starts == null)
            {
                _starts = new Vector3[targets.Length];
                for (int i = 0; i < targets.Length; i++)
                    _starts[i] = targets[i].transform.position;
            }
            ResetAll();
            await UniTask.Yield();

            bool caught = false;
            VRCTweenHandle h = Move(0, 5f);
            try
            {
                await h.ToUniTask(After(200).Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
                targets[0].transform.position = _starts[0];
            }
            await UniTask.Delay(300);
            _log += (caught && !h.IsActive && AtStart(0) ? "kl" : "kl failed " + caught + h.IsActive + AtStart(0)) + ";";

            var live = new CancellationTokenSource();
            h = Move(1, 0.2f);
            await h.ToUniTask(live.Token);
            _log += (!h.IsActive && (targets[1].transform.position - (_starts[1] + Vector3.up)).magnitude < 0.001f ? "ok" : "ok failed " + h.IsActive) + ";";

            caught = false;
            var dead = new CancellationTokenSource();
            dead.Cancel();
            h = Move(2, 5f);
            int f0 = Time.frameCount;
            try
            {
                await h.ToUniTask(dead.Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && !h.IsActive && Time.frameCount == f0 ? "pre" : "pre failed " + caught + h.IsActive + (Time.frameCount - f0)) + ";";

            h = Move(0, 5f);
            bool c =await h.ToUniTask(After(200).Token).SuppressCancellationThrow();
            _log += (c && !h.IsActive ? "sup" : "sup failed " + c + h.IsActive) + ";";

            ResetAll();
            h = Move(0, 5f);
            VarChild(h, After(200).Token).Forget();
            await UniTask.Delay(600);
            _log += (!h.IsActive && !_varAfter ? "var" : "var failed " + h.IsActive + _varAfter) + ";";

            ResetAll();
            VRCTweenHandle a = Move(0, 5f), b = Move(1, 5f), d = Move(2, 5f);
            AllChild(a, b, d, After(200).Token).Forget();
            await UniTask.Delay(600);
            _log += (!a.IsActive && !b.IsActive && d.IsActive && !_allAfter ? "all" : "all failed " + a.IsActive + b.IsActive + d.IsActive + _allAfter) + ";";
            d.Kill();

            ResetAll();
            a = Move(0, 5f);
            b = Move(1, 5f);
            AnyChild(a, b, After(200).Token).Forget();
            await UniTask.Delay(600);
            _log += (!a.IsActive && b.IsActive && !_anyAfter ? "any" : "any failed " + a.IsActive + b.IsActive + _anyAfter) + ";";
            b.Kill();

            h = Move(2, 5f);
            StopChild(h, After(200).Token).Forget();
            await UniTask.Delay(600);
            _log += (!h.IsActive && !_stopAfter ? "stop" : "stop failed " + h.IsActive + _stopAfter) + ";";

            ResetAll();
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
