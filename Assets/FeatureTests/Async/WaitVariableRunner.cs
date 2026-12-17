using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;

namespace FeatureTests.Async
{
    // #312 のパネル：UniTask の変数・フィールドに、UniTask.Delay・DelayFrame・NextFrame・WaitUntil・WaitWhile を入れる。
    // 入れたときに待ちが始まり、await・WhenAll・WhenAny で待てる（本物の UniTask と同じく、await するまでのあいだも進む）
    public class WaitVariableRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // dv3：var t = DelayFrame(3) のあと 1 フレーム待ってから await t しても、入れたときから数えて 3 フレーム。
        // wu：WaitUntil を入れてから await するまでに、条件が 1 フレームだけ成り立っても見逃さない。
        // cap：ローカル変数を使う WaitUntil の条件（k を毎フレーム増やす）。fld：同期のメソッドでフィールドに入れた Delay(200) を、あとで await する。
        // mix：同じ変数に、async の呼び出しと NextFrame を順に入れる。tok：止まったトークンを渡した Delay を入れた変数を await すると、そこで止まる。
        // wa：変数に入れた Delay(300) と DelayFrame(1) を WhenAll で待つ。ww：WaitWhile は、条件が外れたら終わる。fg：入れた待ちの Forget()
        private const string Expected = "dv3;wu;cap;fld;mix;tok;wa;ww;fg;";
        private const string Name = "#312 waits in UniTask variables";

        public Text display;

        private string _log = "";
        private bool _flag, _busy, _after;
        private UniTask _field;
        private float _fieldStart;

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

        // 2 フレーム後に 1 フレームだけ _flag を立てる
        private async UniTask Pulse()
        {
            await UniTask.DelayFrame(2);
            _flag = true;
            await UniTask.DelayFrame(1);
            _flag = false;
        }

        private async UniTask Busy(int n)
        {
            _busy = true;
            await UniTask.DelayFrame(n);
            _busy = false;
        }

        private void BeginField()
        {
            _fieldStart = Time.time;
            _field = UniTask.Delay(200);
        }

        private async UniTask Cancelled(CancellationToken token)
        {
            var d = UniTask.Delay(5000, cancellationToken: token);
            await d;
            _after = true;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            _after = false;
            _flag = false;
            await UniTask.Yield();

            int f0 = Time.frameCount;
            var t = UniTask.DelayFrame(3);
            await UniTask.DelayFrame(1);
            await t;
            _log += "dv" + (Time.frameCount - f0) + ";";

            var u = UniTask.WaitUntil(() => _flag);
            Pulse();
            await UniTask.DelayFrame(6);
            int w = await UniTask.WhenAny(u, UniTask.Delay(1000));
            _log += (w == 0 ? "wu" : "wu failed " + w) + ";";

            int k = 0;
            var c = UniTask.WaitUntil(() => k > 2);
            for (int i = 0; i < 10; i++)
            {
                k++;
                await UniTask.NextFrame();
            }
            int cw = await UniTask.WhenAny(c, UniTask.Delay(1000));
            _log += (cw == 0 ? "cap" : "cap failed " + cw) + ";";

            BeginField();
            await _field;
            float spent = Time.time - _fieldStart;
            _log += (spent >= 0.2f && spent < 1f ? "fld" : "fld failed " + spent) + ";";

            f0 = Time.frameCount;
            UniTask x = Frames(2);
            await x;
            x = UniTask.NextFrame();
            await x;
            _log += (Time.frameCount - f0 == 3 ? "mix" : "mix failed " + (Time.frameCount - f0)) + ";";

            var cts = new CancellationTokenSource();
            cts.CancelAfter(200);
            float t0 = Time.realtimeSinceStartup;
            bool cancelled = await Cancelled(cts.Token).SuppressCancellationThrow();
            spent = Time.realtimeSinceStartup - t0;
            _log += (cancelled && !_after && spent < 2f ? "tok" : "tok failed " + cancelled + _after + " " + spent) + ";";

            t0 = Time.time;
            var a = UniTask.Delay(300);
            var b = UniTask.DelayFrame(1);
            await UniTask.WhenAll(a, b);
            spent = Time.time - t0;
            _log += (spent >= 0.3f && spent < 1f ? "wa" : "wa failed " + spent) + ";";

            Busy(3);
            f0 = Time.frameCount;
            var ww = UniTask.WaitWhile(() => _busy);
            await ww;
            int wf = Time.frameCount - f0;
            _log += (wf >= 3 && wf <= 4 ? "ww" : "ww failed " + wf) + ";";

            var fg = UniTask.DelayFrame(1);
            fg.Forget();
            _log += "fg;";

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
