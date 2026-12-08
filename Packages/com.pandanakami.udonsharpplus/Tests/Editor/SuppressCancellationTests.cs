using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await X.SuppressCancellationThrow()（#304）：キャンセルされても止まらず、キャンセルされたかを値で受け取る形の書き換え。動きは FeatureTests のパネルで見る
    /// </summary>
    public class SuppressCancellationTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\n"
                                    + "using VRC.SDK3.Rendering;\nusing VRC.SDK3.Image;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDK3.Components;\nusing VRC.Udon.Common;\n";

        // ScUse.cs の 1〜11 行目は using、12 行目は属性、13 行目はクラス、14 行目は {。本体は 15 行目から
        private const int BodyLine = 15;

        private static string Source(string body) => Head + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic class ScUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private const string Fields = "private CancellationTokenSource _cts = new CancellationTokenSource();\npublic bool flag; public int n;\n"
                                      + "public Texture tex; public VRCUrl url; public GameObject target;\n"
                                      + "async UniTask Child(CancellationToken t) { await UniTask.Delay(1000, cancellationToken: t); }\n"
                                      + "async UniTask<int> Value(CancellationToken t) { await UniTask.Yield(t); return 3; }\n";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("ScUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"ScUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusSuppress_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("ScUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "ScUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        /// <summary>トークンを渡せる待ちと、async メソッドの呼び出しに付けた形が、全部 U# でコンパイルできる</summary>
        [Test]
        public void AllFormsCompile()
        {
            string code = Lowered(nameof(AllFormsCompile), Fields +
                "async UniTask Run()\n{\n" +
                "    bool a = await UniTask.Delay(1000, cancellationToken: _cts.Token).SuppressCancellationThrow();\n" +
                "    bool b = await UniTask.Yield(_cts.Token).SuppressCancellationThrow();\n" +
                "    bool c = await UniTask.DelayFrame(3, cancellationToken: _cts.Token).SuppressCancellationThrow();\n" +
                "    bool d = await UniTask.WaitUntil(() => flag, cancellationToken: _cts.Token).SuppressCancellationThrow();\n" +
                "    var (e, s) = await this.LoadStringAsync(url, _cts.Token).SuppressCancellationThrow();\n" +
                "    var g = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(_cts.Token).SuppressCancellationThrow();\n" +
                "    if (!g.IsCanceled) n = g.Result.width;\n" +
                "    bool h = await VRCTween.TweenPosition(target, Vector3.zero, 1f, VRCTweenEase.Linear).ToUniTask(_cts.Token).SuppressCancellationThrow();\n" +
                "    var (i, r) = await this.RequestSerializationAsync(_cts.Token).SuppressCancellationThrow();\n" +
                "    bool j = await Child(_cts.Token).SuppressCancellationThrow();\n" +
                "    var (k, v) = await Value(_cts.Token).SuppressCancellationThrow();\n" +
                "    await Child(_cts.Token).SuppressCancellationThrow();\n" +
                "    flag = await UniTask.Delay(10, cancellationToken: _cts.Token).SuppressCancellationThrow();\n" +
                "    n = a && b && c && d && e && h && i && j && k && s != null && r.success ? v : 0;\n" +
                "}");
            StringAssert.DoesNotContain("SuppressCancellationThrow", code);
        }

        /// <summary>async メソッドの子：待つ前に印を付け（__co_sx）、子がキャンセルで終わったかを再開したあとに読む（__co_cx）。値はキャンセルなら既定の値</summary>
        [Test]
        public void AChildIsMarkedAndRead()
        {
            string code = Lowered(nameof(AChildIsMarkedAndRead), Fields +
                "async UniTask Run() { var (k, v) = await Value(_cts.Token).SuppressCancellationThrow(); n = k ? -1 : v; }");
            StringAssert.Contains("__co_sx(__s)", code);
            StringAssert.Contains("__co_cx(__s)", code);
            StringAssert.Contains("default(int)", code);
            // 印を付けた親は、子がキャンセルで終わっても終わらずに再開する
            StringAssert.Contains("if (ph[12] != 0) ph[13] = 1; else { ph[11] = 1; s = p; continue; }", code);
        }

        /// <summary>トークンつきの待ち：キャンセルの確かめは、コルーチンを終えるかわりに、印を立てて待ちを抜ける</summary>
        [Test]
        public void AWaitBreaksOutInsteadOfEnding()
        {
            string code = Lowered(nameof(AWaitBreaksOutInsteadOfEnding), Fields +
                "async UniTask Run() { bool a = await UniTask.Delay(1000, cancellationToken: _cts.Token).SuppressCancellationThrow(); flag = a; }");
            // 状態機械の形：break は、待ちを囲む do { } while (false) の後ろ（a = __cx0 の位置）へ飛ぶ
            int start = code.IndexOf("private void __co_Run_", System.StringComparison.Ordinal);
            string run = code.Substring(start, code.IndexOf("\n", start, System.StringComparison.Ordinal) - start);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(run, @"\{ __cx0 = true; \{ __pc = (\d+); continue; \} \}").Count, Is.EqualTo(2), run);
            StringAssert.Contains("a = __cx0;", run);
            StringAssert.DoesNotContain("__co_tk(__s)", run);
        }

        [Test]
        public void WhenAllAndVariablesAreErrors()
        {
            AssertError(Fields + "async UniTask Run() { bool a = await UniTask.WhenAll(Child(_cts.Token), Child(_cts.Token)).SuppressCancellationThrow(); }",
                "SuppressCancellationThrow()", BodyLine + 5);
            AssertError(Fields + "async UniTask Run() { UniTask t = Child(_cts.Token); bool a = await t.SuppressCancellationThrow(); }",
                "SuppressCancellationThrow()", BodyLine + 5);
        }
    }
}
