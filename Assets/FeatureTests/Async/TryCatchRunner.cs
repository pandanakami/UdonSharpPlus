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
        // cc：子が自分の catch で受け止めて最後まで動くと、親の catch には来ない。rep：ループの中の try で、止まる回だけ catch に来る（前の回の印が残らない）。
        // sup：try の中の SuppressCancellationThrow() は catch に来ずに true を受け取り、そのあとの止まらない待ちは false。
        // aft：子が catch のあと、try の外で同じキャンセル済みのトークンを待つと、そこで止まり、親の catch に来る。
        // brk：try の中の break・catch の中の continue・catch の中の break。ret：try の中・catch の中の return 値。
        // nm：try と catch・2 つの try で、同じ名前のローカル変数を宣言する。sw：switch の case の中の try と、try の中の switch（when のパターン）
        private const string Expected = "dl;ok;ch;val;loop;tif;re;gc;awc;unc;cc;rep;sup;aft;brk;ret;nm;sw;";
        private const string Name = "#305 try / catch (OperationCanceledException)";

        public Text display;

        private string _log = "";
        private bool _innerDone, _outerDone, _uncCaught, _uncAfter, _selfCaught, _selfAfter, _aftCaught, _aftReached;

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

        private async UniTask Wait(int ms, CancellationToken token)
        {
            await UniTask.Delay(ms, cancellationToken: token);
        }

        // 子が自分の catch でキャンセルを受け止め、最後まで動く
        private async UniTask SelfCatch(CancellationToken token)
        {
            try
            {
                await UniTask.Delay(5000, cancellationToken: token);
            }
            catch (OperationCanceledException)
            {
                _selfCaught = true;
            }
            _selfAfter = true;
        }

        // catch のあと、try の外で同じキャンセル済みのトークンを待つと、そこで止まる
        private async UniTask AfterCatch(CancellationToken token)
        {
            try
            {
                await UniTask.Delay(5000, cancellationToken: token);
            }
            catch (OperationCanceledException)
            {
                _aftCaught = true;
            }
            await UniTask.Delay(10, cancellationToken: token);
            _aftReached = true;
        }

        // try の中・catch の中の return
        private async UniTask<int> Ret(int ms, CancellationToken token, bool early)
        {
            try
            {
                await UniTask.Delay(ms, cancellationToken: token);
                if (early)
                    return 1;
            }
            catch (OperationCanceledException)
            {
                return 2;
            }
            return 3;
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

            var live2 = new CancellationTokenSource();
            caught = false;
            reached = false;
            try
            {
                await SelfCatch(After(200).Token);
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (reached && !caught && _selfCaught && _selfAfter ? "cc" : "cc failed " + reached + caught + _selfCaught + _selfAfter) + ";";

            string rep = "";
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (i % 2 == 0)
                        await Wait(5000, After(100).Token);
                    else
                        await Wait(50, live2.Token);
                    rep += "r";
                }
                catch (OperationCanceledException)
                {
                    rep += "c";
                }
            }
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    await UniTask.Delay(i == 0 ? 5000 : 50, cancellationToken: i == 0 ? After(100).Token : live2.Token);
                    rep += "r";
                }
                catch (OperationCanceledException)
                {
                    rep += "c";
                }
            }
            _log += (rep == "crcrcr" ? "rep" : "rep failed " + rep) + ";";

            caught = false;
            reached = false;
            bool s1 = false, s2 = false, s3 = true;
            try
            {
                s1 = await UniTask.Delay(5000, cancellationToken: After(200).Token).SuppressCancellationThrow();
                s2 = await Child(After(200).Token).SuppressCancellationThrow();
                reached = true;
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            s3 = await Wait(50, live2.Token).SuppressCancellationThrow();
            _log += (s1 && s2 && !s3 && reached && !caught ? "sup" : "sup failed " + s1 + s2 + s3 + reached + caught) + ";";

            caught = false;
            try
            {
                await AfterCatch(After(200).Token);
            }
            catch (OperationCanceledException)
            {
                caught = true;
            }
            _log += (caught && _aftCaught && !_aftReached ? "aft" : "aft failed " + caught + _aftCaught + _aftReached) + ";";

            int hits = 0, last = -1;
            for (int i = 0; i < 5; i++)
            {
                last = i;
                try
                {
                    await Wait(i < 2 ? 5000 : 10, i < 2 ? After(100).Token : live2.Token);
                    if (i == 3)
                        break;
                    hits += 10;
                }
                catch (OperationCanceledException)
                {
                    hits++;
                    continue;
                }
                hits += 100;
            }
            int w = 0;
            while (true)
            {
                try
                {
                    w++;
                    await UniTask.Delay(w < 3 ? 10 : 5000, cancellationToken: w < 3 ? live2.Token : After(100).Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            _log += (hits == 112 && last == 3 && w == 3 ? "brk" : "brk failed " + hits + " " + last + " " + w) + ";";

            int r1 = await Ret(10, live2.Token, true);
            int r2 = await Ret(5000, After(100).Token, true);
            int r3 = await Ret(10, live2.Token, false);
            _log += (r1 == 1 && r2 == 2 && r3 == 3 ? "ret" : "ret failed " + r1 + r2 + r3) + ";";

            int nm = 0;
            try
            {
                int x = 1;
                await Wait(10, live2.Token);
                nm += x;
                await Wait(5000, After(100).Token);
                nm += 100;
            }
            catch (OperationCanceledException)
            {
                int x = 20;
                await UniTask.Yield();
                nm += x;
            }
            try
            {
                int x = 300;
                await Wait(5000, After(100).Token);
                nm += x;
            }
            catch (OperationCanceledException)
            {
                int y = 4000;
                nm += y;
            }
            _log += (nm == 4021 ? "nm" : "nm failed " + nm) + ";";

            int sw = 0;
            for (int i = 0; i < 3; i++)
            {
                switch (i)
                {
                    case 0:
                        try
                        {
                            await Wait(5000, After(100).Token);
                            sw += 100;
                        }
                        catch (OperationCanceledException)
                        {
                            sw += 1;
                        }
                        break;
                    case 1:
                        try
                        {
                            await Wait(10, live2.Token);
                            sw += 10;
                        }
                        catch (OperationCanceledException)
                        {
                            sw += 1000;
                        }
                        break;
                    default:
                        try
                        {
                            switch (sw)
                            {
                                case var q when q == 11:
                                    await Wait(5000, After(100).Token);
                                    sw += 100;
                                    break;
                                default:
                                    sw += 10000;
                                    break;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            sw += 20;
                        }
                        break;
                }
            }
            _log += (sw == 31 ? "sw" : "sw failed " + sw) + ";";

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
