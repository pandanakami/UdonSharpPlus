using System.Linq;
using Microsoft.CodeAnalysis;

namespace UdonSharpPlus
{
    /// <summary>
    /// 完了がイベントで届く Udon の非同期の機能を、await X.ToUniTask() で待つ（#295。#290 の子）。
    ///
    ///   AsyncLowering（async の段）：
    ///     var r = await req.ToUniTask();
    ///       → T __xw0 = req; if (待つ条件) yield return __co_wx(__xw0, "種類"); var r = __xw0;
    ///   CoroutineLowering（コルーチンの段）：
    ///     yield return __co_wx(x, "種類") → __co_wx(__s, x);（そのコルーチンを止め、待っている一覧に（x, 番号）を入れる。次のフレームの予約はしない）
    ///     種類の完了のイベント（OnAsyncGpuReadbackComplete など）の先頭で __co_xres(引数) を呼び、同じ x を待っているコルーチンを再開する。
    ///     ユーザーがそのイベントを書いていればその先頭に足し、組の基底（状態の表を置くクラス）が書いていなければ、基底に生成する
    ///
    /// 宣言（ToUniTask の拡張メソッド）は、Runtime のアセンブリ（UdonSharpPlus.Runtime）の Cysharp.Threading.Tasks.UdonSharpPlusUniTaskExtensions。
    /// 中身は Udon では動かず、型の名前で見分ける（UniTask と同じく、Editor のアセンブリは Runtime のアセンブリを参照しない）
    /// </summary>
    internal static class ExternalWaits
    {
        public const string ExtensionsName = "Cysharp.Threading.Tasks.UdonSharpPlusUniTaskExtensions";

        /// <summary>待つものの種類</summary>
        public sealed class Kind
        {
            /// <summary>__co_wx の 2 つめの引数に書く名前（コルーチンの段が、どのイベントを足すかを知るため）</summary>
            public string Key;
            /// <summary>ToUniTask の this の型（完全な名前）</summary>
            public string Receiver;
            /// <summary>完了の知らせのイベント（UdonSharpBehaviour の virtual。引数は 1 つで、待っているものと同じオブジェクト）</summary>
            public string[] Events;
            /// <summary>イベントの引数の型（global:: つき）と名前（UdonSharpBehaviour の宣言と同じ名前）</summary>
            public string ParameterType;
            public string ParameterName;
            /// <summary>まだ終わっていない（待つ）条件。{0} は待つものの変数。null・もう終わったものは待たずに続ける（イベントはもう来ないため）</summary>
            public string Pending;
            /// <summary>完了の知らせを受けるビヘイビアを渡す引数の名前（作る関数の、IUdonEventReceiver の引数）と、作る関数の型・名前</summary>
            public string FactoryType;
            public string FactoryMethod;
            public string ReceiverParameter;
            /// <summary>ToUniTask が値（待つものそのもの）を返すか。false は値を返さない UniTask（VRCTween。#232）</summary>
            public bool HasValue = true;
            /// <summary>
            /// 完了のイベントではなく、終わるはずの時刻に確かめて待つ（VRCTween。#232）。コルーチンの段は __co_wx を __co_wt にする。
            /// VRCTween の OnComplete は 1 つのハンドルに 1 つしか付けられず（利用者のものと上書きし合う）、引数がなくどのハンドルが終わったか分からず、
            /// Kill では届かないため、イベントは使わない
            /// </summary>
            public bool Timed;
        }

        public static readonly Kind[] Kinds =
        {
            new Kind
            {
                Key = "gpu",
                Receiver = "VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest",
                Events = new[] { "OnAsyncGpuReadbackComplete" },
                ParameterType = "global::VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest",
                ParameterName = "request",
                Pending = "{0} != null && !{0}.done",
                FactoryType = "VRC.SDK3.Rendering.VRCAsyncGPUReadback",
                FactoryMethod = "Request",
                ReceiverParameter = "udonBehaviour",
            },
            // 画像の読み込み（#292）。完了のイベントには、DownloadImage が返したものと同じオブジェクトが届く。
            // 失敗したときは State が Pending のまま Error が変わり、Dispose したときは State が Unloaded になって、次のフレームに OnImageLoadError が届く
            new Kind
            {
                Key = "image",
                Receiver = "VRC.SDK3.Image.IVRCImageDownload",
                Events = new[] { "OnImageLoadSuccess", "OnImageLoadError" },
                ParameterType = "global::VRC.SDK3.Image.IVRCImageDownload",
                ParameterName = "result",
                Pending = "{0} != null && {0}.State == global::VRC.SDK3.Image.VRCImageDownloadState.Pending && {0}.Error == global::VRC.SDK3.Image.VRCImageDownloadError.Unknown",
                FactoryType = "VRC.SDK3.Image.VRCImageDownloader",
                FactoryMethod = "DownloadImage",
                ReceiverParameter = "udonBehaviour",
            },
            // VRCTween のハンドル（#232）。終わったハンドル（完了・Kill）は IsActive が false になり、二度と動き出さない（Restart しても）
            new Kind
            {
                Key = "tween",
                Receiver = "VRC.SDK3.Components.VRCTweenHandle",
                Events = new string[0],
                Pending = "{0}.IsActive",
                HasValue = false,
                Timed = true,
            },
        };

        public static Kind ByKey(string key) => Kinds.FirstOrDefault(k => k.Key == key);

        /// <summary>method が UdonSharp Plus の ToUniTask なら、その種類（ほかは null）</summary>
        public static Kind Of(IMethodSymbol method)
        {
            if (method == null || method.Name != "ToUniTask")
                return null;
            IMethodSymbol definition = method.ReducedFrom ?? method;
            if (definition.ContainingType?.ToDisplayString() != ExtensionsName || definition.Parameters.Length != 1)
                return null;
            string receiver = definition.Parameters[0].Type.ToDisplayString();
            return Kinds.FirstOrDefault(k => k.Receiver == receiver);
        }
    }
}
