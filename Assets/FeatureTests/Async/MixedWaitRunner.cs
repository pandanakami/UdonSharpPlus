using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;
using VRC.SDK3.Image;
using VRC.SDK3.Rendering;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace FeatureTests.Async
{
    // #301 のパネル：#290 の待ち（GPU の読み出し・画像・文字列・同期・tween）の組み合わせと、タイムアウト（CancelAfter）・Cancel() で止める形を見る。
    // 同期は、エディタの Play のときだけ SerializationSim が次のフレームに OnPostSerialization を呼ぶ（ClientSim は呼ばない。#294）。
    // 完了が来ない待ちは、終わらない tween（SetLoops(-1)）を使う。同期は VRChat ではすぐ終わるので、止める形では終わらない tween と並べる（#302。エディタと実機で同じ期待）。
    // 画像・文字列は、#292・#293 と同じく、このリポジトリのファイルを読む（ネットが要る。読み込みは 5 秒に 1 回なので、ネットを使う行は少なめ）
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class MixedWaitRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";
        // 組み合わせ：all（4 種類を 1 つの WhenAll。値の取り違えなし）・seq（順に待つ）・any（WhenAny の番号）・vf（変数・フィールドに入れて WhenAll）。
        // タイムアウト：to（WhenAll 全体に 1 つのタイムアウト。終わらない tween を含むので止まる）・to2（時間内に終わる）・
        // tay（WhenAny のトークンつきの子が時間切れで止まると、ほかを待たずに止まる）・tay2（トークンつきの同期の子が、時間内に tween より先に終わる）・targ（引数のトークンにタイムアウトを足す）。
        // Cancel()：cg・ci・cs・cr・ct（GPU・画像・文字列・同期・tween を待ち始めてすぐ Cancel() すると、完了が来ても続かない）・
        // cw（WhenAll の途中で Cancel()）・cy（WhenAny の 1 つの子のトークンだけ Cancel()）・cp（親の Cancel() で、つないだ子のトークンの待ちも止まる）・
        // cn（Cancel() のあと、作り直したトークンで待つと最後まで動く）・cb（CancelAfter の期限の前の Cancel() で、すぐ止まる）
        private const string Expected = "all;seq;any;vf;to;to2;tay;tay2;targ;cg;ci;cs;cr;ct;cw;cy;cp;cn;cb;";
        private const string Name = "#301 mixed waits";

        public Text display;
        public Texture tex;
        public VRCUrl image;
        public VRCUrl license;

        [UdonSynced] public int value;

        private string _log = "";
        private VRCImageDownloader _loader;
        private UniTask<IVRCStringDownload> _fs;
        private bool _to, _tay, _arg1, _arg2, _cg, _ci, _cs, _cr, _ct, _cw, _cy, _cp, _cb;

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

        // 終わらない tween（完了が来ない待ち）。行の終わりに Kill する
        private VRCTweenHandle Forever() => Make(0.3f).SetLoops(-1, VRCTweenLoopType.Restart);

        // GPU の読み出しは、終わった（done）ことだけを見る。エディタが前面にないと Game ビューが描かれず、読み出しが hasError で終わることがあるため
        // （VRCAsyncGPUReadback の作りによる。値の中身は #295 のパネルで見る）
        private bool IsTex(VRCAsyncGPUReadbackRequest r) => r != null && r.done;
        private string Desc(VRCAsyncGPUReadbackRequest r) => r == null ? "null" : r.done + "/" + r.hasError;
        // 同期の結果：オーナーなら success。オーナーでなければ、同期は起きず、待たずに既定の結果（success = false・byteCount = 0）が返る（#302）
        private bool Synced(SerializationResult q) => Networking.IsOwner(gameObject) ? q.success : !q.success && q.byteCount == 0;
        private bool IsImage(IVRCImageDownload d) => d.State == VRCImageDownloadState.Complete && d.Result != null && d.Result.width == 1280;
        private bool IsLicense(IVRCStringDownload s) => s.Url == license && s.Result != null && s.Result.StartsWith("MIT License");

        // ---- タイムアウト ----
        private async UniTask AllTimeout(VRCTweenHandle f, CancellationToken token)
        {
            value++;
            await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(token), Make(0.1f).ToUniTask(token), this.RequestSerializationAsync(token), f.ToUniTask(token));
            _to = true;
        }

        private async UniTask AnyTimeout(VRCTweenHandle f)
        {
            var c = new CancellationTokenSource(200);
            await UniTask.WhenAny(Make(0.6f).ToUniTask(), f.ToUniTask(c.Token));
            _tay = true;
        }

        // 引数のトークンに、自分のタイムアウト（200 ms）を足して、混ぜた待ちを止める（#300）
        private async UniTask LinkedWait(VRCTweenHandle f, CancellationToken token, bool first)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(200);
            value++;
            await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(cts.Token), this.RequestSerializationAsync(cts.Token), f.ToUniTask(cts.Token));
            if (first) _arg1 = true; else _arg2 = true;
        }

        // ---- Cancel() ----
        private async UniTask WaitGpu(CancellationToken token) { await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(token); _cg = true; }
        private async UniTask WaitImage(CancellationToken token) { await _loader.DownloadImage(image, null, this, null).ToUniTask(token); _ci = true; }
        private async UniTask WaitString(CancellationToken token) { await this.LoadStringAsync(license, token); _cs = true; }
        private async UniTask WaitSync(CancellationToken token) { value++; await this.RequestSerializationAsync(token); _cr = true; }
        private async UniTask WaitTween(CancellationToken token) { await Make(0.2f).ToUniTask(token); _ct = true; }

        private async UniTask WaitAllMixed(CancellationToken token)
        {
            value++;
            await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(token), Make(0.5f).ToUniTask(token), this.RequestSerializationAsync(token));
            _cw = true;
        }

        private async UniTask WaitAnyOne(CancellationToken token)
        {
            await UniTask.WhenAny(Make(0.5f).ToUniTask(token), Make(0.6f).ToUniTask());
            _cy = true;
        }

        private async UniTask WaitLinked(VRCTweenHandle f, CancellationToken token)
        {
            value++;
            await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(token), this.RequestSerializationAsync(token), f.ToUniTask(token));
            _cp = true;
        }

        private async UniTask WaitBoth(CancellationToken token) { await Make(0.5f).ToUniTask(token); _cb = true; }

        private async UniTask Main()
        {
            _log = "";
            _to = _tay = _arg1 = _arg2 = _cg = _ci = _cs = _cr = _ct = _cw = _cy = _cp = _cb = false;
            resultReady = false;
            if (_loader != null)
                _loader.Dispose();
            _loader = new VRCImageDownloader();
            // Start の中の RequestSerialization は、VRChat では遅れて参加した人に届かないことがあるので、1 フレーム待ってから
            await UniTask.Yield();

            // ---- 組み合わせ ----
            value++;
            var (g, im, s, q) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), _loader.DownloadImage(image, null, this, null).ToUniTask(),
                this.LoadStringAsync(license), this.RequestSerializationAsync());
            _log += (IsTex(g) && IsImage(im) && IsLicense(s) && Synced(q) ? "all" : "all failed " + Desc(g) + " " + IsImage(im) + IsLicense(s) + Synced(q)) + ";";

            var g2 = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            value++;
            var q2 = await this.RequestSerializationAsync();
            VRCTweenHandle h2 = Make(0.1f);
            await h2.ToUniTask();
            _log += (IsTex(g2) && Synced(q2) && !h2.IsActive ? "seq" : "seq failed " + Desc(g2) + Synced(q2) + h2.IsActive) + ";";

            int i1 = await UniTask.WhenAny(Make(1f).ToUniTask(), VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask());
            value++;
            int i2 = await UniTask.WhenAny(Make(1f).ToUniTask(), this.RequestSerializationAsync());
            VRCTweenHandle fa = Forever();
            int i3 = await UniTask.WhenAny(Make(0.2f).ToUniTask(), fa.ToUniTask());
            fa.Kill();
            _log += (i1 == 1 && i2 == 1 && i3 == 0 ? "any" : "any failed " + i1 + i2 + i3) + ";";

            var keep = new CancellationTokenSource();
            var tg = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            _fs = this.LoadStringAsync(license);
            value++;
            var ts = this.RequestSerializationAsync(keep.Token);
            var (g3, s3, q3) = await UniTask.WhenAll(tg, _fs, ts);
            _log += (IsTex(g3) && IsLicense(s3) && Synced(q3) ? "vf" : "vf failed " + Desc(g3) + IsLicense(s3) + Synced(q3)) + ";";

            // ---- タイムアウト ----
            var t1 = new CancellationTokenSource();
            t1.CancelAfter(300);
            VRCTweenHandle f1 = Forever();
            AllTimeout(f1, t1.Token).Forget();
            await UniTask.Delay(700);
            f1.Kill();
            _log += (!_to && t1.IsCancellationRequested ? "to" : "to failed") + ";";

            var t2 = new CancellationTokenSource();
            t2.CancelAfter(3000);
            value++;
            var (g4, q4) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(t2.Token), this.RequestSerializationAsync(t2.Token));
            await Make(0.1f).ToUniTask(t2.Token);
            _log += (IsTex(g4) && Synced(q4) && !t2.IsCancellationRequested ? "to2" : "to2 failed " + Desc(g4) + Synced(q4) + t2.IsCancellationRequested) + ";";

            VRCTweenHandle f2 = Forever();
            AnyTimeout(f2).Forget();
            await UniTask.Delay(900);
            f2.Kill();
            _log += (_tay ? "tay resumed" : "tay") + ";";
            // トークンつきの同期の子が、時間内に（tween より先に）終わる
            var c2 = new CancellationTokenSource(3000);
            value++;
            int k = await UniTask.WhenAny(Make(1f).ToUniTask(), this.RequestSerializationAsync(c2.Token));
            _log += (k == 1 && !c2.IsCancellationRequested ? "tay2" : "tay2 failed " + k) + ";";

            var outer = new CancellationTokenSource();
            VRCTweenHandle f3 = Forever(), f4 = Forever();
            LinkedWait(f3, outer.Token, true).Forget();
            LinkedWait(f4, destroyCancellationToken, false).Forget();
            await UniTask.Delay(600);
            f3.Kill(); f4.Kill();
            _log += (!_arg1 && !_arg2 && !outer.IsCancellationRequested ? "targ" : "targ failed " + _arg1 + _arg2) + ";";

            // ---- Cancel()：待ち始めてすぐ止める。完了（GPU・同期は次のフレーム）が来ても、続きは動かない ----
            var cg = new CancellationTokenSource();
            WaitGpu(cg.Token).Forget();
            cg.Cancel();
            var ci = new CancellationTokenSource();
            WaitImage(ci.Token).Forget();
            ci.Cancel();
            var cs = new CancellationTokenSource();
            WaitString(cs.Token).Forget();
            cs.Cancel();
            var cr = new CancellationTokenSource();
            WaitSync(cr.Token).Forget();
            cr.Cancel();
            var ct = new CancellationTokenSource();
            WaitTween(ct.Token).Forget();
            ct.Cancel();
            await UniTask.Delay(800);
            _log += (_cg ? "cg resumed" : "cg") + ";";
            _log += (_ci ? "ci resumed" : "ci") + ";";
            _log += (_cs ? "cs resumed" : "cs") + ";";
            // オーナーでなければ、同期の待ちは頼んだその場で終わる（既定の結果）ので、Cancel() より先に終わっていて、続く（UniTask と同じ。#302）
            bool crDone = !Networking.IsOwner(gameObject);
            _log += (_cr == crDone ? "cr" : _cr ? "cr resumed" : "cr not resumed") + ";";
            _log += (_ct ? "ct resumed" : "ct") + ";";

            // WhenAll の途中（2 フレームあと）で Cancel()
            var cw = new CancellationTokenSource();
            WaitAllMixed(cw.Token).Forget();
            await UniTask.DelayFrame(2);
            cw.Cancel();
            await UniTask.Delay(800);
            _log += (_cw ? "cw resumed" : "cw") + ";";

            // WhenAny の、トークンつきの子のトークンだけ Cancel()（ほかの子が終わるのを待たずに止まる）
            var cy = new CancellationTokenSource();
            WaitAnyOne(cy.Token).Forget();
            await UniTask.Delay(100);
            cy.Cancel();
            await UniTask.Delay(800);
            _log += (_cy ? "cy resumed" : "cy") + ";";

            // 親の Cancel() で、つないだ子のトークンの待ち（同期と終わらない tween の WhenAll）も止まる
            var parent = new CancellationTokenSource();
            var child = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
            VRCTweenHandle f5 = Forever();
            WaitLinked(f5, child.Token).Forget();
            await UniTask.Delay(100);
            parent.Cancel();
            await UniTask.Delay(300);
            f5.Kill();
            _log += (!_cp && child.IsCancellationRequested ? "cp" : "cp failed") + ";";

            // Cancel() のあと、作り直したトークンで待つと、最後まで動く
            var cn = new CancellationTokenSource();
            cn.Cancel();
            cn = new CancellationTokenSource();
            value++;
            var (g5, q5) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(cn.Token), this.RequestSerializationAsync(cn.Token));
            _log += (IsTex(g5) && Synced(q5) ? "cn" : "cn failed") + ";";

            // CancelAfter の期限（5 秒）の前に Cancel() すると、期限を待たずに止まる
            var cb = new CancellationTokenSource();
            cb.CancelAfter(5000);
            WaitBoth(cb.Token).Forget();
            await UniTask.Delay(100);
            cb.Cancel();
            await UniTask.Delay(700);
            _log += (!_cb && cb.IsCancellationRequested ? "cb" : "cb failed") + ";";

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
