using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Rendering;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #301 のパネル：#290 の待ち（文字列・画像・GPU・tween・同期・トークンつき・WhenAll）を待っている途中で、待っているビヘイビアの GameObject を
    // 非アクティブにする・ビヘイビアを無効にする・GameObject を破棄するとどうなるかを見る。待つのは、子の WaitWorker を Instantiate で写したもの。
    // 決まり（unitask.md）：非アクティブにすると止まり、あとで完了しても再開しない（もう一度アクティブにして待ち直すと、最後まで動く）。無効にしても止まらない。
    // 同期は、エディタの Play のときだけ SerializationSim が呼ぶ（Instantiate したものは VRChat では同期しないので、実機（#302）では同期の行は見られない）。
    // 画像・文字列は、#292・#293 と同じく、このリポジトリのファイルを読む（ネットが要る。読み込みは 5 秒に 1 回なので、全部で 1 分ほどかかる）
    public class LifecycleWaitRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // i0〜i6：種類 0〜6 を待っている途中で非アクティブにすると、完了が来ても続かない。もう一度アクティブにしても続かず、待ち直すと最後まで動く。
        // d0〜d6：種類 0〜6 を待っている途中でビヘイビアを無効にしても、完了で続く。
        // rs・rg：文字列・GPU を待っている途中で非アクティブにしてすぐアクティブに戻し、長い tween（300 秒）を待ち始める。古い待ちの完了が来ても、
        //         新しい待ち（同じコルーチンの枠を使い回しうる）は続かない。
        // x：文字列・画像・GPU・tween・destroyCancellationToken を渡した文字列を待っている途中で破棄しても、このビヘイビアの読み込み・GPU の待ちは続く
        // 同期の種類（4〜6）は、エディタ（SerializationSim）だけで見る。Instantiate したものは、VRChat では同期しない（#302）
#if UNITY_EDITOR
        private const string Expected = "i0;i1;i2;i3;i4;i5;i6;d0;d1;d2;d3;d4;d5;d6;rs;rg;x;";
        private const int Kinds = 7;
#else
        private const string Expected = "i0;i1;i2;i3;d0;d1;d2;d3;rs;rg;x;";
        private const int Kinds = 4;
