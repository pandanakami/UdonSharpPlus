using System.Threading;
using UdonSharp;
using VRC.SDK3.Components;
using VRC.SDK3.Image;
using VRC.SDK3.Rendering;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;

// UniTask の拡張メソッド（AsyncGPUReadbackRequest.ToUniTask() など）と同じく、using Cysharp.Threading.Tasks; だけで使えるように、UniTask の名前空間に置く
namespace Cysharp.Threading.Tasks
{
    /// <summary>
    /// UdonSharp Plus が UdonSharpBehaviour の async メソッドの中で書き換える ToUniTask()（#295）。
    /// Udon では、await X.ToUniTask(); は X の完了のイベントで続きを動かすコードに書き換わるので、ここの中身は動かない。
    /// ここの中身は、普通の C# で動くとき（エディタの Play で動く UdonSharpBehaviour の C# の側など）のためのもので、完了まで毎フレーム確かめて待つ。
    /// cancellationToken（#296）を渡すと、Udon では、終わったか・止まったかを毎フレーム確かめる待ちになり、止まったら続きは動かない（止まらないトークンは渡さないのと同じ）
    /// </summary>
    public static class UdonSharpPlusUniTaskExtensions
    {
        /// <summary>
        /// GPU の読み出しが終わるまで待ち、同じ要求を返す（#291）。失敗は hasError で分かる（例外にはならない）。
        /// 完了の知らせ（OnAsyncGpuReadbackComplete）を受けるビヘイビアには、await を書いたビヘイビア（this）を渡す
        /// </summary>
        public static async UniTask<VRCAsyncGPUReadbackRequest> ToUniTask(this VRCAsyncGPUReadbackRequest request, CancellationToken cancellationToken = default)
        {
            if (request != null && !request.done)
                await UniTask.WaitUntil(() => request.done, cancellationToken: cancellationToken);
            return request;
        }

        /// <summary>
        /// 画像の読み込みが終わる（成功・失敗・Dispose）まで待ち、同じものを返す（#292）。成功は State == Complete、失敗は Error で分かる（例外にはならない）。
        /// 完了の知らせ（OnImageLoadSuccess・OnImageLoadError）を受けるビヘイビアには、await を書いたビヘイビア（this）を渡す
        /// </summary>
        public static async UniTask<IVRCImageDownload> ToUniTask(this IVRCImageDownload download, CancellationToken cancellationToken = default)
        {
            while (download != null && download.State == VRCImageDownloadState.Pending && download.Error == VRCImageDownloadError.Unknown)
                await UniTask.Yield(cancellationToken);
            return download;
        }

        /// <summary>
        /// 文字列を読み込み（VRCStringDownloader.LoadUrl(url, self)）、終わる（成功・失敗）まで待って、結果を返す（#293）。成功は Result・ResultBytes、
        /// 失敗は Error・ErrorCode で分かる（例外にはならない）。self は await を書いたビヘイビア（this）。
        /// Udon では、完了のイベント（OnStringLoadSuccess・OnStringLoadError）で続きを動かすコードに書き換わる。普通の C# では完了のイベントが届かないので、終わらない
        /// </summary>
        public static async UniTask<IVRCStringDownload> LoadStringAsync(this UdonSharpBehaviour self, VRCUrl url, CancellationToken cancellationToken = default)
        {
            await UniTask.Never(cancellationToken);
            return null;
        }

        /// <summary>
        /// 同期を頼み（self.RequestSerialization()）、同期が終わる（OnPostSerialization が届く）まで待って、結果を返す（#294）。
        /// 同じフレームに何回か頼んだものは 1 回の同期にまとまり、一緒に再開する。オーナーでなければ同期は起きないので、待たずに success = false の結果を返す。
        /// self は await を書いたビヘイビア（this）で、同期の方式が Manual のクラスだけで使える。
        /// Udon では、OnPostSerialization で続きを動かすコードに書き換わる。普通の C# では完了のイベントが届かないので、終わらない
        /// </summary>
        public static async UniTask<VRC.Udon.Common.SerializationResult> RequestSerializationAsync(this UdonSharpBehaviour self, CancellationToken cancellationToken = default)
        {
            await UniTask.Never(cancellationToken);
            return default;
        }

        /// <summary>
        /// tween が終わる（完了・Kill）まで待つ（#232）。無限ループ（SetLoops(-1)）の tween は終わらないので、待ちも終わらない。
        /// Udon では、毎フレームは確かめず、終わるはずの時刻に確かめる。OnComplete には触らないので、自分で付けた OnComplete もそのまま届く
        /// </summary>
        public static async UniTask ToUniTask(this VRCTweenHandle handle, CancellationToken cancellationToken = default)
        {
            while (handle.IsActive)
                await UniTask.Yield(cancellationToken);
        }
    }
}
