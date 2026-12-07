using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await this.LoadStringAsync(url)（#293）：受け取り券を作って LoadUrl を呼び、文字列の読み込みの完了のイベントで、Url が同じ券を待っているものを再開する形への書き換え。
    /// 動きは FeatureTests のパネルで見る
    /// </summary>
    public class StringLoadTests
    {
        private const string Head = "using System;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDKBase;\n";

        // SlUse.cs の 1〜6 行目は using、7 行目はクラス、8 行目は {。本体は 9 行目から
        private const int BodyLine = 9;

        private static string Source(string body) => Head + "public class SlUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SlUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"SlUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusString_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("SlUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "SlUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Fields = "public VRCUrl url; public VRCUrl url2; public string text; public int length;\n";

        [Test]
        public void AwaitMakesATicketAndResumesInBothEvents()
        {
            string code = Lowered(nameof(AwaitMakesATicketAndResumesInBothEvents), Fields +
                "public async UniTask Load() { var r = await this.LoadStringAsync(url); text = r.Result; }");
            StringAssert.Contains("object[] __xw0 = null;", code);
            StringAssert.Contains("__xw0 = __co_sl(url);", code);
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.Contains("(global::VRC.SDK3.StringLoading.IVRCStringDownload)__xw0[1]", code);
            StringAssert.Contains("VRCStringDownloader.LoadUrl(u, (global::VRC.Udon.Common.Interfaces.IUdonEventReceiver)this)", code);
            StringAssert.Contains("public override void OnStringLoadSuccess(global::VRC.SDK3.StringLoading.IVRCStringDownload result) { __co_slres(result); }", code);
            StringAssert.Contains("public override void OnStringLoadError(global::VRC.SDK3.StringLoading.IVRCStringDownload result) { __co_slres(result); }", code);
            StringAssert.DoesNotContain("LoadStringAsync", code);
        }

        [Test]
        public void TheUsersEventResumesFirst()
        {
            string code = Lowered(nameof(TheUsersEventResumesFirst), Fields +
                "public async UniTask Load() { var r = await this.LoadStringAsync(url); text = r.Result; }\n" +
                "public override void OnStringLoadError(IVRCStringDownload d) { length = -1; }");
            StringAssert.Contains("OnStringLoadError(IVRCStringDownload d) { __co_slres(d); length = -1; }", code);
            Assert.That(code.Split(new[] { "void OnStringLoadError(" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(1), code);
        }

        [Test]
        public void WhenAllWhenAnyVariablesAndFields()
        {
            string code = Lowered(nameof(WhenAllWhenAnyVariablesAndFields), Fields +
                "private UniTask<IVRCStringDownload> _t;\n" +
                "public void Begin() { _t = this.LoadStringAsync(url); }\n" +
                "public async UniTask Load() {\n" +
                "  var (a, b) = await UniTask.WhenAll(this.LoadStringAsync(url), this.LoadStringAsync(url2));\n" +
                "  var (i, c, d) = await UniTask.WhenAny(this.LoadStringAsync(url), _t);\n" +
                "  var t = this.LoadStringAsync(url: url2); var e = await t;\n" +
                "  length = a.Result.Length + b.Result.Length + i + e.Result.Length; }");
            StringAssert.Contains("private object[] _t", code);
            StringAssert.Contains("_t = __co_sl(url);", code);
            StringAssert.Contains("object[] t = null;", code);
            StringAssert.Contains("t = __co_sl(url2);", code);
            StringAssert.DoesNotContain("LoadStringAsync", code);
        }

        /// <summary>WhenAny だけで待つ（__co_wx がない）組にも、券の仕組みと完了のイベントを置く</summary>
        [Test]
        public void OnlyInWhenAnyStillGetsTheTicketsAndEvents()
        {
            string code = Lowered(nameof(OnlyInWhenAnyStillGetsTheTicketsAndEvents), Fields +
                "public async UniTask Load() { var (i, c, d) = await UniTask.WhenAny(this.LoadStringAsync(url), this.LoadStringAsync(url2)); length = i; }");
            StringAssert.Contains("protected object[] __co_sl(", code);
            StringAssert.Contains("void OnStringLoadSuccess(", code);
        }

        [Test]
        public void AnotherBehaviourIsAnError() =>
            AssertError(Fields + "public SlUse other;\npublic async UniTask Load() { var r = await other.LoadStringAsync(url); text = r.Result; }",
                "this.LoadStringAsync(...) の形で書いてください", BodyLine + 2);

        [Test]
        public void ForgetIsAnError() =>
            AssertError(Fields + "public void Load() { this.LoadStringAsync(url).Forget(); }",
                "LoadStringAsync() は、async メソッドの中の文の await", BodyLine + 1);

        /// <summary>LoadStringAsync という自分のメソッドは、そのまま（書き換えない・エラーにしない）</summary>
        [Test]
        public void AnOwnMethodNamedLoadStringAsyncIsLeftAlone()
        {
            string code = Lowered(nameof(AnOwnMethodNamedLoadStringAsyncIsLeftAlone), Fields +
                "public async UniTask Load() { await UniTask.Yield(); length = LoadStringAsync(2); }\n" +
                "public int LoadStringAsync(int n) { return n + 1; }");
            StringAssert.Contains("public int LoadStringAsync(int n)", code);
            StringAssert.DoesNotContain("__co_sl(", code);
            StringAssert.DoesNotContain("void OnStringLoadSuccess(", code);
        }
    }
}
