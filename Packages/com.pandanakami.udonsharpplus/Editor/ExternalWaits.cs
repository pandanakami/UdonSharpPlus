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
