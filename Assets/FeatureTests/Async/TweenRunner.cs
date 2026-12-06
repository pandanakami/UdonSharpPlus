using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Components;

namespace FeatureTests.Async
{
    // #232 のパネル：await h.ToUniTask() で VRCTween の終わりを待つ。毎フレームは確かめず、終わるはずの時刻に確かめる。
    // 終わったあとに再開すること、自分で付けた OnComplete もそのまま届くこと、このクラスの中の Kill・Complete・KillAllTweens で
    // 終わるはずの時刻を待たずに再開すること、遅れ・一時停止・ループのぶんも待つこと、WhenAll・WhenAny・変数・フィールドに入れられることを見る
    public class TweenRunner : UdonSharpBehaviour
    {
        // #106: 結果。FeatureTestResults（エディタ）が GetProgramVariable で読み、全パネルの結果をまとめる
        [HideInInspector] public bool resultReady;
        [HideInInspector] public bool resultOk;
        [HideInInspector] public string resultName = "";
        [HideInInspector] public string resultText = "";

        // e：0.2 秒の tween のあとに再開し、そのとき IsActive が false。
        // oc：自分で付けた OnComplete が届き、再開はそのフレームか 1 フレームあと（OnComplete が上書きされていない）。
        // k1：Kill して 1 フレームあとに再開した（5 秒の tween の終わりを待たない）。c1：Complete() して 1 フレームあとに再開した。
        // ka1：x.KillAllTweens() して 1 フレームあとに再開した。d0：もう終わった tween は待たずに同じフレームで続く。
        // sd：SetDelay(0.3) の 0.2 秒は 0.5 秒以上待った。p：一時停止（0.4 秒）のぶんも待った。lp：0.1 秒 × 3 回のループは 0.3 秒以上待った。
        // ab2：同じ tween を 2 つの async メソッドで同時に待ち、両方再開した。
        // wa：WhenAll に 2 つ（0.1・0.3 秒）を並べ、長いほうのあとに再開した。wy1：WhenAny に並べ、短いほう（1 番目）で再開した。
        // v：UniTask の変数に入れて await した。fd：UniTask のフィールドに入れて await した
        private const string Expected = "e;oc;k1;c1;ka1;d0;sd;p;lp;ab2;wa;wy1;v;fd;";
        private const string Name = "#232 ToUniTask (VRCTween)";

        public Text display;
        public GameObject[] targets;

        private string _log = "";
        private UniTask _tf;
        private VRCTweenHandle _h;
        private int _completeFrame;
        private int _both;

        public void TweenDone() { _completeFrame = Time.frameCount; }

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

        private VRCTweenHandle Make(int i, float seconds) =>
            VRCTween.TweenPosition(targets[i], targets[i].transform.position, seconds, VRCTweenEase.Linear);

        private async UniTask Main()
        {
            _log = "";
            _both = 0;
            resultReady = false;
            await UniTask.Yield();

            VRCTweenHandle h = Make(0, 0.2f);
            await h.ToUniTask();
            _log += (h.IsActive ? "e?" : "e") + ";";

            _completeFrame = -1;
            h = Make(0, 0.2f).OnComplete(this, nameof(TweenDone));
            await h.ToUniTask();
            int late = Time.frameCount - _completeFrame;
            Debug.Log("[FeatureTests] #232 resumed " + late + " frame(s) after OnComplete");
            _log += (_completeFrame > 0 && late >= 0 && late <= 1 ? "oc" : "oc?" + late) + ";";

            _h = Make(0, 5f);
            StopSoon(0);
            await _h.ToUniTask();
            _log += "k" + (Time.frameCount - _completeFrame) + ";";

            _h = Make(0, 5f);
            StopSoon(1);
            await _h.ToUniTask();
            _log += "c" + (Time.frameCount - _completeFrame) + ";";

            h = Make(2, 5f);
            StopSoon(2);
            await h.ToUniTask();
            _log += "ka" + (Time.frameCount - _completeFrame) + ";";

            int f0 = Time.frameCount;
            await h.ToUniTask();
            _log += "d" + (Time.frameCount - f0) + ";";

            float t0 = Time.time;
            await Make(0, 0.2f).SetDelay(0.3f).ToUniTask();
            _log += (Time.time - t0 >= 0.48f ? "sd" : "sd?" + (Time.time - t0)) + ";";

            t0 = Time.time;
            _h = Make(0, 0.3f).Pause();
            ResumeLater();
            await _h.ToUniTask();
            _log += (Time.time - t0 >= 0.68f ? "p" : "p?" + (Time.time - t0)) + ";";

            t0 = Time.time;
            await Make(0, 0.1f).SetLoops(3, VRCTweenLoopType.Restart).ToUniTask();
            _log += (Time.time - t0 >= 0.28f ? "lp" : "lp?" + (Time.time - t0)) + ";";

            _h = Make(0, 0.2f);
            A();
            B();
            await UniTask.WaitUntil(() => _both == 2);
            _log += "ab" + _both + ";";

            t0 = Time.time;
            await UniTask.WhenAll(Make(0, 0.1f).ToUniTask(), Make(1, 0.3f).ToUniTask());
            _log += (Time.time - t0 >= 0.28f ? "wa" : "wa?" + (Time.time - t0)) + ";";

            VRCTweenHandle slow = Make(1, 1f);
            int wi = await UniTask.WhenAny(Make(0, 0.1f).ToUniTask(), slow.ToUniTask());
            slow.Kill();
            _log += "wy" + (wi + 1) + ";";

            UniTask tv = Make(0, 0.1f).ToUniTask();
            await tv;
            _log += "v;";

            _tf = Make(0, 0.1f).ToUniTask();
            await _tf;
            _log += "fd;";

            Report();
        }

        // 2 フレームあとに、このクラスの中で tween を止める（0：Kill、1：Complete、2：KillAllTweens）
        private async UniTask StopSoon(int how)
        {
            await UniTask.DelayFrame(2);
            _completeFrame = Time.frameCount;
            if (how == 0)
                _h.Kill();
            else if (how == 1)
                _h.Complete();
            else
                targets[2].KillAllTweens();
        }

        private async UniTask ResumeLater()
        {
            await UniTask.Delay(400);
            _h.Play();
        }

        private async UniTask A()
        {
            await _h.ToUniTask();
            _both++;
        }

        private async UniTask B()
        {
            await _h.ToUniTask();
            _both++;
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