#endif
        private const string Name = "#301 inactive / disabled / destroy";

        public Text display;
        public WaitWorker worker;
        public Texture tex;
        public VRCUrl license;

        private string _log = "";
        private WaitWorker[] _made = new WaitWorker[0];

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

        // Udon の Instantiate は、実行中に変えた変数をコピーに写さないので、target はコピーに入れる
        private WaitWorker Make()
        {
            GameObject go = Instantiate(worker.gameObject);
            go.SetActive(true);
            WaitWorker w = go.GetComponent<WaitWorker>();
            w.target = gameObject;
            var grown = new WaitWorker[_made.Length + 1];
            for (int i = 0; i < _made.Length; i++)
                grown[i] = _made[i];
            grown[_made.Length] = w;
            _made = grown;
            return w;
        }

        private static string State(WaitWorker w) => w == null ? "null" : w.started + "/" + w.resumed + "/" + w.events + "/" + w.disables;

        private bool AllResumed(WaitWorker[] ws)
        {
            for (int i = 0; i < ws.Length; i++)
                if (ws[i].resumed == 0)
                    return false;
            return true;
        }

        private async UniTask Main()
        {
            _log = "";
            resultReady = false;
            for (int i = 0; i < _made.Length; i++)
                if (_made[i] != null)
                    Destroy(_made[i].gameObject);
            _made = new WaitWorker[0];
            worker.gameObject.SetActive(false);
            await UniTask.Yield();

            var inactive = new WaitWorker[Kinds];
            var disabled = new WaitWorker[Kinds];
            for (int k = 0; k < Kinds; k++)
            {
                inactive[k] = Make();
                disabled[k] = Make();
            }
            WaitWorker rs = Make();
            WaitWorker rg = Make();
            // 同期（4）は破棄しない：ClientSim は、RequestSerialization したビヘイビアを一覧に持ち、あとで破棄されたものに触れて例外になる
            // （ClientSimPersistenceEventSending。その送る処理が止まり、ほかのパネルに響く）
            int[] destroyKinds = { 0, 1, 2, 3, 7 };
            var doomed = new WaitWorker[destroyKinds.Length];
            for (int i = 0; i < doomed.Length; i++)
                doomed[i] = Make();
            // Udon の Start（_hasDoneStart）は、UdonManager の Update の登録の都合で、作った 2 フレームあとに動く。それより前は OnDisable のイベントが
            // 捨てられる（UdonBehaviour.RunEventAdvanced の canRunBeforeStart）ので、非アクティブにしても止まらない。Start が済むまで待つ
            await UniTask.DelayFrame(3);

            for (int k = 0; k < Kinds; k++)
            {
                inactive[k].Begin(k);
                inactive[k].gameObject.SetActive(false);
                disabled[k].Begin(k);
                disabled[k].enabled = false;
            }
            rs.Begin(0);
            rs.gameObject.SetActive(false);
            rs.gameObject.SetActive(true);
            rs.Begin(8);
            rg.Begin(2);
            rg.gameObject.SetActive(false);
            rg.gameObject.SetActive(true);
            rg.Begin(8);
            for (int i = 0; i < doomed.Length; i++)
            {
                doomed[i].Begin(destroyKinds[i]);
                Destroy(doomed[i].gameObject);
            }

            // 無効にしたものが全部続き、使い回しの古い待ちの完了が来るまで（読み込みは順番待ちなので長め）
            float until = Time.realtimeSinceStartup + 70f;
            while (Time.realtimeSinceStartup < until && !(AllResumed(disabled) && rs.events > 0 && rg.events > 0))
                await UniTask.Delay(200);
            // 非アクティブにしたものの読み込み（順番待ちで同じころに終わる）の分も待つ
            await UniTask.Delay(6000);

            // 非アクティブ：止まったまま。もう一度アクティブにしても続かず、待ち直すと最後まで動く
            var still = new bool[Kinds];
            for (int k = 0; k < Kinds; k++)
            {
                still[k] = inactive[k].resumed == 0;
                inactive[k].gameObject.SetActive(true);
            }
            await UniTask.DelayFrame(3);
            for (int k = 0; k < Kinds; k++)
            {
                still[k] = still[k] && inactive[k].resumed == 0;
                inactive[k].Begin(k);
            }
            until = Time.realtimeSinceStartup + 40f;
            while (Time.realtimeSinceStartup < until && !AllResumed(inactive))
                await UniTask.Delay(200);
            for (int k = 0; k < Kinds; k++)
                _log += (still[k] && inactive[k].resumed == 1 ? "i" + k : "i" + k + " failed " + still[k] + " " + State(inactive[k])) + ";";

            for (int k = 0; k < Kinds; k++)
            {
                _log += (disabled[k].resumed == 1 ? "d" + k : "d" + k + " failed " + State(disabled[k])) + ";";
                disabled[k].enabled = true;
            }

            _log += (rs.events > 0 && rs.resumed == 0 ? "rs" : "rs failed " + State(rs)) + ";";
            _log += (rg.events > 0 && rg.resumed == 0 ? "rg" : "rg failed " + State(rg)) + ";";

            // 破棄したものの読み込みのあとでも、このビヘイビアの待ちは続く
            var s = await this.LoadStringAsync(license);
            var g = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            bool destroyed = true;
            for (int i = 0; i < doomed.Length; i++)
                destroyed = destroyed && doomed[i] == null;
            _log += (s.Result != null && s.Result.StartsWith("MIT License") && g != null && g.done && destroyed ? "x" : "x failed " + (s.Result != null) + (g != null && g.done) + destroyed) + ";";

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
