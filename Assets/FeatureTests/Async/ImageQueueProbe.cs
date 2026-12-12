using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Image;
using VRC.SDKBase;

namespace FeatureTests.Async
{
    // #308 の実機確認（手で確認）：画像の読み込みの ToUniTask(token) をキャンセルして Dispose した読み込みが、
    // VRChat の順番待ち（画像の読み込みは 5 秒に 1 つ）の枠を空けるかを、あとから頼んだ読み込み Y が終わるまでの時間で測る。
    // 押す（Interact）と 4 つを順に測る。ほかのパネルの読み込みと混ざらないよう、ワールドに入って 1 分ほど待ってから押す。
    // 各測定の前に 6 秒待って、順番待ちを空にする。結果はパネルと、ログ（[FeatureTests] #308 probe ...）に出る
    public class ImageQueueProbe : UdonSharpBehaviour
    {
        public Text display;
        // 読み込みごとに別の URL（同じ画像に ?308=番号 を付けたもの）。同じ URL はキャッシュですぐ返ることがあるため。1 回の測定で 8 つ使う
        public VRCUrl[] urls;

        private const string Header = "#308 image queue probe (manual)\nInteract to run (up to 3 times). Wait ~1 min after joining first.\n\n";

        private string _lines = "";
        private VRCImageDownloader _loader;
        private int _unloaded;
        private bool _running;
        private int _next;
        private int _pending;   // まだ終わっていない読み込みの数（Watch・WatchCancel で数える）

        public override void OnImageLoadError(IVRCImageDownload result)
        {
            if (result.State == VRCImageDownloadState.Unloaded)
                _unloaded++;
        }

        public override void Interact()
        {
            if (_running)
                return;
#if COMPILER_UDONSHARP
            Main().Forget();
#endif
        }

        private void Add(string s)
        {
            _lines += s + "\n";
            Debug.Log("[FeatureTests] #308 probe " + s);
            if (display != null)
                display.text = Header + _lines;
        }

        private IVRCImageDownload Load() => _loader.DownloadImage(urls[_next++], null, this, null);

        private float _t0;

        private string Since() => "+" + (Time.realtimeSinceStartup - _t0).ToString("F1") + "s";

        private string StateOf(IVRCImageDownload d) => d.State == VRCImageDownloadState.Complete ? "ok" : d.State + "/" + d.Error;

        // 終わったら（成功・失敗・Dispose のどれでも）、測り始めからの時間を出す
        private async UniTask Watch(IVRCImageDownload d, string label)
        {
            _pending++;
            await d.ToUniTask();
            _pending--;
            Add("  " + label + " done " + Since() + " (" + StateOf(d) + ")");
        }

        // トークンを渡して待ち、ms で止める（止まると Dispose される）
        private async UniTask WatchCancel(IVRCImageDownload d, string label, int ms)
        {
            _pending++;
            var cts = new CancellationTokenSource();
            cts.CancelAfter(ms);
            var (canceled, r) = await d.ToUniTask(cts.Token).SuppressCancellationThrow();
            _pending--;
            Add("  " + label + (canceled ? " canceled " : " done ") + Since() + " (" + StateOf(d) + ")");
        }

        // 前の測定で頼んだ読み込みが全部終わってから、6 秒待つ（5 秒の決まりは、最後に読み込みを始めた時刻から数えるので、
        // await している Y が終わっても、Forget した A がまだ順番待ちにいると、次の測定の始めに枠が空いていない）
        private async UniTask Idle()
        {
            if (_pending > 0)
            {
                Add("  (waiting for " + _pending + " download(s) of the previous step)");
                await UniTask.WaitUntil(() => _pending == 0);
            }
            Add("  (waiting 6 s to empty the queue)");
            await UniTask.Delay(6000);
        }

        private async UniTask Main()
        {
            if (_next + 8 > urls.Length)
            {
                Add("no unused URLs left (rejoin the world to run again)");
                return;
            }
            _running = true;
            _lines = "";
            Add("run with URLs " + _next + ".." + (_next + 7));
            _unloaded = 0;
            _pending = 0;
            if (_loader != null)
                _loader.Dispose();
            _loader = new VRCImageDownloader();

            // 1. Y だけ：順番待ちのないときの時間（ネットの時間）
            await Idle();
            Add("1 single: Y");
            _t0 = Time.realtimeSinceStartup;
            await Watch(Load(), "Y");

            // 2. A（止めない）→ Y：Y が A の 5 秒あとになるか（5 秒の決まりの確かめ）
            await Idle();
            Add("2 queued: A, Y  expect: A and Y finish about 5 s apart (one slot each)");
            _t0 = Time.realtimeSinceStartup;
            Watch(Load(), "A").Forget();
            await Watch(Load(), "Y");

            // 3. A（止めない）→ B（0.2 秒でキャンセル。順番待ちの中で Dispose）→ Y
            await Idle();
            Add("3 cancel queued: A, B (cancel 0.2s), Y  -> A and Y about 5 s apart: B's slot was freed / about 10 s apart: B still used a slot");
            _t0 = Time.realtimeSinceStartup;
            Watch(Load(), "A").Forget();
            WatchCancel(Load(), "B", 200).Forget();
            await Watch(Load(), "Y");

            // 4. A だけを頼み、次のフレームで止める（枠を取って読み込み中のところで Dispose）→ 0.3 秒後に Y を頼む。
            // A と Y を同時に頼むと、Y が先に枠を取ることがある（実機でもそうなった）ので、A を止めてから Y を頼む。
            // 実機では読み込みが 0.1 秒ほどで終わるので、0.2 秒では止める前に終わってしまう。トークンは毎フレーム見るので、1 ms なら次のフレームで止まる
            await Idle();
            Add("4 cancel loading: A (cancel next frame), then Y at 0.3s  -> Y soon: A's slot was freed / Y about 5 s: the 5 s rule still counted A (A 'done' = finished before the cancel, run again)");
            _t0 = Time.realtimeSinceStartup;
            WatchCancel(Load(), "A", 1).Forget();
            await UniTask.Delay(300);
            Add("  Y requested " + Since());
            await Watch(Load(), "Y");

            await UniTask.Delay(6000);
            Add("OnImageLoadError with State Unloaded: " + _unloaded + "  expect: 2 (B, and A when it was canceled)");
            Add("done");
            _running = false;
        }
    }
}
