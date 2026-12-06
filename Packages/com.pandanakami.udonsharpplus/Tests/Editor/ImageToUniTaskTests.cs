using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await loader.DownloadImage(...).ToUniTask()（#292）：画像の読み込みの完了のイベント（成功・失敗の 2 つ）で再開する形への書き換え。
    /// 動きは FeatureTests のパネルで見る
    /// </summary>
    public class ImageToUniTaskTests
    {
        private const string Head = "using System;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Image;\nusing VRC.SDKBase;\n";

        // ImUse.cs の 1〜6 行目は using、7 行目はクラス、8 行目は {。本体は 9 行目から
        private const int BodyLine = 9;

        private static string Source(string body) => Head + "public class ImUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("ImUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"ImUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusImage_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("ImUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "ImUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Fields = "public VRCUrl url; public Material mat; public int width; private VRCImageDownloader _loader = new VRCImageDownloader();\n";
        private const string Download = "_loader.DownloadImage(url, mat, this, null)";

        [Test]
        public void AwaitResumesInTheSuccessAndErrorEvents()
        {
            string code = Lowered(nameof(AwaitResumesInTheSuccessAndErrorEvents), Fields +
                "public async UniTask Load() { var d = await " + Download + ".ToUniTask(); if (d.State == VRCImageDownloadState.Complete) width = d.Result.width; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            // 失敗は State が Pending のまま Error が変わる
            StringAssert.Contains("__xw0.State == global::VRC.SDK3.Image.VRCImageDownloadState.Pending && __xw0.Error == global::VRC.SDK3.Image.VRCImageDownloadError.Unknown", code);
            StringAssert.Contains("public override void OnImageLoadSuccess(global::VRC.SDK3.Image.IVRCImageDownload result) { __co_xres(result); }", code);
            StringAssert.Contains("public override void OnImageLoadError(global::VRC.SDK3.Image.IVRCImageDownload result) { __co_xres(result); }", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        /// <summary>自分で書いた方のイベントは先頭で再開し、書いていない方は生成する</summary>
        [Test]
        public void TheUsersEventResumesFirstAndTheOtherIsGenerated()
        {
            string code = Lowered(nameof(TheUsersEventResumesFirstAndTheOtherIsGenerated), Fields +
                "public int seen;\n" +
                "public async UniTask Load() { await " + Download + ".ToUniTask(); }\n" +
                "public override void OnImageLoadSuccess(IVRCImageDownload d) { seen++; }");
            StringAssert.Contains("OnImageLoadSuccess(IVRCImageDownload d) { __co_xres(d); seen++; }", code);
            StringAssert.Contains("public override void OnImageLoadError(global::VRC.SDK3.Image.IVRCImageDownload result) { __co_xres(result); }", code);
            Assert.That(code.Split(new[] { "void OnImageLoadSuccess(" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(1), code);
        }

        [Test]
        public void ANamedReceiverArgumentAndAVariable()
        {
            string code = Lowered(nameof(ANamedReceiverArgumentAndAVariable), Fields +
                "public async UniTask Load() { IVRCImageDownload d = _loader.DownloadImage(textureInfo: null, udonBehaviour: this, material: mat, url: url); await d.ToUniTask(); width = d.Result != null ? d.Result.width : -1; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
        }

        [Test]
        public void WhenAllWhenAnyVariablesAndFields()
        {
            string code = Lowered(nameof(WhenAllWhenAnyVariablesAndFields), Fields +
                "private UniTask<IVRCImageDownload> _t;\n" +
                "public void Begin() { _t = " + Download + ".ToUniTask(); }\n" +
                "public async UniTask Load() {\n" +
                "  var (a, b) = await UniTask.WhenAll(" + Download + ".ToUniTask(), " + Download + ".ToUniTask());\n" +
                "  var (i, c, d) = await UniTask.WhenAny(" + Download + ".ToUniTask(), _t);\n" +
                "  var t = " + Download + ".ToUniTask(); var e = await t;\n" +
                "  width = a.SizeInMemoryBytes + b.SizeInMemoryBytes + i + e.SizeInMemoryBytes; }");
            StringAssert.Contains("private global::VRC.SDK3.Image.IVRCImageDownload _t", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        /// <summary>GPU の読み出しと画像を同じクラスで待つ：両方の完了のイベントを置く</summary>
        [Test]
        public void ImagesAndGpuReadbackInOneClass()
        {
            string code = Lowered(nameof(ImagesAndGpuReadbackInOneClass), Fields + "public Texture tex;\n" +
                "public async UniTask Load() { await " + Download + ".ToUniTask(); await VRC.SDK3.Rendering.VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); }");
            StringAssert.Contains("void OnImageLoadSuccess(", code);
            StringAssert.Contains("void OnImageLoadError(", code);
            StringAssert.Contains("void OnAsyncGpuReadbackComplete(", code);
        }

        [Test]
        public void AnotherBehaviourAsTheReceiverIsAnError() =>
            AssertError(Fields + "public UdonSharpBehaviour other;\npublic async UniTask Load() { await _loader.DownloadImage(url, mat, other, null).ToUniTask(); }",
                "this を渡してください", BodyLine + 2);

        /// <summary>ToUniTask() を付けない書き方は、今までどおりほかのビヘイビアに知らせてよい</summary>
        [Test]
        public void WithoutToUniTaskAnotherBehaviourMayBeNotified()
        {
            string code = Lowered(nameof(WithoutToUniTaskAnotherBehaviourMayBeNotified), Fields +
                "public UdonSharpBehaviour other;\n" +
                "public async UniTask Load() { await " + Download + ".ToUniTask(); _loader.DownloadImage(url, mat, other, null); }");
            StringAssert.Contains("_loader.DownloadImage(url, mat, other, null);", code);
        }
    }
}
