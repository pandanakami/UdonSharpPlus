using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #296・#300 のパネル：CancellationToken のタイムアウト（CancelAfter・new CancellationTokenSource(時間)・止まらないトークンにつなぐ CreateLinkedTokenSource）と、
    // ToUniTask・RequestSerializationAsync にトークンを渡して、完了が来ない待ちを止める形を見る。
    // 完了が来ない待ちは、終わらない tween（SetLoops(-1)）を使う。同期は VRChat ではすぐ終わるので、終わらない tween と WhenAll に並べて止める（#302）。
    // RequestSerializationAsync は Manual のクラスだけで使えるので、このクラスも Manual
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class TimeoutRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // ca：CancelAfter(200) の前は止まっておらず、あとは止まり、トークンつきの Delay(5000) の続きは動かない。
        // src：new CancellationTokenSource(200) も同じ。ow：CancelAfter(100) のあとの CancelAfter(800) で上書き（400 ms では止まらず、1100 ms では止まる）。
        // inf：CancelAfter(-1) で期限なしに戻る（Cancel() は効く）。lnk：CreateLinkedTokenSource(destroyCancellationToken) に CancelAfter。
        // 止める待ち（どれも続きが動かない）：tw（終わらない tween の ToUniTask(token)）・ser（RequestSerializationAsync(token)）・
        // pre（もう止まったトークン。終わった tween でも続かない）・wa（WhenAll）・wy（WhenAny）・var（UniTask の変数）・fd（UniTask のフィールド）。
        // tw では、止めた待ちの tween が Kill されたことも見る（#306。WhenAny でトークンを渡していない tween は動き続ける）。
        // 止まらずに続く：tw2（時間内に終わる tween）・wa2（WhenAll に時間内に終わる 2 つ）・dct（destroyCancellationToken を渡した tween）。
        // 自分で作ったトークンをつなぐ（#300）：lp（親の Cancel() で子も止まり、子の Cancel() は親に伝わらない）・la（つないだあとの親の CancelAfter で、子のトークンつきの Delay も止まる）・
        // lg（親の親の Cancel() で、孫も止まる）・larg（引数のトークンにタイムアウトを足す。止まらないトークンを渡しても、自分のタイムアウトで止まり、tween も Kill される）
        private const string Expected = "ca;src;ow;inf;lnk;tw;ser;pre;wa;wy;var;fd;tw2;wa2;dct;lp;la;lg;larg;";
        private const string Name = "#296 CancelAfter / ToUniTask(token)";

        public Text display;

        [UdonSynced] public int value;

        private string _log = "";
        private bool _delayed, _tw, _ser, _pre, _wa, _wy, _var, _fd, _la, _arg1, _arg2;
        private UniTask _ft;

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

        // 位置を変えない tween（自分の位置から自分の位置へ）
        private VRCTweenHandle Make(float seconds) =>
            VRCTween.TweenPosition(gameObject, transform.position, seconds, VRCTweenEase.Linear);

        private VRCTweenHandle Forever() => Make(0.3f).SetLoops(-1, VRCTweenLoopType.Restart);

        private async UniTask DelayLong(CancellationToken token) { await UniTask.Delay(5000, cancellationToken: token); _delayed = true; }
        private async UniTask WaitTween(VRCTweenHandle h, CancellationToken token) { await h.ToUniTask(token); _tw = true; }
        private async UniTask WaitSync(VRCTweenHandle h, CancellationToken token) { value++; await UniTask.WhenAll(this.RequestSerializationAsync(token), h.ToUniTask(token)); _ser = true; }
        private async UniTask WaitDone(VRCTweenHandle h, CancellationToken token) { await h.ToUniTask(token); _pre = true; }
        private async UniTask WaitAll(VRCTweenHandle h, CancellationToken token) { await UniTask.WhenAll(h.ToUniTask(token), Short()); _wa = true; }
        private async UniTask WaitAny(VRCTweenHandle a, VRCTweenHandle b, CancellationToken token) { await UniTask.WhenAny(a.ToUniTask(token), b.ToUniTask()); _wy = true; }
        private async UniTask WaitVar(VRCTweenHandle h, CancellationToken token) { var t = h.ToUniTask(token); await t; _var = true; }
        private async UniTask WaitField() { await _ft; _fd = true; }
        private async UniTask Short() { await UniTask.Yield(); }
        private async UniTask DelayLinked(CancellationToken token) { await UniTask.Delay(5000, cancellationToken: token); _la = true; }

        // 引数のトークンに、自分のタイムアウト（200 ms）を足して、終わらない tween を待つ（UniTask でよく見る書き方。#300）
        private async UniTask WithTimeout(VRCTweenHandle h, CancellationToken token, bool first)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(200);
            await h.ToUniTask(cts.Token);
            if (first) _arg1 = true; else _arg2 = true;
        }

        private async UniTask Main()
        {
            _log = "";
            _delayed = _tw = _ser = _pre = _wa = _wy = _var = _fd = _la = _arg1 = _arg2 = false;
            resultReady = false;
            await UniTask.Yield();

            var c1 = new CancellationTokenSource();
            c1.CancelAfter(200);
            bool before = c1.IsCancellationRequested;
            DelayLong(c1.Token).Forget();
            await UniTask.Delay(600);
            _log += (!before && c1.IsCancellationRequested && !_delayed ? "ca" : "ca failed " + before + _delayed) + ";";

            var c2 = new CancellationTokenSource(200);
            before = c2.IsCancellationRequested;
            await UniTask.Delay(400);
            _log += (!before && c2.IsCancellationRequested ? "src" : "src failed") + ";";

            var c3 = new CancellationTokenSource();
            c3.CancelAfter(100);
            c3.CancelAfter(TimeSpan.FromMilliseconds(800));
            await UniTask.Delay(400);
            bool mid = c3.IsCancellationRequested;
            await UniTask.Delay(700);
            _log += (!mid && c3.IsCancellationRequested ? "ow" : "ow failed " + mid) + ";";

            var c4 = new CancellationTokenSource();
            c4.CancelAfter(100);
            c4.CancelAfter(-1);
            await UniTask.Delay(400);
            mid = c4.IsCancellationRequested;
            c4.Cancel();
            _log += (!mid && c4.IsCancellationRequested ? "inf" : "inf failed") + ";";

            var c5 = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            c5.CancelAfter(150);
            before = c5.IsCancellationRequested;
            await UniTask.Delay(400);
            _log += (!before && c5.IsCancellationRequested ? "lnk" : "lnk failed") + ";";

            // 完了が来ない待ちを、1 つのトークン（200 ms）でまとめて止める
            var stop = new CancellationTokenSource();
            stop.CancelAfter(200);
            var done = new CancellationTokenSource();
            done.Cancel();
            VRCTweenHandle f1 = Forever(), f2 = Forever(), f3 = Forever(), f4 = Forever(), f5 = Forever(), f6 = Forever(), f7 = Forever();
            WaitTween(f1, stop.Token).Forget();
            WaitSync(f7, stop.Token).Forget();
            WaitDone(Make(0.05f), done.Token).Forget();
            WaitAll(f2, stop.Token).Forget();
            WaitAny(f3, f4, stop.Token).Forget();
            WaitVar(f5, stop.Token).Forget();
            _ft = f6.ToUniTask(stop.Token);
            WaitField().Forget();
            await UniTask.Delay(800);
            // 止めた待ちの tween は Kill される（#306）。WhenAny でトークンを渡していない f4 だけは動き続ける
            bool killed = !f1.IsActive && !f2.IsActive && !f3.IsActive && f4.IsActive && !f5.IsActive && !f6.IsActive;
            _log += (_tw ? "tw resumed" : killed ? "tw" : "tw kill " + f1.IsActive + f2.IsActive + f3.IsActive + f4.IsActive + f5.IsActive + f6.IsActive) + ";";
            _log += (_ser ? "ser resumed" : "ser") + ";";
            _log += (_pre ? "pre resumed" : "pre") + ";";
            _log += (_wa ? "wa resumed" : "wa") + ";";
            _log += (_wy ? "wy resumed" : "wy") + ";";
            _log += (_var ? "var resumed" : "var") + ";";
            _log += (_fd ? "fd resumed" : "fd") + ";";
            f1.Kill(); f2.Kill(); f3.Kill(); f4.Kill(); f5.Kill(); f6.Kill(); f7.Kill();

            // 時間内に終わるものは、ふつうに続く
            var later = new CancellationTokenSource();
            later.CancelAfter(3000);
            VRCTweenHandle s1 = Make(0.1f);
            await s1.ToUniTask(later.Token);
            _log += (s1.IsActive ? "tw2 active" : "tw2") + ";";
            VRCTweenHandle s2 = Make(0.1f), s3 = Make(0.2f);
            await UniTask.WhenAll(s2.ToUniTask(later.Token), s3.ToUniTask());
            _log += (s2.IsActive || s3.IsActive ? "wa2 active" : "wa2") + ";";
            VRCTweenHandle s4 = Make(0.1f);
            await s4.ToUniTask(destroyCancellationToken);
            _log += (s4.IsActive ? "dct active" : "dct") + ";";

            // 自分で作ったトークンをつなぐ（#300）
            var p1 = new CancellationTokenSource();
            var k1 = CancellationTokenSource.CreateLinkedTokenSource(p1.Token);
            var p2 = new CancellationTokenSource();
            var k2 = CancellationTokenSource.CreateLinkedTokenSource(p2.Token, destroyCancellationToken);
            bool fresh = !k1.IsCancellationRequested && !k2.IsCancellationRequested;
            p1.Cancel();
            k2.Cancel();
            _log += (fresh && k1.IsCancellationRequested && k2.IsCancellationRequested && !p2.IsCancellationRequested ? "lp" : "lp failed") + ";";

            var p3 = new CancellationTokenSource();
            var k3 = CancellationTokenSource.CreateLinkedTokenSource(p3.Token);
            DelayLinked(k3.Token).Forget();
            p3.CancelAfter(150);
            await UniTask.Delay(400);
            _log += (k3.IsCancellationRequested && !_la ? "la" : "la failed") + ";";

            var g = new CancellationTokenSource();
            var gp = CancellationTokenSource.CreateLinkedTokenSource(g.Token);
            var gc = CancellationTokenSource.CreateLinkedTokenSource(new CancellationTokenSource().Token, gp.Token);
            before = gc.IsCancellationRequested;
            g.Cancel();
            _log += (!before && gc.IsCancellationRequested && gp.IsCancellationRequested ? "lg" : "lg failed") + ";";

            var outer = new CancellationTokenSource();
            VRCTweenHandle a1 = Forever(), a2 = Forever();
            WithTimeout(a1, outer.Token, true).Forget();
            WithTimeout(a2, destroyCancellationToken, false).Forget();
            await UniTask.Delay(600);
            // 自分のタイムアウトで止まった待ちの tween は Kill される（#306）
            _log += (!_arg1 && !_arg2 && !a1.IsActive && !a2.IsActive && !outer.IsCancellationRequested ? "larg" : "larg failed " + _arg1 + _arg2 + a1.IsActive + a2.IsActive) + ";";
            a1.Kill(); a2.Kill();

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
