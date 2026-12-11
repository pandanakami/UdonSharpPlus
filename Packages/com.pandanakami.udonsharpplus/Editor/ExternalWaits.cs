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

            /// <summary>書き換えるメソッドの名前（ToUniTask のほか、this.LoadStringAsync(url) など。#293）と、引数の数（this を含む）</summary>
            public string Method = "ToUniTask";
            public int ParameterCount = 1;
            /// <summary>
            /// 待つもの（ハンドル）の作り方。null なら X.ToUniTask() の X そのもの。ほかは、{0} に引数 CreateArgument を入れた式（this.LoadStringAsync(url) → __co_sl(url)。
            /// 呼び出しの戻り値が void で、待つものがない機能のため。#293）。そのときは、this（base）に付けた形だけ書ける
            /// </summary>
            public string CreateFormat;
            public string CreateArgument;
            /// <summary>ハンドルの型（null なら global::Receiver）</summary>
            public string HandleType;
            /// <summary>値の取り出し方（{0} はハンドル。null ならハンドルそのもの）</summary>
            public string ValueFormat;
            /// <summary>完了のイベントで再開する呼び出し（{0} はイベントの引数。null なら __co_xres(引数)）</summary>
            public string ResumeFormat;
            /// <summary>[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] のクラスだけで書ける（this.RequestSerializationAsync()。#294）</summary>
            public bool ManualSyncOnly;

            /// <summary>トークンが止まって待ちをやめるとき、待っているものを止める文（{0} はハンドル。#306。null なら何もしない）</summary>
            public string CancelFormat;

            /// <summary>CreateFormat の、ハンドルを作る生成メソッドの名前（__co_sl など。なければ null）</summary>
            public string CreateMethod => CreateFormat == null ? null : CreateFormat.Substring(0, CreateFormat.IndexOf('('));

            public string HandleTypeText => HandleType ?? "global::" + Receiver;
            public string ValueOf(string handle) => ValueFormat == null ? handle : string.Format(ValueFormat, handle);
            public string CancelOf(string handle) => CancelFormat == null ? null : string.Format(CancelFormat, handle);
            public string ResumeOf(string parameter) => ResumeFormat == null ? $"__co_xres({parameter});" : string.Format(ResumeFormat, parameter);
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
                // トークンが止まったら、まだ読み込み中なら Dispose して読み込みもやめる（#308。UniTask の UnityWebRequest の Abort にあたる）。
                // 次のフレームに、ユーザーの OnImageLoadError にも State == Unloaded で届く
                CancelFormat = "if ({0} != null && {0}.State == global::VRC.SDK3.Image.VRCImageDownloadState.Pending && {0}.Error == global::VRC.SDK3.Image.VRCImageDownloadError.Unknown) {0}.Dispose();",
            },
            // 文字列の読み込み（#293）：await this.LoadStringAsync(url)。LoadUrl は void で、完了のイベントで分かるのは Url（渡した VRCUrl と同じオブジェクト）だけ。
            // 完了の順は頼んだ順と限らない。ハンドルは受け取り券 object[] { url, 結果 }（__co_sl が作って LoadUrl を呼ぶ）。イベントの __co_slres が、
            // Url が同じ券（同じオブジェクトを先に、なければ Equals）に結果を入れてから、その券を待っているものを再開する
            new Kind
            {
                Key = "string",
                Method = "LoadStringAsync",
                ParameterCount = 2,
                Receiver = "UdonSharp.UdonSharpBehaviour",
                Events = new[] { "OnStringLoadSuccess", "OnStringLoadError" },
                ParameterType = "global::VRC.SDK3.StringLoading.IVRCStringDownload",
                ParameterName = "result",
                Pending = "{0}[1] == null",
                CreateFormat = "__co_sl({0})",
                CreateArgument = "url",
                HandleType = "object[]",
                ValueFormat = "((global::VRC.SDK3.StringLoading.IVRCStringDownload){0}[1])",
                ResumeFormat = "__co_slres({0});",
            },
            // 同期（#294）：await this.RequestSerializationAsync()。RequestSerialization は void で、同じフレームの何回かは 1 回の同期にまとまり、
            // OnPostSerialization には何回目の頼みかが分からない。ハンドルは受け取り券 object[] { null, 結果 }（__co_ser が作って RequestSerialization を呼ぶ）。
            // イベントの __co_serres が、その時点で待っている券の全部に結果を入れて再開する。オーナーでなければ同期は起きないので、
            // __co_ser は RequestSerialization を呼ばず、券に既定の結果（success = false・byteCount = 0）を入れて返す（待たずに続く）。
            // ClientSim は OnPreSerialization・OnPostSerialization を呼ばない（プレイヤーオブジェクトの永続化だけ）ので、エディタの Play では再開しない
            new Kind
            {
                Key = "serialization",
                Method = "RequestSerializationAsync",
                ParameterCount = 1,
                Receiver = "UdonSharp.UdonSharpBehaviour",
                Events = new[] { "OnPostSerialization" },
                ParameterType = "global::VRC.Udon.Common.SerializationResult",
                ParameterName = "result",
                Pending = "{0}[1] == null",
                CreateFormat = "__co_ser()",
                HandleType = "object[]",
                ValueFormat = "((global::VRC.Udon.Common.SerializationResult){0}[1])",
                ResumeFormat = "__co_serres({0});",
                ManualSyncOnly = true,
            },
            // VRCTween のハンドル（#232）。終わったハンドル（完了・Kill）は IsActive が false になり、二度と動き出さない（Restart しても）。
            // トークンが止まって待ちをやめるときは、tween も Kill する（#306。UniTask の DOTween の ToUniTask の既定 TweenCancelBehaviour.Kill に合わせる。
            // ただし await は、ほかの待ちと同じくキャンセルとして止まる。UniTask の KillAndCancelAwait と同じ）
            new Kind
            {
                Key = "tween",
                Receiver = "VRC.SDK3.Components.VRCTweenHandle",
                Events = new string[0],
                Pending = "{0}.IsActive",
                CancelFormat = "if ({0}.IsActive) {0}.Kill();",
                HasValue = false,
                Timed = true,
            },
        };

        public static Kind ByKey(string key) => Kinds.FirstOrDefault(k => k.Key == key);

        /// <summary>書き換えるメソッドの名前（ToUniTask・LoadStringAsync など）</summary>
        public static readonly string[] Methods = Kinds.Select(k => k.Method).Distinct().ToArray();

        /// <summary>method が UdonSharp Plus の ToUniTask・LoadStringAsync などなら、その種類（ほかは null）</summary>
        public static Kind Of(IMethodSymbol method)
        {
            if (method == null || !Methods.Contains(method.Name))
                return null;
            IMethodSymbol definition = method.ReducedFrom ?? method;
            if (definition.ContainingType?.ToDisplayString() != ExtensionsName || definition.Parameters.Length == 0)
                return null;
            string receiver = definition.Parameters[0].Type.ToDisplayString();
            // 最後の CancellationToken の引数（#296。省略できる）は、数に入れない
            int count = definition.Parameters.Length;
            if (count > 1 && definition.Parameters[count - 1].Type.ToDisplayString() == CancellationTokenName)
                count--;
            return Kinds.FirstOrDefault(k => k.Method == definition.Name && k.ParameterCount == count && k.Receiver == receiver);
        }

        public const string CancellationTokenName = "System.Threading.CancellationToken";

        /// <summary>ToUniTask・LoadStringAsync などの、CancellationToken の引数の名前（#296）</summary>
        public const string TokenParameter = "cancellationToken";
    }
}
