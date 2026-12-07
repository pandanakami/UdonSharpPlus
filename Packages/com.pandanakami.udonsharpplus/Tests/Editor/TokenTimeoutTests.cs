using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// CancellationToken のタイムアウト（#296）：CancelAfter・new CancellationTokenSource(時間)・止まらないトークンにつなぐ CreateLinkedTokenSource と、
    /// ToUniTask・LoadUrlAsync・RequestSerializationAsync にトークンを渡す形の書き換え。動きは FeatureTests のパネルで見る
    /// </summary>
    public class TokenTimeoutTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\n"
                                    + "using VRC.SDK3.Rendering;\nusing VRC.SDK3.Image;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDK3.Components;\nusing VRC.Udon.Common;\n";

        // TtUse.cs の 1〜11 行目は using、12 行目は属性、13 行目はクラス、14 行目は {。本体は 15 行目から
        private const int BodyLine = 15;

        private static string Source(string body) => Head + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic class TtUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("TtUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"TtUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusTokenTimeout_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("TtUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TtUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Now = "(int)(UnityEngine.Time.realtimeSinceStartup * 1000f)";

        private const string Fields = "private CancellationTokenSource _cts = new CancellationTokenSource();\npublic int n; public bool flag; public float sec = 2f;\n"
                                      + "public Texture tex; public VRCUrl url; public Material mat; public GameObject target; private VRCImageDownloader _loader = new VRCImageDownloader();\n"
                                      + "async UniTask Dummy() { await UniTask.Yield(); }\n";

        [Test]
        public void CancelAfterWritesADeadline()
        {
            string code = Lowered(nameof(CancelAfterWritesADeadline), Fields +
                "public void A() { _cts.CancelAfter(500); }\n" +
                "public void B() { _cts.CancelAfter(TimeSpan.FromSeconds(sec)); }\n" +
                "public void C() { _cts.CancelAfter(-1); }\n" +
                "public void D() { _cts.CancelAfter(Timeout.Infinite); }");
            StringAssert.Contains($"_cts[0][1] = {Now} + (500);", code);
            StringAssert.Contains($"_cts[0][1] = {Now} + (int)(((float)(sec)) * 1000f);", code);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"_cts\[0\]\[1\] = 0;").Count, Is.EqualTo(2), "-1（Timeout.Infinite）は期限なし\n" + code);
            StringAssert.Contains($"if ((_cts == null || _cts[0][0] == 0 && (_cts[0][1] == 0 || {Now} < _cts[0][1]) && (_cts.Length == 1 || __co_tkl_TtUse(_cts)))) _cts[0][1] =", code);
            StringAssert.DoesNotContain("CancelAfter", code);
        }

        [Test]
        public void NewSourceWithADelayHasADeadline()
        {
            string code = Lowered(nameof(NewSourceWithADelayHasADeadline), Fields +
                "private CancellationTokenSource _a = new CancellationTokenSource(1000);\n" +
                "private CancellationTokenSource _b = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));\n" +
                "private CancellationTokenSource _c = new CancellationTokenSource(-1);");
            StringAssert.Contains($"int[][] _a = new int[][] {{ new int[] {{ 0, {Now} + (1000) }} }};", code);
            StringAssert.Contains($"int[][] _b = new int[][] {{ new int[] {{ 0, {Now} + (int)(((250) / 1000f) * 1000f) }} }};", code);
            StringAssert.Contains("int[][] _c = new int[][] { new int[2] };", code);
        }

        [Test]
        public void IsCancellationRequestedAndWaitsSeeTheDeadline()
        {
            string code = Lowered(nameof(IsCancellationRequestedAndWaitsSeeTheDeadline), Fields +
                "public bool Stopped() { return _cts.IsCancellationRequested; }\n" +
                "public async UniTask Run() { _cts.Token.ThrowIfCancellationRequested(); await UniTask.Yield(_cts.Token); n = 1; }");
            StringAssert.Contains($"return !(_cts == null || _cts[0][0] == 0 && (_cts[0][1] == 0 || {Now} < _cts[0][1]) && (_cts.Length == 1 || __co_tkl_TtUse(_cts)));", code);
            StringAssert.Contains($"if (!((_cts) == null || (_cts)[0][0] == 0 && ((_cts)[0][1] == 0 || {Now} < (_cts)[0][1]) && ((_cts).Length == 1 || __co_tkl_TtUse((_cts))))) {{ __co_tk(__s);", code);
        }

        [Test]
        public void LinkingNeverCancelledTokensMakesANewSource()
        {
            string code = Lowered(nameof(LinkingNeverCancelledTokensMakesANewSource), Fields +
                "public void A() { var c = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken); c.CancelAfter(100); _cts = c; }\n" +
                "public void B() { _cts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy(), CancellationToken.None); }\n" +
                "public void C() { _cts = CancellationTokenSource.CreateLinkedTokenSource(default, destroyCancellationToken); }");
            StringAssert.Contains("var c = new int[][] { new int[2] };", code);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"_cts = new int\[\]\[\] \{ new int\[2\] \};").Count, Is.EqualTo(3), "フィールドの初期化子と B・C\n" + code);
            StringAssert.DoesNotContain("CreateLinkedTokenSource", code);
        }

        [Test]
        public void LinkingYourOwnTokensAddsTheParentsStates()
        {
            // 自分で作ったトークン・引数のトークンをつなぐ（#300）：自分の状態に、親の状態（親の親も）を足す。止まらないトークンは飛ばす
            string code = Lowered(nameof(LinkingYourOwnTokensAddsTheParentsStates), Fields +
                "public void A() { var c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, destroyCancellationToken); c.Cancel(); }\n" +
                "public async UniTask B(CancellationToken t, CancellationToken u) { var c = CancellationTokenSource.CreateLinkedTokenSource(t, u); c.CancelAfter(100); await UniTask.Yield(c.Token); }");
            StringAssert.Contains("var c = __co_tka_TtUse(new int[][] { new int[2] }, (_cts)); c[0][0] = 1;", code);
            StringAssert.Contains("__co_tka_TtUse(__co_tka_TtUse(new int[][] { new int[2] }, t), u)", code);
            StringAssert.Contains("private int[][] __co_tka_TtUse(int[][] a, int[][] b) { if (b == null) return a;", code);
            StringAssert.Contains("private bool __co_tkl_TtUse(int[][] c) {", code);
            StringAssert.DoesNotContain("CreateLinkedTokenSource", code);
        }

        [Test]
        public void BaseAndDerivedClassesEachGetTheirOwnHelpers()
        {
            // 補助メソッドはクラスごとの名前なので、継承の組の両方がトークンを使っても重ならない（U# のコンパイルまで通す）
            CompileResult r = UdonSharpTestCompiler.Compile(
                new TestSource("TtBase.cs", Head + "public class TtBase : UdonSharpBehaviour\n{\n"
                    + "protected async UniTask Wait(CancellationToken t) { await UniTask.Delay(1000, cancellationToken: t); }\n"
                    + "public bool Stopped(CancellationToken t) { return t.IsCancellationRequested; }\n}"),
                new TestSource("TtDerived.cs", Head + "public class TtDerived : TtBase\n{\n"
                    + "private CancellationTokenSource _cts = new CancellationTokenSource();\n"
                    + "public async UniTask Run() { var c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, destroyCancellationToken); c.CancelAfter(500); await Wait(c.Token); await UniTask.Yield(c.Token); }\n}"));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        [Test]
        public void TokensThatAreNeverLinkedNeedNoLinkHelper()
        {
            string code = Lowered(nameof(TokensThatAreNeverLinkedNeedNoLinkHelper), Fields + "public async UniTask B() { await UniTask.Yield(_cts.Token); }");
            StringAssert.Contains("private bool __co_tkl_TtUse(int[][] c) {", code);
            StringAssert.DoesNotContain("__co_tka_", code);
        }

        [Test]
        public void TimeSpanFormsThatUdonCannotWriteAreErrors()
        {
            AssertError(Fields + "public void A() { _cts.CancelAfter(TimeSpan.Zero); }", "CancelAfter・new CancellationTokenSource の TimeSpan は", BodyLine + 4);
            AssertError(Fields + "private CancellationTokenSource _x = new CancellationTokenSource(TimeSpan.MaxValue);", "CancelAfter・new CancellationTokenSource の TimeSpan は", BodyLine + 4);
        }

        [Test]
        public void ToUniTaskWithATokenPollsAndStops()
        {
            string code = Lowered(nameof(ToUniTaskWithATokenPollsAndStops), Fields +
                "public async UniTask Read() { var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token); n = r.width; }");
            Assert.That(code, Does.Match(@"__xw0 = VRCAsyncGPUReadback\.Request\(tex, 0, this\);\s+__ct1 = \(_cts\);"), "作ってから、トークンを見る");
            StringAssert.DoesNotContain("__co_wx(__s,", code);
            StringAssert.Contains("__co_tk(__s)", code);
        }

        [Test]
        public void ToUniTaskWithANeverCancelledTokenWaitsForTheEvent()
        {
            string code = Lowered(nameof(ToUniTaskWithANeverCancelledTokenWaitsForTheEvent), Fields +
                "public async UniTask Read() { var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(destroyCancellationToken); n = r.width; }\n" +
                "public async UniTask Load() { var d = await _loader.DownloadImage(url, mat, this, null).ToUniTask(cancellationToken: CancellationToken.None); n = d.SizeInMemoryBytes; }\n" +
                "public async UniTask Move() { await VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear).ToUniTask(this.GetCancellationTokenOnDestroy()); }");
            Assert.That(code, Does.Match(@"__co_wx\(__s, __xw\d+\);"));
            StringAssert.Contains("__co_wt(", code);
            StringAssert.DoesNotContain("__co_tk", code);
            StringAssert.DoesNotContain("CancellationToken", code);
        }

        [Test]
        public void LoadUrlAsyncAndRequestSerializationAsyncCheckTheTokenBeforeStarting()
        {
            string code = Lowered(nameof(LoadUrlAsyncAndRequestSerializationAsyncCheckTheTokenBeforeStarting), Fields +
                "public async UniTask Load() { var d = await this.LoadUrlAsync(url, _cts.Token); n = d.ErrorCode; }\n" +
                "public async UniTask Save(CancellationToken token) { var r = await this.RequestSerializationAsync(token); flag = r.success; }");
            int check = code.IndexOf("int[][] __ct", System.StringComparison.Ordinal);
            int load = code.IndexOf("= __co_sl(url);", System.StringComparison.Ordinal);
            Assert.That(check, Is.GreaterThanOrEqualTo(0).And.LessThan(load), "止まっていたら、読み込みを頼まない\n" + code);
            StringAssert.DoesNotContain("__co_wx(__s,", code);
            StringAssert.Contains("= __co_ser();", code);
            // 完了のイベントで券に結果を入れる仕組みは、トークンつきでも要る
            StringAssert.Contains("__co_slres(", code);
            StringAssert.Contains("__co_serres(", code);
        }

        [Test]
        public void WhenAllAndWhenAnyStopWhenAChildIsCancelled()
        {
            string code = Lowered(nameof(WhenAllAndWhenAnyStopWhenAChildIsCancelled), Fields +
                "async UniTask<int> Add() { await UniTask.Yield(); return 1; }\n" +
                "public async UniTask Run() {\n" +
                "  var (a, b) = await UniTask.WhenAll(this.LoadUrlAsync(url, _cts.Token), this.LoadUrlAsync(url));\n" +
                "  await UniTask.WhenAll(VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear).ToUniTask(_cts.Token), Dummy());\n" +
                "  var (i, x, y) = await UniTask.WhenAny(this.LoadUrlAsync(url, _cts.Token), this.LoadUrlAsync(url));\n" +
                "  n = a.ErrorCode + b.ErrorCode + i;\n" +
                "}");
            StringAssert.Contains("__co_alive(", code);
            StringAssert.DoesNotContain("__co_wx(__s,", code);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"__co_tk\(__s\)").Count, Is.GreaterThanOrEqualTo(6), code);
        }

        [Test]
        public void VariablesAndFieldsKeepTheToken()
        {
            string code = Lowered(nameof(VariablesAndFieldsKeepTheToken), Fields +
                "private UniTask<IVRCStringDownload> _t;\n" +
                "public void Begin() { _t = this.LoadUrlAsync(url, _cts.Token); }\n" +
                "public void Plain() { _t = this.LoadUrlAsync(url); }\n" +
                "public async UniTask Run() {\n" +
                "  var t = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token);\n" +
                "  var r = await t;\n" +
                "  var d = await _t;\n" +
                "  await UniTask.WhenAll(_t, Dummy());\n" +
                "  n = r.width + d.ErrorCode;\n" +
                "}");
            StringAssert.Contains("private int[][] _t__ct;", code);
            StringAssert.Contains("_t = __co_sl(url); _t__ct = (_cts);", code);
            StringAssert.Contains("_t = __co_sl(url); _t__ct = null;", code);
            StringAssert.Contains("t__ct = (_cts);", code);
            StringAssert.DoesNotContain("__co_wx(__s,", code);
        }

        [Test]
        public void TokenTimeoutCompilesInUdonSharp()
        {
            // Lowered は U# のコンパイルまで通す。CancelAfter と ToUniTask(token) を、async メソッドの外・中で混ぜる
            Lowered(nameof(TokenTimeoutCompilesInUdonSharp), Fields +
                "public async UniTask Run() {\n" +
                "  var c = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);\n" +
                "  c.CancelAfter(TimeSpan.FromSeconds(10));\n" +
                "  var d = await this.LoadUrlAsync(url, c.Token);\n" +
                "  if (c.IsCancellationRequested) return;\n" +
                "  var r = await this.RequestSerializationAsync(c.Token);\n" +
                "  await UniTask.Delay(100, cancellationToken: c.Token);\n" +
                "  n = d.ErrorCode + r.byteCount;\n" +
                "}");
        }
    }
}
