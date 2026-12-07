using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace FeatureTests.Async
{
    // #294 のパネル：await this.RequestSerializationAsync() で、同期が終わる（OnPostSerialization）のを待つ。
    // ClientSim は OnPostSerialization を呼ばないので、エディタの FeatureTests/Editor/SerializationSim（Play のときだけ）が、
    // RequestSerialization の次のフレームに OnPreSerialization・OnPostSerialization を呼ぶ（VRChat と同じく、同じフレームの頼みは 1 回にまとめる）。
    // 同期の結果が返ること、何回か頼んだものが 1 回の同期で一緒に再開すること、続けて待つと次の同期を待つこと、
    // WhenAll・WhenAny・UniTask のフィールドに並べられること、自分で書いた OnPreSerialization・OnPostSerialization も動くことを見る
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class SerializationRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // sok：同期の結果（success = true）が返った。f：1 フレーム以上あとに再開した。pre1：自分の OnPreSerialization が 1 回呼ばれた。
        // wa1：WhenAll に 2 つ並べて、1 回の同期で両方が再開した。wy0：WhenAny（1 つは UniTask のフィールド）も 1 回の同期で、先のものが終わった。
        // seq2：続けて 2 回待つと、2 回の同期を待った。u5：自分の OnPostSerialization が、同期の数（5 回）だけ呼ばれた
        private const string Expected = "sok;f;pre1;wa1;wy0;seq2;u5;";
        // オーナーでないクライアント（#302）：同期は起きないので、待たずに（同じフレームで）既定の結果（success = false・byteCount = 0）が返る。
        // WhenAll・WhenAny もすぐ終わり、自分の OnPreSerialization・OnPostSerialization は呼ばれない
        private const string ExpectedNotOwner = "ndef;nsame;nwa;nwy0;nu0;";
        private const string Name = "#294 RequestSerializationAsync";

        public Text display;

        [UdonSynced] public int value;

        private string _log = "";
        private int _pre;
        private int _post;
        private UniTask<SerializationResult> _t;

        public override void OnPreSerialization() { _pre++; }

        public override void OnPostSerialization(SerializationResult result) { _post++; }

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
            _pre = 0;
            _post = 0;
            resultReady = false;
            // Start の中の RequestSerialization は、VRChat では遅れて参加した人に届かないことがあるので、1 フレーム待ってから
            await UniTask.Yield();
            if (!Networking.IsOwner(gameObject))
            {
                await NotOwner();
                return;
            }

            int f0 = Time.frameCount;
            value++;
            var r = await this.RequestSerializationAsync();
            _log += "s" + (r.success ? "ok" : "ng") + ";";
            _log += (Time.frameCount > f0 ? "f" : "same frame") + ";";
            // 待っているものは OnPostSerialization の先頭で再開し、自分の OnPostSerialization（_post++）はそのあとに動くので、数えるのは 1 フレームあと
            await UniTask.Yield();
            _log += "pre" + _pre + ";";

            int p0 = _post;
            value++;
            var (a, b) = await UniTask.WhenAll(this.RequestSerializationAsync(), this.RequestSerializationAsync());
            await UniTask.Yield();
            _log += (a.success && b.success ? "wa" + (_post - p0) : "wa failed") + ";";

            value++;
            _t = this.RequestSerializationAsync();
            var (i, c, d) = await UniTask.WhenAny(this.RequestSerializationAsync(), _t);
            _log += "wy" + i + ";";

            int p1 = _post;
            value++;
            await this.RequestSerializationAsync();
            value++;
            await this.RequestSerializationAsync();
            await UniTask.Yield();
            _log += "seq" + (_post - p1) + ";";

            _log += "u" + _post + ";";
            Report();
        }

        private async UniTask NotOwner()
        {
            int f0 = Time.frameCount;
            value++;
            var r = await this.RequestSerializationAsync();
            _log += (!r.success && r.byteCount == 0 ? "ndef" : "ndef failed " + r.success + r.byteCount) + ";";
            _log += (Time.frameCount == f0 ? "nsame" : "nsame failed " + (Time.frameCount - f0)) + ";";
            var (a, b) = await UniTask.WhenAll(this.RequestSerializationAsync(), this.RequestSerializationAsync());
            _log += (!a.success && !b.success ? "nwa" : "nwa failed") + ";";
            _t = this.RequestSerializationAsync();
            var (i, c, d) = await UniTask.WhenAny(this.RequestSerializationAsync(), _t);
            _log += "nwy" + i + ";";
            await UniTask.DelayFrame(3);
            _log += "nu" + (_pre + _post) + ";";
            Report(ExpectedNotOwner);
        }

        private void Report() => Report(Expected);

        private void Report(string expected)
        {
            bool ok = _log == expected;
            string text = Name + "\n" + (ok ? "RESULT: OK" : "RESULT: NG") + "\n\n";
            string[] e = expected.Split(';');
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
