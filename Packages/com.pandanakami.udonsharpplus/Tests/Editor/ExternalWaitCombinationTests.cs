using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// #290 の待ち（ToUniTask・LoadStringAsync・RequestSerializationAsync・CancellationToken）と、ほかの書き方・partial・継承・名前空間・名前の書き方の
    /// 組み合わせ（#301）。それぞれの書き換えの中身は ToUniTaskTests などで見るので、ここでは U# までコンパイルできることを見る
    /// </summary>
    public class ExternalWaitCombinationTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\n" +
            "using VRC.SDK3.Components;\nusing VRC.SDK3.Image;\nusing VRC.SDK3.Rendering;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDKBase;\nusing VRC.Udon.Common;\n";

        private static CompileResult Compile(params string[] sources) =>
            UdonSharpTestCompiler.Compile(sources.Select((s, i) => new TestSource($"XwCombo{i}.cs", Head + s)).ToArray());

        private static void AssertOk(CompileResult r) =>
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));

        /// <summary>コンパイルして、書き換えたあとの全部のファイルをつないだもの（エラーがあれば失敗）</summary>
        private static string Lowered(string name, params string[] sources)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusXw_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir,
                    sources.Select((s, i) => new TestSource($"XwCombo{i}.cs", Head + s)).ToArray());
                AssertOk(r);
                return string.Join("\n", sources.Select((s, i) => File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", $"XwCombo{i}.cs"))));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private static int Count(string code, string part) => code.Split(new[] { part }, System.StringSplitOptions.None).Length - 1;

        private const string Fields =
            "public GameObject target; public Texture tex; public VRCUrl url; public VRCUrl[] urls; public Material mat; public int n;\n" +
            "private VRCImageDownloader _loader = new VRCImageDownloader();\n" +
            "private CancellationTokenSource _cts = new CancellationTokenSource();\n";

        private const string Tween = "VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear)";

        private static readonly string EveryKind = @"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwAll : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        await " + Tween + @".ToUniTask();
        var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
        var d = await _loader.DownloadImage(url, mat, this, null).ToUniTask();
        var s = await this.LoadStringAsync(url);
        var q = await this.RequestSerializationAsync();
        n = r.width + (d.Result != null ? 1 : 0) + s.Result.Length + q.byteCount;
        var (a, b, c, e) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), _loader.DownloadImage(url, mat, this, null).ToUniTask(),
            this.LoadStringAsync(url), this.RequestSerializationAsync());
        int i = await UniTask.WhenAny(" + Tween + @".ToUniTask(), this.LoadStringAsync(url, _cts.Token), this.RequestSerializationAsync(_cts.Token));
        n += a.width + i + c.Result.Length + e.byteCount;
    }
}";

        [Test]
        public void EveryKindInOneMethodAndOneWhenAll() => AssertOk(Compile(EveryKind));

        /// <summary>アップロード用のビルド（UNITY_EDITOR なし。#273）でも、同じに書き換わってコンパイルできる</summary>
        [Test]
        public void EveryKindCompilesForTheUploadBuild() =>
            AssertOk(UdonSharpTestCompiler.Compile(CompileVariantTests.UploadBuild, new TestSource("XwCombo0.cs", Head + EveryKind)));

        /// <summary>partial のほかの部分・派生クラスのファイルに書いた、#290 の待ちのエラーは、そのファイルの行を指す</summary>
        [Test]
        public void ErrorsInAnotherPartOrADerivedClassPointToTheirFiles()
        {
            CompileResult r = Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public partial class XwErr : UdonSharpBehaviour
{
" + Fields + @"
    public UdonSharpBehaviour other;
}",
@"
public partial class XwErr
{
    async UniTask Run()
    {
        await UniTask.Yield();
        this.LoadStringAsync(url).Forget();
    }
}",
@"
public class XwErrDerived : XwErr
{
    async UniTask Go()
    {
        await UniTask.Yield();
        await other.LoadStringAsync(url);
    }
}",
@"
public class XwErrAuto : UdonSharpBehaviour
{
    public VRCUrl url;
    async UniTask Go()
    {
        await UniTask.Yield();
        await this.RequestSerializationAsync();
    }
}");
            string all = string.Join("\n", r.Diagnostics);
            // 1〜11 行目は using、12 行目は空、クラスは 13 行目から
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error") && d.Contains("XwCombo1.cs(18,") && d.Contains("LoadStringAsync")), all);
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error") && d.Contains("XwCombo2.cs(18,") && d.Contains("LoadStringAsync")), all);
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error") && d.Contains("XwCombo3.cs(19,") && d.Contains("Manual")), all);
        }

        [Test]
        public void InsideLoopsIfAndSwitch()
        {
            AssertOk(Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwFlow : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        for (int i = 0; i < urls.Length; i++)
        {
            var s = await this.LoadStringAsync(urls[i], _cts.Token);
            if (s.Error != null) continue;
            n += s.Result.Length;
            if (_cts.IsCancellationRequested) break;
        }
        foreach (VRCUrl u in urls)
            await this.LoadStringAsync(u);
        while (n < 10)
        {
            switch (n % 4)
            {
                case 0: await " + Tween + @".ToUniTask(_cts.Token); break;
                case 1: await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); break;
                case 2: var q = await this.RequestSerializationAsync(); n += q.byteCount; break;
                default: await _loader.DownloadImage(url, mat, this, null).ToUniTask(); break;
            }
            n++;
        }
        do { await this.RequestSerializationAsync(destroyCancellationToken); } while (n++ < 20);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, destroyCancellationToken);
        cts.CancelAfter(1000);
        var last = await this.LoadStringAsync(url, cts.Token);
        n += last.Result.Length;
    }
}"));
        }

        [Test]
        public void ValuesThroughAsyncMethodsAndTokensThroughParameters()
        {
            AssertOk(Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwChain : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        string a = await Get(url, _cts.Token);
        int w = await Width(destroyCancellationToken);
        SerializationResult r = await Save(CancellationToken.None);
        n = a.Length + w + r.byteCount;
    }
    async UniTask<string> Get(VRCUrl u, CancellationToken token)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        var d = await this.LoadStringAsync(u, cts.Token);
        return d.Result;
    }
    async UniTask<int> Width(CancellationToken token)
    {
        var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(token);
        return r.width;
    }
    async UniTask<SerializationResult> Save(CancellationToken token) { return await this.RequestSerializationAsync(token); }
}"));
        }

        [Test]
        public void AsyncVoidEventsAndOverrides()
        {
            AssertOk(Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwEvents : UdonSharpBehaviour
{
" + Fields + @"
    public override async void Interact()
    {
        var s = await this.LoadStringAsync(url);
        n = s.Result.Length;
        await this.RequestSerializationAsync();
    }
    public override void OnStringLoadSuccess(IVRCStringDownload result) { n++; }
    public override void OnPostSerialization(SerializationResult result) { n += result.byteCount; }
}"));
        }

        [Test]
        public void PartialClassWithTheEventsInAnotherFile()
        {
            AssertOk(Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public partial class XwPart : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { Run().Forget(); }
    public override void OnStringLoadSuccess(IVRCStringDownload result) { n++; }
    public override void OnImageLoadError(IVRCImageDownload result) { n--; }
}",
@"
public partial class XwPart
{
    async UniTask Run()
    {
        var t = await this.LoadStringAsync(url, _cts.Token);
        var d = await _loader.DownloadImage(url, mat, this, null).ToUniTask();
        var q = await this.RequestSerializationAsync();
        var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
        n = t.Result.Length + q.byteCount + r.width;
    }
    public override void OnPostSerialization(SerializationResult result) { n += result.byteCount; }
}"));
        }

        [Test]
        public void PartialClassWaitingInEveryPart()
        {
            string code = Lowered(nameof(PartialClassWaitingInEveryPart), @"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public partial class XwPart2 : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { A().Forget(); B().Forget(); }
    async UniTask A()
    {
        var s = await this.LoadStringAsync(url, _cts.Token);
        await this.RequestSerializationAsync(_cts.Token);
        await " + Tween + @".ToUniTask();
        var c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        if (!c.IsCancellationRequested) n = s.Result.Length;
    }
}",
@"
public partial class XwPart2
{
    async UniTask B()
    {
        var s = await this.LoadStringAsync(url, _cts.Token);
        await this.RequestSerializationAsync(_cts.Token);
        await " + Tween + @".ToUniTask();
        await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token);
        var c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        c.CancelAfter(10);
        if (!c.IsCancellationRequested) n += s.Result.Length;
    }
}");
            // 補助メソッド・生成するイベントは、partial のどれか 1 つにだけ置く
            Assert.That(Count(code, "bool __co_tkl_XwPart2("), Is.EqualTo(1), code);
            Assert.That(Count(code, "int[][] __co_tka_XwPart2("), Is.EqualTo(1), code);
            Assert.That(Count(code, "void OnStringLoadSuccess("), Is.EqualTo(1), code);
            Assert.That(Count(code, "void OnPostSerialization("), Is.EqualTo(1), code);
        }

        [Test]
        public void PartialClassWithAUniTaskFieldInAnotherPart()
        {
            AssertOk(Compile(@"
public partial class XwPart3 : UdonSharpBehaviour
{
" + Fields + @"
    private UniTask<IVRCStringDownload> _t;
    private UniTask<int> _u;
    void Start() { _t = this.LoadStringAsync(url); _u = Add(1); Run().Forget(); }
}",
@"
public partial class XwPart3
{
    async UniTask<int> Add(int a) { await UniTask.Yield(); return a + 1; }
    async UniTask Run()
    {
        var s = await _t;
        int u = await _u;
        n = s.Result.Length + u;
    }
}"));
        }

        [Test]
        public void ThreeLevelsOfInheritanceWithAnAbstractBase()
        {
            AssertOk(Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public abstract class XwBase : UdonSharpBehaviour
{
" + Fields + @"
    public override void OnPostSerialization(SerializationResult result) { n++; }
    protected async UniTask Save() { await this.RequestSerializationAsync(_cts.Token); }
}",
@"
public class XwMiddle : XwBase
{
    protected async UniTask Load()
    {
        var s = await this.LoadStringAsync(url);
        await Save();
        n = s.Result.Length;
    }
}",
@"
public class XwLeaf : XwMiddle
{
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        await Load();
        await this.RequestSerializationAsync();
        var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
        await " + Tween + @".ToUniTask();
        n += r.width;
    }
    public override void OnStringLoadError(IVRCStringDownload result) { n = -1; }
}"));
        }

        [Test]
        public void InANamespaceWithQualifiedNames()
        {
            AssertOk(Compile(@"
namespace Xw.Inner
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class XwNs : UdonSharpBehaviour
    {
        public Texture tex; public VRCUrl url; public int n; public GameObject target;
        void Start() { Run().Forget(); }
        async global::Cysharp.Threading.Tasks.UniTask Run()
        {
            var r = await global::VRC.SDK3.Rendering.VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
            var s = await this.LoadStringAsync(url, global::System.Threading.CancellationToken.None);
            var q = await this.RequestSerializationAsync();
            await global::VRC.SDK3.Components.VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear).ToUniTask();
            n = r.width + s.Result.Length + q.byteCount;
        }
    }
}"));
        }

        [Test]
        public void StaticCallFormOfTheExtensionMethods()
        {
            CompileResult r = Compile(@"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwStatic : UdonSharpBehaviour
{
" + Fields + @"
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        var r = await UdonSharpPlusUniTaskExtensions.ToUniTask(VRCAsyncGPUReadback.Request(tex, 0, this));
        var s = await UdonSharpPlusUniTaskExtensions.LoadStringAsync(this, url);
        var q = await UdonSharpPlusUniTaskExtensions.RequestSerializationAsync(this);
        n = r.width + s.Result.Length + q.byteCount;
    }
}");
            TestContext.WriteLine(string.Join("\n", r.Diagnostics));
            AssertOk(r);
        }

        [Test]
        public void TokenMembersUsedWithoutTheWordInAnotherPartOrADerivedClass()
        {
            AssertOk(Compile(@"
public partial class XwTokPart : UdonSharpBehaviour
{
    protected CancellationTokenSource _cts = new CancellationTokenSource();
    public int n;
}",
@"
public partial class XwTokPart
{
    public void Stop() { _cts.Cancel(); n = _cts.IsCancellationRequested ? 1 : 0; }
}",
@"
public class XwTokDerived : XwTokPart
{
    public void Later() { _cts.CancelAfter(100); if (_cts.Token.IsCancellationRequested) n = 2; }
}"));
        }

        [Test]
        public void AUniTaskFieldOfTheBaseClassAwaitedInADerivedClass()
        {
            AssertOk(Compile(@"
public class XwFieldBase : UdonSharpBehaviour
{
    public VRCUrl url; public int n;
    protected UniTask<IVRCStringDownload> _t;
    protected UniTask<int> _u;
    protected async UniTask<int> Add(int a) { await UniTask.Yield(); return a + 1; }
    public void Begin() { _t = this.LoadStringAsync(url); _u = Add(1); }
}",
@"
public class XwFieldDerived : XwFieldBase
{
    void Start() { Begin(); Run().Forget(); }
    async UniTask Run()
    {
        var s = await _t;
        int u = await _u;
        n = s.Result.Length + u;
    }
}"));
        }

        // ---- 種類を混ぜたときの書き換え（#301） ----

        private static readonly string MixedSource = @"
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class XwMix : UdonSharpBehaviour
{
" + Fields + @"
    private CancellationTokenSource _t2 = new CancellationTokenSource();
    private UniTask<IVRCStringDownload> _fs;
    public override void OnStringLoadSuccess(IVRCStringDownload result) { n++; }
    public override void OnPostSerialization(SerializationResult result) { n += 2; }
    void Start() { Run().Forget(); }
    async UniTask Run()
    {
        var (g, d, s, q) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), _loader.DownloadImage(url, mat, this, null).ToUniTask(),
            this.LoadStringAsync(url), this.RequestSerializationAsync());
        n = g.width + s.Result.Length + q.byteCount;
        var (g2, q2) = await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token), this.RequestSerializationAsync(_t2.Token));
        int i = await UniTask.WhenAny(" + Tween + @".ToUniTask(_cts.Token), _loader.DownloadImage(url, mat, this, null).ToUniTask(), this.LoadStringAsync(url, _t2.Token));
        _fs = this.LoadStringAsync(url, _cts.Token);
        var tg = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
        var (g3, s3) = await UniTask.WhenAll(tg, _fs);
        n += g2.width + q2.byteCount + i + g3.width + s3.Result.Length;
    }
}";

        private static string _mixed;

        /// <summary>MixedSource の書き換え後（4 つのテストで同じものを見るので、1 回だけ書き換える）</summary>
        private static string Mixed => _mixed ?? (_mixed = Lowered("Mixed", MixedSource));

        private static void AssertMatch(string code, string pattern, string what) =>
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(code, pattern), what + "\n" + code);

        /// <summary>種類ごとの完了のイベントは 1 つずつ。自分で書いたもの（OnStringLoadSuccess・OnPostSerialization）は、その先頭で再開する</summary>
        [Test]
        public void MixedKindsGetOneCompletionEventEach()
        {
            string code = Mixed;
            foreach (string ev in new[] { "OnAsyncGpuReadbackComplete", "OnImageLoadSuccess", "OnImageLoadError", "OnStringLoadSuccess", "OnStringLoadError", "OnPostSerialization" })
                Assert.That(Count(code, "void " + ev + "("), Is.EqualTo(1), ev + "\n" + code);
            StringAssert.Contains("OnStringLoadSuccess(IVRCStringDownload result) { __co_slres(result);", code);
            StringAssert.Contains("OnPostSerialization(SerializationResult result) { __co_serres(result);", code);
            StringAssert.Contains("OnAsyncGpuReadbackComplete(global::VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest request) { __co_xres(request);", code);
            StringAssert.Contains("OnImageLoadSuccess(global::VRC.SDK3.Image.IVRCImageDownload result) { __co_xres(result);", code);
            StringAssert.Contains("OnImageLoadError(global::VRC.SDK3.Image.IVRCImageDownload result) { __co_xres(result);", code);
            StringAssert.Contains("OnStringLoadError(global::VRC.SDK3.StringLoading.IVRCStringDownload result) { __co_slres(result);", code);
            // tween は完了のイベントがないので、毎フレーム IsActive を見る
            StringAssert.Contains(".IsActive)", code);
        }

        /// <summary>トークンのない WhenAll は、子ごとに、その種類の終わった条件と完了のイベント（__co_wx）で待つ。文字列・同期は受け取り券を作る</summary>
        [Test]
        public void WhenAllWithoutTokensWaitsForEachChildByItsOwnEvent()
        {
            string code = Mixed;
            AssertMatch(code, @"if \(!\((__xw\d+) != null && !\1\.done\)\) \{ __pc = \d+;\s*continue;\s*\}[^}]*__co_wx\(__s, \1\);", "GPU");
            AssertMatch(code, @"if \(!\((__xw\d+) != null && \1\.State == global::VRC\.SDK3\.Image\.VRCImageDownloadState\.Pending && \1\.Error == global::VRC\.SDK3\.Image\.VRCImageDownloadError\.Unknown\)\) \{ __pc = \d+;\s*continue;\s*\}[^}]*__co_wx\(__s, \1\);", "画像");
            AssertMatch(code, @"(__xw\d+) = __co_sl\(\s*url\);", "文字列の受け取り券");
            AssertMatch(code, @"(__xw\d+) = __co_ser\(\);", "同期の受け取り券");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"if \(!\((__xw\d+)\[1\] == null\)\) \{ __pc = \d+;\s*continue;\s*\}[^}]*__co_wx\(__s, \1\);").Count, Is.GreaterThanOrEqualTo(2), "文字列・同期の券\n" + code);
        }

        /// <summary>トークンつきの子がある WhenAll・WhenAny は、毎フレーム、まだ終わっていない子の、その子のトークンを見る（子ごとに違うトークン）</summary>
        [Test]
        public void TokenChildrenEachCheckTheirOwnToken()
        {
            string code = Mixed;
            var cts = System.Text.RegularExpressions.Regex.Matches(code, @"(__ct\d+) = \(_cts\);").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
            var t2 = System.Text.RegularExpressions.Regex.Matches(code, @"(__ct\d+) = \(_t2\);").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.That(cts, Is.Not.Empty, code);
            Assert.That(t2, Is.Not.Empty, code);
            // WhenAll：GPU の子は _cts、同期の子は _t2 を見る
            Assert.That(cts.Any(c => System.Text.RegularExpressions.Regex.IsMatch(code, @"if \((__xw\d+) != null && !\1\.done\) if \(!\(" + c + " == null")), "GPU の子の _cts\n" + code);
            Assert.That(t2.Any(c => System.Text.RegularExpressions.Regex.IsMatch(code, @"if \((__xw\d+)\[1\] == null\) if \(!\(" + c + " == null")), "同期・文字列の子の _t2\n" + code);
            // WhenAny：tween の子は _cts を見る。トークンのない画像の子は見ない
            Assert.That(cts.Any(c => System.Text.RegularExpressions.Regex.IsMatch(code, @"if \((__xw\d+)\.IsActive\) if \(!\(" + c + " == null")), "tween の子の _cts\n" + code);
            Assert.That(code, Does.Not.Match(@"VRCImageDownloadError\.Unknown\) if \(!\("), "トークンのない画像の子\n" + code);
            // 止まったら __co_tk（待っている親も終える）
            StringAssert.Contains("__co_tk(__s);", code);
        }

        /// <summary>WhenAny は、子の順に、それぞれの種類の終わった条件で番号を選ぶ</summary>
        [Test]
        public void WhenAnyPicksTheIndexByEachKindsCondition()
        {
            AssertMatch(Mixed, @"(__wi\d+) = !\((__xw\d+)\.IsActive\) \? 0 : !\((__xw\d+) != null && \3\.State == global::VRC\.SDK3\.Image\.VRCImageDownloadState\.Pending && \3\.Error == global::VRC\.SDK3\.Image\.VRCImageDownloadError\.Unknown\) \? 1 : !\((__xw\d+)\[1\] == null\) \? 2 : -1;", "WhenAny");
        }

        /// <summary>UniTask の変数・フィールドに入れた種類の違う待ちを、WhenAll でまとめて待つ。トークンつきのフィールドは、トークンを 名前__ct に持つ</summary>
        [Test]
        public void VariablesAndFieldsOfDifferentKindsKeepTheirTokens()
        {
            string code = Mixed;
            StringAssert.Contains("private object[] _fs;", code);
            StringAssert.Contains("private int[][] _fs__ct;", code);
            AssertMatch(code, @"_fs = __co_sl\(url\);\s*_fs__ct = \(_cts\);", "フィールドに入れるときにトークンも");
            AssertMatch(code, @"\(tg != null && !tg\.done\) \|\| \(_fs\[1\] == null\)", "WhenAll の条件");
            AssertMatch(code, @"if \(_fs\[1\] == null\) if \(!\(_fs__ct == null", "フィールドのトークン");
            Assert.That(code, Does.Not.Contain("tg__ct"), "トークンのない変数には、トークンの変数を作らない\n" + code);
        }
    }
}
