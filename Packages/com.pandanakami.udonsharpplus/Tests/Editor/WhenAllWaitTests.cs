using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// UniTask.WhenAll・WhenAny の引数に、UniTask.Delay・DelayFrame・Yield・NextFrame・WaitUntil・WaitWhile をそのまま書く（#311）。
    /// 待ちの子はコルーチンを始めず、WhenAll・WhenAny が毎フレーム見る条件になる。動き（フレーム・順番）は FeatureTests のパネル（WhenAllWaitRunner）で見る
    /// </summary>
    public class WhenAllWaitTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\n";

        // WawUse.cs の 1〜5 行目は using、6 行目はクラス、7 行目は {。本体は 8 行目から
        private const int BodyLine = 8;

        private static string Source(string body) => Head + "public class WawUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("WawUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"WawUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusWhenAllWait_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("WawUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "WawUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Children = "async UniTask A() { await UniTask.DelayFrame(2); }\nasync UniTask<int> Add(int x) { await UniTask.Yield(); return x + 1; }\n";

        [Test]
        public void EveryWaitCanBeListedInWhenAll()
        {
            string code = Lowered(nameof(EveryWaitCanBeListedInWhenAll), "public int n; public bool ready;\n" + Children +
                "bool Ready() { return ready; }\n" +
                "public async UniTask Run() {\n" +
                "    await UniTask.WhenAll(A(), UniTask.DelayFrame(1));\n" +
                "    await UniTask.WhenAll(UniTask.NextFrame(), UniTask.DelayFrame(n + 3));\n" +
                "    await UniTask.WhenAll(A(), UniTask.Delay(500), UniTask.Delay(TimeSpan.FromSeconds(1.5)), UniTask.Delay(250, ignoreTimeScale: true), UniTask.Delay(100, DelayType.Realtime));\n" +
                "    await UniTask.WhenAll(\n        A(),\n        UniTask.WaitUntil(() => n > 2),\n        UniTask.WaitWhile(Ready)\n    );\n" +
                "    await UniTask.WhenAll(Add(1), UniTask.DelayFrame(1));\n" +
                "    n = 9;\n}");
            Assert.That(code, Does.Not.Contain("UniTask").And.Not.Contain("WhenAll"));
            Assert.That(code, Does.Contain("UnityEngine.Time.frameCount;"), "待ち始めたフレームを取る");
            Assert.That(code, Does.Contain("UnityEngine.Mathf.Max((n + 3), 1)"), "DelayFrame は n フレーム（0 以下は 1）");
            Assert.That(code, Does.Contain("UnityEngine.Time.time + ((500) / 1000f)"), "Delay の期限（Time.time）");
            Assert.That(code, Does.Contain("UnityEngine.Time.time + ((float)(1.5))"), "TimeSpan.FromSeconds");
            Assert.That(code, Does.Contain("UnityEngine.Time.realtimeSinceStartup + ((250) / 1000f)"), "ignoreTimeScale は実時間");
            Assert.That(code, Does.Contain("UnityEngine.Time.realtimeSinceStartup + ((100) / 1000f)"), "DelayType.Realtime は実時間");
            Assert.That(code, Does.Contain("&& (n > 2)) __wv").And.Contain("&& !(Ready())) __wv"), "WaitUntil・WaitWhile は、条件が成り立った（外れた）ら印を立てる");
        }

        [Test]
        public void EveryWaitCanBeListedInWhenAny()
        {
            string code = Lowered(nameof(EveryWaitCanBeListedInWhenAny), "public int n; public bool ready;\n" + Children +
                "public async UniTask Run() {\n" +
                "    int i = await UniTask.WhenAny(A(), UniTask.Delay(1000));\n" +
                "    int j = await UniTask.WhenAny(UniTask.WaitUntil(() => ready), UniTask.DelayFrame(30), UniTask.NextFrame());\n" +
                "    var (left, r) = await UniTask.WhenAny(Add(1), UniTask.Delay(100));\n" +
                "    n = i * 10 + j + (left ? r : 0);\n}");
            Assert.That(code, Does.Not.Contain("UniTask").And.Not.Contain("WhenAny"));
            Assert.That(code, Does.Contain("&& (ready)) __wv"));
        }

        [Test]
        public void WaitsCanBeMixedWithToUniTaskAndVariables()
        {
            Lowered(nameof(WaitsCanBeMixedWithToUniTaskAndVariables), "public GameObject target; public int n;\n" + Children +
                "public async UniTask Run() {\n" +
                "    UniTask t = A();\n" +
                "    var h = VRC.SDK3.Components.VRCTween.TweenPosition(target, Vector3.zero, 0.5f, VRC.SDK3.Components.VRCTweenEase.Linear);\n" +
                "    await UniTask.WhenAll(t, h.ToUniTask(), UniTask.DelayFrame(5));\n" +
                "    int i = await UniTask.WhenAny(h.ToUniTask(), UniTask.Delay(2000));\n" +
                "    n = i;\n}");
        }

        [Test]
        public void TokensOfWaitsStopTheGroup()
        {
            string code = Lowered(nameof(TokensOfWaitsStopTheGroup), "private CancellationTokenSource _cts = new CancellationTokenSource(); public int n;\n" + Children +
                "public async UniTask Run() {\n" +
                "    await UniTask.WhenAll(A(), UniTask.Delay(500, cancellationToken: _cts.Token), UniTask.DelayFrame(3, cancellationToken: destroyCancellationToken));\n" +
                "    int i = await UniTask.WhenAny(UniTask.WaitUntil(() => n > 0, cancellationToken: _cts.Token), UniTask.Yield(_cts.Token));\n" +
                "    n = i;\n}");
            Assert.That(code, Does.Not.Contain("UniTask"));
            // 止まるトークンを渡したものだけ、トークンの変数を作る（destroyCancellationToken は止まらない）
            Assert.That(Regex.Matches(code, @"int\[\]\[\] __ct\d+ = ").Count, Is.EqualTo(3), code);
            Assert.That(code, Does.Contain("__co_tk(__s);"), "止まったら、そのコルーチンを終える");
        }

        [Test]
        public void ErrorsForWaitsThatCannotBeListed()
        {
            // WaitUntil の条件は、文の await のトークンつきと同じく、式のラムダかメソッドの名前だけ
            AssertError(Children + "public async UniTask Run() { await UniTask.WhenAll(A(), UniTask.WaitUntil(() => { return true; })); }",
                "WhenAll・WhenAny に並べる WaitUntil・WaitWhile の条件は", BodyLine + 2);
            // 待ちでない UniTask は、今までどおりエラー（UniTask.Yield() は YieldAwaitable を返すので、本物の C# でも WhenAll に並べられない）
            AssertError(Children + "public async UniTask Run() { await UniTask.WhenAll(A(), UniTask.CompletedTask); }",
                "UniTask.WhenAll は、async メソッドの呼び出し・", BodyLine + 2);
        }
    }
}
