using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// async メソッドの中の try { } catch (OperationCanceledException) { }（#305）：キャンセルを catch で受け止める形の書き換え。動きは FeatureTests のパネルで見る
    /// </summary>
    public class TryCatchCancellationTests
    {
        private const string Head = "using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\n"
                                    + "using VRC.SDK3.Rendering;\nusing VRC.SDK3.Image;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDK3.Components;\nusing VRC.Udon.Common;\n";

        // TcUse.cs の 1〜11 行目は using、12 行目は属性、13 行目はクラス、14 行目は {。本体は 15 行目から
        private const int BodyLine = 15;

        private static string Source(string body) => Head + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic class TcUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        // Fields は 5 行（本体の 15〜19 行目）。テストの本文は 20 行目から
        private const string Fields = "private CancellationTokenSource _cts = new CancellationTokenSource();\npublic bool flag; public int n;\n"
                                      + "public VRCUrl url; public GameObject target;\n"
                                      + "async UniTask Child(CancellationToken t) { await UniTask.Delay(1000, cancellationToken: t); }\n"
                                      + "async UniTask<int> Value(CancellationToken t) { await UniTask.Yield(t); return 3; }\n";

        private const int TestLine = BodyLine + 5;

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("TcUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"TcUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusTryCatch_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("TcUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TcUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        /// <summary>いろいろな形の try / catch が、全部 U# でコンパイルできる（try・throw は残らない）</summary>
        [Test]
        public void AllFormsCompile()
        {
            string code = Lowered(nameof(AllFormsCompile), Fields +
                "async UniTask Run()\n{\n" +
                "    try { await UniTask.Delay(1000, cancellationToken: _cts.Token); n = 1; } catch (OperationCanceledException) { n = 2; }\n" +
                "    try { await Child(_cts.Token); int v = await Value(_cts.Token); n = v; } catch (OperationCanceledException) { n = -1; }\n" +
                "    try\n    {\n        for (int i = 0; i < 3; i++)\n            while (flag) { n++; _cts.Token.ThrowIfCancellationRequested(); if (n > 5) break; }\n" +
                "        for (int i = 0; i < 3; i++) { await UniTask.Yield(_cts.Token); n += i; }\n    }\n    catch (OperationCanceledException) { n = 0; }\n" +
                "    try { try { await Child(_cts.Token); } catch (OperationCanceledException) { n = 3; throw; } } catch (OperationCanceledException) { await UniTask.Yield(); n = 4; }\n" +
                "    try { n = 5; } catch (OperationCanceledException) { n = 6; }\n" +
                "    try { var (c, s) = await this.LoadStringAsync(url, _cts.Token).SuppressCancellationThrow(); flag = c; } catch (OperationCanceledException e) { n = 7; }\n" +
                "    try { await Child(_cts.Token); } catch (OperationCanceledException) { throw; }\n" +
                "}");
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(code, @"\btry\b|\bcatch\b"), Is.False, code);
            StringAssert.DoesNotContain("throw", code);
            StringAssert.DoesNotContain("OperationCanceledException", code);
        }

        /// <summary>
        /// 同じ名前のローカル変数（try と catch・2 つの try・ループの中）、switch との組み合わせ（case の中の try・try の中の when のパターンの switch）、
        /// try・catch の中の break・continue・return も、U# でコンパイルできる
        /// </summary>
        [Test]
        public void NamesSwitchesAndJumpsCompile()
        {
            string code = Lowered(nameof(NamesSwitchesAndJumpsCompile), Fields +
                "async UniTask Run()\n{\n" +
                "    try { int x = 1; await Child(_cts.Token); n = x; } catch (OperationCanceledException) { int x = 2; await UniTask.Yield(); n = x; }\n" +
                "    try { var x = 3; await UniTask.Yield(_cts.Token); n += x; } catch (OperationCanceledException) { var y = 4; n += y; int.TryParse(\"5\", out var p); n += p; }\n" +
                "    try { int.TryParse(\"6\", out var p); await Child(_cts.Token); n += p; } catch (OperationCanceledException) { int.TryParse(\"7\", out int p); n += p; }\n" +
                "    for (int i = 0; i < 3; i++) { try { int k = i; await Child(_cts.Token); n += k; } catch (OperationCanceledException) { int k = -i; n += k; } }\n" +
                "    switch (n) { case 0: try { await Child(_cts.Token); } catch (OperationCanceledException) { n = 1; } break; case 1: break;" +
                " default: try { n++; _cts.Token.ThrowIfCancellationRequested(); } catch (OperationCanceledException) { n = 2; } break; }\n" +
                "    try { switch (n) { case var q when q > 3: await Child(_cts.Token); break; case 1: _cts.Token.ThrowIfCancellationRequested(); break;" +
                " default: await UniTask.Delay(10, cancellationToken: _cts.Token); break; } } catch (OperationCanceledException) { n = 5; }\n" +
                "    while (flag) { try { await Child(_cts.Token); if (n > 3) break; if (n > 2) continue; } catch (OperationCanceledException) { if (n > 1) break; continue; } n++; }\n" +
                "}\n" +
                "async UniTask<int> Ret() { try { await Child(_cts.Token); if (flag) return 1; } catch (OperationCanceledException) { return 2; } return 3; }");
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(code, @"\btry\b|\bcatch\b"), Is.False, code);
            StringAssert.DoesNotContain("throw", code);
            StringAssert.DoesNotContain("OperationCanceledException", code);
        }

        /// <summary>本体のキャンセルは catch の位置へ飛び、async メソッドの子は __co_sx で印を付けて __co_cx で読む</summary>
        [Test]
        public void ACancelJumpsToTheCatch()
        {
            string code = Lowered(nameof(ACancelJumpsToTheCatch), Fields +
                "async UniTask Run() { try { await Child(_cts.Token); await UniTask.Delay(10, cancellationToken: _cts.Token); n = 1; } catch (OperationCanceledException) { n = 2; } }");
            int start = code.IndexOf("private void __co_Run_", System.StringComparison.Ordinal);
            string run = code.Substring(start, code.IndexOf("\n", start, System.StringComparison.Ordinal) - start);
            StringAssert.Contains("__co_sx(__s)", run);
            var handler = System.Text.RegularExpressions.Regex.Match(run, @"case (\d+): n = 2;");
            Assert.That(handler.Success, run);
            string jump = "{ __pc = " + handler.Groups[1].Value + "; continue; }";
            // 子のキャンセル（__co_cx）と、Delay の前後の確かめの 2 つ
            Assert.That(System.Text.RegularExpressions.Regex.Matches(run, System.Text.RegularExpressions.Regex.Escape(jump)).Count, Is.EqualTo(3), run);
            // 子のキャンセルを読む if も平らになる：キャンセルでなければ次へ、キャンセルなら catch へ
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(run, @"if \(!\(__co_cx\(__s\)\)\) \{ __pc = \d+; continue; \} " + System.Text.RegularExpressions.Regex.Escape(jump)), run);
            StringAssert.DoesNotContain("__co_tk(__s)", run);
        }

        [Test]
        public void UnsupportedFormsAreErrors()
        {
            string body = "async UniTask Run() { try { await Child(_cts.Token); } ";
            AssertError(Fields + body + "catch (Exception) { } }", "OperationCanceledException だけ", TestLine);
            AssertError(Fields + body + "catch { } }", "OperationCanceledException だけ", TestLine);
            AssertError(Fields + body + "catch (OperationCanceledException) when (flag) { } }", "OperationCanceledException だけ", TestLine);
            AssertError(Fields + body + "catch (OperationCanceledException) { } finally { n = 1; } }", "finally は未対応", TestLine);
            AssertError(Fields + body + "catch (OperationCanceledException e) { Debug.Log(e); } }", "catch の変数（e）", TestLine);
            AssertError(Fields + "void Sync() { try { n = 1; } catch (OperationCanceledException) { } }", "async メソッドの中だけ", TestLine);
            AssertError(Fields + "async UniTask Run() { try { await UniTask.WhenAll(Child(_cts.Token), Child(_cts.Token)); } catch (OperationCanceledException) { } }",
                "WhenAll・WhenAny", TestLine);
            AssertError(Fields + "async UniTask Run() { UniTask t = Child(_cts.Token); try { await t; } catch (OperationCanceledException) { } }",
                "WhenAll・WhenAny", TestLine);
        }
    }
}
