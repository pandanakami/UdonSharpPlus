using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;

namespace FeatureTests.Async
{
    // #305 のパネル：async メソッドの中の try { } catch (OperationCanceledException) { } で、キャンセルを受け止める
    public class TryCatchRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // dl：CancelAfter(200) で止まる Delay(5000) が catch に来て、続きは動かない（5 秒待たない）。ok：止まらなければ catch に来ない。
        // ch：子の async メソッドの中で止まると catch に来る。val：値を返す子が止まると、値を受け取らずに catch に来る。
        // loop：入れ子のループの奥の待ちが止まると、ループを抜けて catch に来る。tif：入れ子のループの奥の ThrowIfCancellationRequested() で、待たずに catch に来る。
        // re：内の catch の throw; で、外の catch に来る。gc：孫の中で止まると、子も止まり、try を持つ親の catch に来る。
        // awc：catch の中の await も動く。unc：外の try のない throw; は、今までどおりそこで終わる
        private const string Expected = "dl;ok;ch;val;loop;tif;re;gc;awc;unc;";
        private const string Name = "#305 try / catch (OperationCanceledException)";

        public Text display;

        private string _log = "";
        private bool _innerDone, _outerDone, _uncCaught, _uncAfter;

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
            await UniTask.Delay(5000, cancellationToken: token);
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

        private async UniTask Uncaught(CancellationToken token)
        {
            try
            {
                await UniTask.Delay(5000, cancellationToken: token);
            }
            catch (OperationCanceledException)
            {
                _uncCaught = true;
                throw;
            }
            _uncAfter = true;
        }

        private CancellationTokenSource After(int ms)
        {
            var cts = new CancellationTokenSource();
            cts.CancelAfter(ms);
            return cts;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            await UniTask.Yield();

            float t0 = Time.realtimeSinceStartup;
            bool caught = false, reached = false;
            try
            {
                await UniTask.Delay(5000, cancellationToken: After(200).Token);
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            float spent = Time.realtimeSinceStartup - t0;
            _log += (caught && !reached && spent < 2f ? "dl" : "dl failed " + caught + reached + " " + spent) + ";";

            caught = false;
            reached = false;
            var live = new CancellationTokenSource();
            try
            {
                await UniTask.Delay(100, cancellationToken: live.Token);
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (!caught && reached ? "ok" : "ok failed " + caught + reached) + ";";

            caught = false;
            reached = false;
            t0 = Time.realtimeSinceStartup;
            try
            {
                await Child(After(200).Token);
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            spent = Time.realtimeSinceStartup - t0;
            _log += (caught && !reached && spent < 2f ? "ch" : "ch failed " + caught + reached + " " + spent) + ";";

            caught = false;
            int v = -1;
            try
            {
                v = await Value(After(200).Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && v == -1 ? "val" : "val failed " + caught + " " + v) + ";";

            caught = false;
            int k = 0;
            var c5 = After(200);
            try
            {
                for (int i = 0; i < 3; i++)
                    while (true)
                    {
                        await UniTask.Yield(c5.Token);
                        k++;
                    }
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && k > 0 ? "loop" : "loop failed " + caught + " " + k) + ";";

            caught = false;
            k = 0;
            var c6 = new CancellationTokenSource();
            int f0 = Time.frameCount;
            try
            {
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        k++;
                        if (k == 4)
                            c6.Cancel();
                        c6.Token.ThrowIfCancellationRequested();
                    }
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && k == 4 && Time.frameCount == f0 ? "tif" : "tif failed " + caught + " " + k + " " + (Time.frameCount - f0)) + ";";

            bool innerCaught = false;
            caught = false;
            try
            {
                try
                {
                    await Child(After(200).Token);
                }
                catch (OperationCanceledException)
                {
                    innerCaught = true;
                    throw;
                }
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (innerCaught && caught ? "re" : "re failed " + innerCaught + caught) + ";";

            caught = false;
            try
            {
                await Outer(After(200).Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && !_innerDone && !_outerDone ? "gc" : "gc failed " + caught + _innerDone + _outerDone) + ";";

            k = 0;
            try
            {
                await Child(After(100).Token);
            }
            catch (OperationCanceledException)
            {
                await UniTask.Delay(100);
                k = 1;
                await UniTask.Yield();
                k = 2;
            }
            _log += (k == 2 ? "awc" : "awc failed " + k) + ";";

            Uncaught(After(200).Token);
            await UniTask.Delay(1000);
            _log += (_uncCaught && !_uncAfter ? "unc" : "unc failed " + _uncCaught + _uncAfter) + ";";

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
