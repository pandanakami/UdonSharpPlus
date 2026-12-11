using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// CancellationToken のタイムアウト（#296）：CancelAfter・new CancellationTokenSource(時間)・止まらないトークンにつなぐ CreateLinkedTokenSource と、
    /// ToUniTask・LoadStringAsync・RequestSerializationAsync にトークンを渡す形の書き換え。動きは FeatureTests のパネルで見る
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
        public void LoadStringAsyncAndRequestSerializationAsyncCheckTheTokenBeforeStarting()
        {
            string code = Lowered(nameof(LoadStringAsyncAndRequestSerializationAsyncCheckTheTokenBeforeStarting), Fields +
                "public async UniTask Load() { var d = await this.LoadStringAsync(url, _cts.Token); n = d.ErrorCode; }\n" +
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
                "  var (a, b) = await UniTask.WhenAll(this.LoadStringAsync(url, _cts.Token), this.LoadStringAsync(url));\n" +
                "  await UniTask.WhenAll(VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear).ToUniTask(_cts.Token), Dummy());\n" +
                "  var (i, x, y) = await UniTask.WhenAny(this.LoadStringAsync(url, _cts.Token), this.LoadStringAsync(url));\n" +
                "  n = a.ErrorCode + b.ErrorCode + i;\n" +
                "}");
            StringAssert.Contains("__co_alive(", code);
            StringAssert.DoesNotContain("__co_wx(__s,", code);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"__co_tk\(__s\)").Count, Is.GreaterThanOrEqualTo(6), code);
        }

        /// <summary>
        /// トークンつきの VRCTween の待ち（#306）は、トークンが止まって待ちをやめるとき、まだ動いていれば tween を Kill する
        /// （文の await・変数・WhenAll・WhenAny・SuppressCancellationThrow・try / catch の中。待ち始めの確かめでも）。ほかの種類の待ちは何も止めない
        /// </summary>
        [Test]
        public void TweenWithATokenIsKilledWhenCancelled()
        {
            const string tw = "VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear)";
            // 生成したメソッドは元の行に合わせて複数行になるので、ファイル全体で数える（tween を待つのは Run だけ）
            string Kills(string body) => Lowered(nameof(TweenWithATokenIsKilledWhenCancelled), Fields + "public async UniTask Run() {\n" + body + "\n}");
            int Count(string run) => System.Text.RegularExpressions.Regex.Matches(run, @"if \(__xw\d+\.IsActive\) (__co_twkill\(__xw\d+\)|__xw\d+\.Kill\(\));").Count;

            // 文の await：待ち始めの確かめと、毎フレームの確かめ
            string run = Kills($"await {tw}.ToUniTask(_cts.Token); n = 1;");
            Assert.That(Count(run), Is.EqualTo(2), run);
            // Kill はキャンセルの印（__co_tk）の前
            Assert.That(run, Does.Match(@"\{ if \(__xw\d+\.IsActive\) (__co_twkill\(__xw\d+\)|__xw\d+\.Kill\(\)); __co_tk\(__s\);"), run);

            // 変数に入れた形
            run = Kills($"var t = {tw}.ToUniTask(_cts.Token); await t; n = 1;");
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(run, @"if \(t\.IsActive\) (__co_twkill\(t\)|t\.Kill\(\));"), run);

            // WhenAll・WhenAny：トークンが止まった tween の子を全部 Kill する（トークンのない子は止めない）
            run = Kills($"await UniTask.WhenAll({tw}.ToUniTask(_cts.Token), {tw}.ToUniTask(_cts.Token), {tw}.ToUniTask()); int i = await UniTask.WhenAny({tw}.ToUniTask(_cts.Token), Dummy()); n = i;");
            // WhenAll：待ち始め 2 + 毎フレーム（トークンつきの子 2 つ × Kill 2 つ）、WhenAny：待ち始め 1 + 毎フレーム 1
            Assert.That(Count(run), Is.EqualTo(2 + 2 * 2 + 1 + 1), run);

            // SuppressCancellationThrow・try / catch の中でも、止める前に Kill する
            run = Kills($"bool c = await {tw}.ToUniTask(_cts.Token).SuppressCancellationThrow(); try {{ await {tw}.ToUniTask(_cts.Token); }} catch (OperationCanceledException) {{ n = 2; }} flag = c;");
            Assert.That(Count(run), Is.EqualTo(4), run);

            // ほかの種類（GPU の読み出し）は、何も止めない
            run = Kills("var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token); n = r.width;");
            StringAssert.DoesNotContain("Kill", run);
            StringAssert.DoesNotContain("__co_twkill", run);
            StringAssert.DoesNotContain("Dispose", run);
        }

        /// <summary>
        /// トークンつきの画像の読み込みの待ち（#308）は、トークンが止まって待ちをやめるとき、まだ読み込み中なら Dispose する
        /// （文の await・変数・WhenAll・WhenAny・SuppressCancellationThrow・try / catch の中。待ち始めの確かめでも）
        /// </summary>
        [Test]
        public void ImageDownloadWithATokenIsDisposedWhenCancelled()
        {
            const string dl = "_loader.DownloadImage(url, mat, this, null)";
            string Disposes(string body) => Lowered(nameof(ImageDownloadWithATokenIsDisposedWhenCancelled), Fields + "public async UniTask Run() {\n" + body + "\n}");
            const string dispose = @"if \(__xw\d+ != null && __xw\d+\.State == global::VRC\.SDK3\.Image\.VRCImageDownloadState\.Pending && __xw\d+\.Error == global::VRC\.SDK3\.Image\.VRCImageDownloadError\.Unknown\) __xw\d+\.Dispose\(\);";
            int Count(string run) => System.Text.RegularExpressions.Regex.Matches(run, dispose).Count;

            // 文の await：待ち始めの確かめと、毎フレームの確かめ。Dispose はキャンセルの印（__co_tk）の前
            string run = Disposes($"var d = await {dl}.ToUniTask(_cts.Token); n = d.SizeInMemoryBytes;");
            Assert.That(Count(run), Is.EqualTo(2), run);
            Assert.That(run, Does.Match(@"\{ " + dispose + @" __co_tk\(__s\);"), run);

            // 変数に入れた形
            run = Disposes($"var t = {dl}.ToUniTask(_cts.Token); var d = await t; n = d.SizeInMemoryBytes;");
            Assert.That(run, Does.Match(@"if \(t != null && t\.State == global::VRC\.SDK3\.Image\.VRCImageDownloadState\.Pending && t\.Error == global::VRC\.SDK3\.Image\.VRCImageDownloadError\.Unknown\) t\.Dispose\(\);"), run);

            // WhenAll・WhenAny：トークンが止まった読み込みの子を全部 Dispose する（トークンのない子は止めない）
            run = Disposes($"var (a, b, e) = await UniTask.WhenAll({dl}.ToUniTask(_cts.Token), {dl}.ToUniTask(_cts.Token), {dl}.ToUniTask()); var (left, r) = await UniTask.WhenAny({dl}.ToUniTask(_cts.Token), Dummy()); n = left ? r.SizeInMemoryBytes : a.SizeInMemoryBytes;");
            Assert.That(Count(run), Is.EqualTo(2 + 2 * 2 + 1 + 1), run);

            // SuppressCancellationThrow・try / catch の中でも、止める前に Dispose する
            run = Disposes($"var (c, d) = await {dl}.ToUniTask(_cts.Token).SuppressCancellationThrow(); try {{ await {dl}.ToUniTask(_cts.Token); }} catch (OperationCanceledException) {{ n = 2; }} flag = c;");
            Assert.That(Count(run), Is.EqualTo(4), run);

            // トークンのない待ちは Dispose しない
            run = Disposes($"var d = await {dl}.ToUniTask(); n = d.SizeInMemoryBytes;");
            StringAssert.DoesNotContain("Dispose", run);
        }

        [Test]
        public void VariablesAndFieldsKeepTheToken()
        {
            string code = Lowered(nameof(VariablesAndFieldsKeepTheToken), Fields +
                "private UniTask<IVRCStringDownload> _t;\n" +
                "public void Begin() { _t = this.LoadStringAsync(url, _cts.Token); }\n" +
                "public void Plain() { _t = this.LoadStringAsync(url); }\n" +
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
                "  var d = await this.LoadStringAsync(url, c.Token);\n" +
                "  if (c.IsCancellationRequested) return;\n" +
                "  var r = await this.RequestSerializationAsync(c.Token);\n" +
                "  await UniTask.Delay(100, cancellationToken: c.Token);\n" +
                "  n = d.ErrorCode + r.byteCount;\n" +
                "}");
        }

        /// <summary>
        /// 止まったかと終わったかが同じフレームに分かったときは、終わったほうを先に見る（#301）。止まったかを見るのは、まだ終わっていないときだけ：
        /// 文の await（毎フレームの見る前に終わったかを見直す）・UniTask の変数・フィールド（もう終わったものは、あとで止まっても続く。UniTask と同じ）・WhenAll の子。
        /// 待ち始める前に止まっていたら、頼まない（LoadStringAsync・RequestSerializationAsync）
        /// </summary>
        [Test]
        public void CompletionIsCheckedBeforeCancellation()
        {
            string code = Lowered(nameof(CompletionIsCheckedBeforeCancellation), Fields +
                "private UniTask<IVRCStringDownload> _f;\n" +
                "public async UniTask A() { var s = await this.LoadStringAsync(url, _cts.Token); n = s.ErrorCode; }\n" +
                "public async UniTask C() { _f = this.LoadStringAsync(url, _cts.Token); var s = await _f; n = s.ErrorCode; }\n" +
                "public async UniTask D() { var t = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token); var r = await t; n = r.width; }\n" +
                "public async UniTask E() { await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token), this.RequestSerializationAsync(_cts.Token)); }");
            // コルーチンの段のあとの形（状態の番号 __pc で進む）で見る。止める形は if (!(止まっていない)) { __co_tk(__s); { __co_done(__s); return; } }
            const string Stop = @"[^;]*\) \{ __co_tk\(__s\); \{ __co_done\(__s\); return; \} \}";
            // 文の await：頼む前に止まっていたら頼まない。1 フレーム待って戻ったら、まだ終わっていないときだけ止まったかを見る（そのあと、終わったかを見る段へ）
            Assert.That(code, Does.Match(@"if \(!\(__ct\d+ == null" + Stop + @"\s*__xw\d+ = __co_sl\(url\);"), "頼む前\n" + code);
            Assert.That(code, Does.Match(@"(__xw\d+) = \(object\[\]\)__s\[\d\]; if \(\1\[1\] == null\) if \(!\(__ct\d+ == null" + Stop + @"\s*__pc = \d+; continue;"), "文の await\n" + code);
            // フィールド・変数：まだ終わっていないときだけ、止まったかを見る（もう終わったものは、トークンがあとで止まっても続く）
            Assert.That(code, Does.Match(@"_f__ct = \(_cts\); if \(_f\[1\] == null\) if \(!\(_f__ct == null"), "フィールドの await の前\n" + code);
            Assert.That(code, Does.Match(@"case \d+: if \(_f\[1\] == null\) if \(!\(_f__ct == null"), "フィールドの毎フレーム\n" + code);
            Assert.That(code, Does.Match(@"t__ct = \(_cts\);\s*if \(t != null && !t\.done\) if \(!\(t__ct == null"), "変数の await の前\n" + code);
            Assert.That(code, Does.Match(@"t__ct = \(int\[\]\[\]\)__s\[\d\]; if \(t != null && !t\.done\) if \(!\(t__ct == null"), "変数の毎フレーム\n" + code);
            // WhenAll：全部終わったかを先に見て、まだ終わっていない子のトークンだけを見る
            Assert.That(code, Does.Match(@"if \(!\(\((__xw\d+) != null && !\1\.done\) \|\| \((__xw\d+)\[1\] == null\)\)\) \{ __pc = \d+; continue; \}\s*"
                + @"if \(\1 != null && !\1\.done\) if \(!\(__ct\d+ == null" + Stop + @"\s*if \(\2\[1\] == null\) if \(!\(__ct\d+ == null"), "WhenAll\n" + code);
        }
    }
}
