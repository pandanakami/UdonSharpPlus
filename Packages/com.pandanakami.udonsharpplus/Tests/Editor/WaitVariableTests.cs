using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// UniTask の変数・フィールドに、UniTask.Delay・DelayFrame・NextFrame・WaitUntil・WaitWhile を入れる（#312）。
    /// 待ちを包む async メソッド（__uw_クラス_種類）を足して、その呼び出しに置き換える。動き（フレーム・順番）は FeatureTests のパネル（WaitVariableRunner）で見る
    /// </summary>
    public class WaitVariableTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\n";

        // WvUse.cs の 1〜5 行目は using、6 行目はクラス、7 行目は {。本体は 8 行目から
        private const int BodyLine = 8;

        private static string Source(string body) => Head + "public class WvUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("WvUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"WvUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, params TestSource[] sources)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusWaitVar_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, sources);
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
                return string.Join("\n", sources.Select(s => File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", s.FileName))));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private static string Lowered(string name, string body) => Lowered(name, new TestSource("WvUse.cs", Source(body)));

        [Test]
        public void EveryWaitCanBeStoredInAVariable()
        {
            string code = Lowered(nameof(EveryWaitCanBeStoredInAVariable), "public int n; public bool ready;\n" +
                "bool Ready() { return ready; }\n" +
                "async UniTask A() { await UniTask.DelayFrame(2); }\n" +
                "public async UniTask Run() {\n" +
                "    int k = 3;\n" +
                "    var f = UniTask.DelayFrame(k + 1);\n" +
                "    UniTask x = UniTask.NextFrame();\n" +
                "    var d = UniTask.Delay(500);\n" +
                "    var s = UniTask.Delay(TimeSpan.FromSeconds(1.5), ignoreTimeScale: true);\n" +
                "    var r = UniTask.Delay(100, DelayType.Realtime);\n" +
                "    var u = UniTask.WaitUntil(() => n > k);\n" +
                "    var w = UniTask.WaitWhile(Ready);\n" +
                "    await f;\n" +
                "    await UniTask.WhenAll(x, d, s, A());\n" +
                "    int i = await UniTask.WhenAny(r, u, w);\n" +
                "    x = UniTask.DelayFrame(2);\n" +
                "    x.Forget();\n" +
                "    x = A();\n" +
                "    await x;\n" +
                "    n = i;\n}");
            Assert.That(code, Does.Not.Contain("UniTask"));
            Assert.That(code, Does.Contain("__uw_WvUse_DelayFrame").And.Contain("__uw_WvUse_NextFrame")
                .And.Contain("__uw_WvUse_Delay").And.Contain("__uw_WvUse_DelayRealtime")
                .And.Contain("__uw_WvUse_WaitUntil").And.Contain("__uw_WvUse_WaitWhile"), "種類ごとに、待ちを包むメソッドを 1 つ足す");
        }

        [Test]
        public void WaitsCanBeStoredInFieldsAcrossClasses()
        {
            // 基底クラスのフィールドに、派生クラスで入れて、基底で待つ（#301 と同じ組）
            string code = Lowered(nameof(WaitsCanBeStoredInFieldsAcrossClasses),
                new TestSource("WvBase.cs", Head + "public class WvBase : UdonSharpBehaviour\n{\nprotected UniTask _t;\npublic int n;\npublic async UniTask Wait() { await _t; n++; }\n}"),
                new TestSource("WvDerived.cs", Head + "public class WvDerived : WvBase\n{\npublic bool ready;\npublic void Begin() { _t = UniTask.WaitUntil(() => ready); }\npublic void Later() { _t = UniTask.Delay(200); }\n}"));
            Assert.That(code, Does.Not.Contain("UniTask"));
            Assert.That(code, Does.Contain("__uw_WvDerived_WaitUntil").And.Contain("__uw_WvDerived_Delay"));
        }

        [Test]
        public void PartialClassesGetTheirOwnHelpers()
        {
            // partial のそれぞれの部分が待ちを入れても、足すメソッドの名前は重ならない
            string code = Lowered(nameof(PartialClassesGetTheirOwnHelpers),
                new TestSource("WvPart.cs", Head + "public partial class WvPart : UdonSharpBehaviour\n{\nprivate UniTask _t;\npublic void A() { _t = UniTask.DelayFrame(2); }\npublic async UniTask Wait() { await _t; }\n}"),
                new TestSource("WvPart.More.cs", Head + "public partial class WvPart\n{\npublic void B() { _t = UniTask.DelayFrame(3); }\n}"));
            Assert.That(code, Does.Not.Contain("UniTask"));
        }

        [Test]
        public void TokensAreKept()
        {
            string code = Lowered(nameof(TokensAreKept), "private CancellationTokenSource _cts = new CancellationTokenSource(); public int n;\n" +
                "public async UniTask Run() {\n" +
                "    var a = UniTask.Delay(5000, cancellationToken: _cts.Token);\n" +
                "    var b = UniTask.DelayFrame(3, cancellationToken: destroyCancellationToken);\n" +
                "    var c = UniTask.WaitUntil(() => n > 0, cancellationToken: _cts.Token);\n" +
                "    var e = UniTask.Yield(_cts.Token);\n" +
                "    await UniTask.WhenAll(a, b, c, e);\n}");
            Assert.That(code, Does.Contain("__uw_WvUse_DelayT").And.Contain("__uw_WvUse_WaitUntilT").And.Contain("__uw_WvUse_NextFrameT"),
                "止まるトークンを渡したものは、トークンを受け取るメソッドにする");
            Assert.That(code, Does.Contain("__uw_WvUse_DelayFrame(").And.Not.Contain("__uw_WvUse_DelayFrameT"), "止まらないトークンは、渡さないのと同じ");
        }

        [Test]
        public void LinesStayTheSame()
        {
            // 複数の行に書いた待ちを置き換えても、あとの行のエラーの位置は変わらない
            AssertError("public int n;\npublic async UniTask Run() {\n    var u = UniTask.WaitUntil(\n        () => n > 0);\n    System.IO.File.Exists(\"x\");\n    await u;\n}",
                "File", BodyLine + 4);
        }

        [Test]
        public void FormsThatCannotBeStoredAreErrors()
        {
            AssertError("public bool scaled;\npublic async UniTask Run() { UniTask t = UniTask.Delay(100, ignoreTimeScale: scaled); await t; }",
                "UniTask の変数に入れられるのは、async メソッドの呼び出し・X.ToUniTask()・UniTask.Delay などの待ちだけです", BodyLine + 1);
            AssertError("public async UniTask Run() { UniTask t = UniTask.Delay(TimeSpan.Zero); await t; }",
                "UniTask の変数に入れられるのは", BodyLine);
        }
    }
}
