using VRC.SDK3.Rendering;

// UniTask の拡張メソッド（AsyncGPUReadbackRequest.ToUniTask() など）と同じく、using Cysharp.Threading.Tasks; だけで使えるように、UniTask の名前空間に置く
namespace Cysharp.Threading.Tasks
{
    /// <summary>
    /// UdonSharp Plus が UdonSharpBehaviour の async メソッドの中で書き換える ToUniTask()（#295）。
    /// Udon では、await X.ToUniTask(); は X の完了のイベントで続きを動かすコードに書き換わるので、ここの中身は動かない。
    /// ここの中身は、普通の C# で動くとき（エディタの Play で動く UdonSharpBehaviour の C# の側など）のためのもので、完了まで毎フレーム確かめて待つ
    /// </summary>
    public static class UdonSharpPlusUniTaskExtensions
    {
        /// <summary>
        /// GPU の読み出しが終わるまで待ち、同じ要求を返す（#291）。失敗は hasError で分かる（例外にはならない）。
        /// 完了の知らせ（OnAsyncGpuReadbackComplete）を受けるビヘイビアには、await を書いたビヘイビア（this）を渡す
        /// </summary>
        public static async UniTask<VRCAsyncGPUReadbackRequest> ToUniTask(this VRCAsyncGPUReadbackRequest request)
        {
            if (request != null && !request.done)
                await UniTask.WaitUntil(() => request.done);
            return request;
        }
    }
}
