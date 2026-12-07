using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDK3.Image;
using VRC.SDK3.Rendering;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace FeatureTests.Async
{
    // #301 のパネル（LifecycleWaitRunner）の働き手。LifecycleWaitRunner がこの GameObject を Instantiate で写し、Begin(種類) で #290 の待ちを始めて、
    // 待っている途中で非アクティブ・無効・破棄にする。started・resumed・events は、LifecycleWaitRunner が読む
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class WaitWorker : UdonSharpBehaviour
    {
        // SerializationSim が読む：true の間に頼んだ同期は、完了が来ない
        [HideInInspector] public bool holdSync;

        public Texture tex;
        public VRCUrl image;
        public VRCUrl license;
        [HideInInspector] public GameObject target;

        // 待ちを始めた回数・続きが動いた回数・完了のイベント（自分で書いたもの）が来た回数
        [HideInInspector] public int started;
        [HideInInspector] public int resumed;
        [HideInInspector] public int events;
        // OnDisable が呼ばれた回数（診断）
        [HideInInspector] public int disables;

        [UdonSynced] public int value;

        private VRCImageDownloader _loader;

        private void OnDisable() { disables++; }

        public override void OnStringLoadSuccess(IVRCStringDownload result) { events++; }
        public override void OnImageLoadSuccess(IVRCImageDownload result) { events++; }
        public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request) { events++; }
        public override void OnPostSerialization(SerializationResult result) { events++; }

        // 種類：0 文字列・1 画像・2 GPU・3 tween（0.5 秒）・4 同期・5 トークンつきの同期（毎フレーム見る待ち）・6 WhenAll（GPU と同期）・
        // 7 destroyCancellationToken を渡した文字列・8 完了が来ない同期（holdSync）
        public void Begin(int kind)
        {
            Run(kind).Forget();
        }

        private async UniTask Run(int kind)
        {
            started++;
            if (kind == 0)
            {
                await this.LoadUrlAsync(license);
            }
            else if (kind == 1)
            {
                if (_loader == null)
                    _loader = new VRCImageDownloader();
                await _loader.DownloadImage(image, null, this, null).ToUniTask();
            }
            else if (kind == 2)
            {
                await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            }
            else if (kind == 3)
            {
                await VRCTween.TweenPosition(target, target.transform.position, 0.5f, VRCTweenEase.Linear).ToUniTask();
            }
            else if (kind == 4)
            {
                value++;
                await this.RequestSerializationAsync();
            }
            else if (kind == 5)
            {
                var cts = new CancellationTokenSource();
                value++;
                await this.RequestSerializationAsync(cts.Token);
            }
            else if (kind == 6)
            {
                value++;
                await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), this.RequestSerializationAsync());
            }
            else if (kind == 7)
            {
                await this.LoadUrlAsync(license, destroyCancellationToken);
            }
            else
            {
                holdSync = true;
                value++;
                await this.RequestSerializationAsync();
            }
            resumed++;
        }
    }
}
