using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await h.ToUniTask() で VRCTween を待つ（#232）：終わるはずの時刻に確かめる待ちへの書き換えと、tween を止める呼び出しの書き換え。
    /// 動きは FeatureTests のパネルで見る
    /// </summary>
    public class TweenToUniTaskTests
    {
        private const string Head = "using System;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Components;\nusing VRC.SDK3.Rendering;\n";

        // TwUse.cs の 1〜6 行目は using、7 行目はクラス、8 行目は {。本体は 9 行目から
        private const int BodyLine = 9;

        private static string Source(string body) => Head + "public class TwUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("TwUse.cs", Source(body)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"TwUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusTween_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("TwUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TwUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Fields = "public GameObject target; public int step; private VRCTweenHandle _h;\n";
        private const string Tween = "VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear)";

        [Test]
        public void AwaitChecksAtTheExpectedEndInsteadOfOnComplete()
        {
            string code = Lowered(nameof(AwaitChecksAtTheExpectedEndInsteadOfOnComplete), Fields +
                "public async UniTask Move() { await " + Tween + ".ToUniTask(); step = 1; }");
            StringAssert.Contains("__xw0.IsActive", code);
            StringAssert.Contains("__co_wt(__s, __xw0);", code);
            StringAssert.Contains("public void __co_twt()", code);
            StringAssert.Contains("h.Duration - h.Elapsed", code);
            // 完了のイベント（OnComplete）は使わない。GPU の読み出しの仕組み（__co_xres）も足さない
            StringAssert.DoesNotContain("OnComplete", code);
            StringAssert.DoesNotContain("__co_xres", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        [Test]
        public void AHandleInAVariableOrFieldCanBeAwaited()
        {
            string code = Lowered(nameof(AHandleInAVariableOrFieldCanBeAwaited), Fields +
                "public async UniTask Move() { VRCTweenHandle h = " + Tween + "; await h.ToUniTask(); _h = " + Tween + "; await _h.ToUniTask(); step = 1; }");
            StringAssert.Contains("__co_wt(__s, __xw0);", code);
            StringAssert.Contains("__co_wt(__s, __xw1);", code);
        }

        /// <summary>このクラスの中で tween を止めたら、終わるはずの時刻を待たずに、次のフレームに確かめる</summary>
        [Test]
        public void KillAndCompleteInTheClassCheckOnTheNextFrame()
        {
            string code = Lowered(nameof(KillAndCompleteInTheClassCheckOnTheNextFrame), Fields +
                "public VRCTweenHandle[] hs = new VRCTweenHandle[2];\n" +
                "public async UniTask Move() { _h = " + Tween + "; await _h.ToUniTask(); step = 1; }\n" +
                "public void Stop() { _h.Kill(); hs[step].Complete(); VRCTween.KillAll(); VRCTween.KillAllTweens(gameObject); VRCTween.KillAllTweens(transform); VRCTween.KillAllTweens(target); target.KillAllTweens(); transform.KillAllTweens(); }\n" +
                "public void Arrow() => _h.Kill();");
            StringAssert.Contains("__co_twkill(_h); __co_twcomplete(hs[step]); __co_twkillall();", code);
            StringAssert.Contains("__co_twkillgo(gameObject); __co_twkilltr(transform); __co_twkillgo(target); __co_twkillgo(target); __co_twkilltr(transform);", code);
            StringAssert.Contains("public void Arrow() => __co_twkill(_h);", code);
            StringAssert.Contains("SendCustomEventDelayedFrames(\"__co_twt\", 1)", code);
        }

        /// <summary>await の前に Kill する（同じ async メソッドの中）：状態機械の中の文でも書き換える</summary>
        [Test]
        public void KillInsideAnAsyncMethodIsRewrittenToo()
        {
            string code = Lowered(nameof(KillInsideAnAsyncMethodIsRewrittenToo), Fields +
                "public async UniTask Move() { _h.Kill(); _h = " + Tween + "; await _h.ToUniTask(); _h.Complete(); step = 1; }");
            StringAssert.Contains("__co_twkill(_h);", code);
            StringAssert.Contains("__co_twcomplete(_h);", code);
        }

        /// <summary>tween を await しない組では、Kill などは書き換えない（待っているものがない）</summary>
        [Test]
        public void WithoutAwaitingATweenKillIsLeftAsIs()
        {
            string code = Lowered(nameof(WithoutAwaitingATweenKillIsLeftAsIs), Fields +
                "public async UniTask Wait() { await UniTask.Yield(); step = 1; }\n" +
                "public void Stop() { _h.Kill(); VRCTween.KillAll(); }");
            StringAssert.Contains("_h.Kill(); VRCTween.KillAll();", code);
            StringAssert.DoesNotContain("__co_tw", code);
        }

        [Test]
        public void WhenAllAndWhenAnyOfTweensAndAsyncMethods()
        {
            string code = Lowered(nameof(WhenAllAndWhenAnyOfTweensAndAsyncMethods), Fields +
                "public async UniTask Other() { await UniTask.Yield(); }\n" +
                "public async UniTask Move() {\n" +
                "  await UniTask.WhenAll(" + Tween + ".ToUniTask(), _h.ToUniTask(), Other());\n" +
                "  int i = await UniTask.WhenAny(" + Tween + ".ToUniTask(), _h.ToUniTask());\n" +
                "  step = i; }");
            // WhenAll は子ごとに、終わるはずの時刻に確かめる待ち。WhenAny は（ほかの子と同じく）毎フレーム IsActive を見る
            StringAssert.Contains("__co_wt(__s, __xw3);", code);
            StringAssert.Contains("__co_wt(__s, __xw4);", code);
            StringAssert.Contains("(__xw0.IsActive) && (__xw1.IsActive)", code);
        }

        [Test]
        public void UniTaskVariablesAndFieldsHoldingTweens()
        {
            string code = Lowered(nameof(UniTaskVariablesAndFieldsHoldingTweens), Fields +
                "private UniTask _t;\n" +
                "public void Begin() { _t = " + Tween + ".ToUniTask(); }\n" +
                "public async UniTask Move() { UniTask a = " + Tween + ".ToUniTask(); var b = _h.ToUniTask(); await a; await UniTask.WhenAll(b, _t); step = 1; }");
            StringAssert.Contains("private global::VRC.SDK3.Components.VRCTweenHandle _t", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        /// <summary>GPU の読み出しと tween を同じクラスで待つ：両方の仕組みを置く</summary>
        [Test]
        public void TweensAndGpuReadbackInOneClass()
        {
            string code = Lowered(nameof(TweensAndGpuReadbackInOneClass), Fields + "public Texture tex;\n" +
                "public async UniTask Move() { await " + Tween + ".ToUniTask(); var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); step = r.width; }");
            StringAssert.Contains("__co_wt(__s, __xw1);", code);
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.Contains("__co_xres(request)", code);
            StringAssert.Contains("public void __co_twt()", code);
        }

        [Test]
        public void MixingATweenAndGpuReadbackInOneVariableIsAnError() =>
            AssertError(Fields + "public Texture tex;\n" +
                "public async UniTask Move() { UniTask t = " + Tween + ".ToUniTask();\nt = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); await t; }",
                "同じ種類の X.ToUniTask()", BodyLine + 3);
    }
}
