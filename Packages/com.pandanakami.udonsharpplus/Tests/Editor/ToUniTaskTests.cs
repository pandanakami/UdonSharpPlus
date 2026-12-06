using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await X.ToUniTask()（#295・#291）：完了のイベントで再開する形への書き換え。動きは FeatureTests のパネルで見る
    /// </summary>
    public class ToUniTaskTests
    {
        private const string Head = "using System;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Rendering;\n";

        // TuUse.cs の 1〜5 行目は using、6 行目はクラス、7 行目は {。本体は 8 行目から
        private const int BodyLine = 8;

        private static string Source(string body) => Head + "public class TuUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static CompileResult Compile(string body) =>
            UdonSharpTestCompiler.Compile(new TestSource("TuUse.cs", Source(body)));

        private static void AssertError(string body, string message, int line)
        {
            CompileResult r = Compile(body);
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"TuUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusToUniTask_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("TuUse.cs", Source(body)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TuUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Fields = "public Texture tex; public int width;\n";

        [Test]
        public void AwaitWaitsForTheCompletionEvent()
        {
            string code = Lowered(nameof(AwaitWaitsForTheCompletionEvent), Fields +
                "public async UniTask Read() { var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); width = r.width; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.Contains("!__xw0.done", code);
            StringAssert.Contains("public override void OnAsyncGpuReadbackComplete(global::VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest request) { __co_xres(request); }", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        [Test]
        public void AwaitAsAStatementAndFromAVariable()
        {
            string code = Lowered(nameof(AwaitAsAStatementAndFromAVariable), Fields +
                "public async UniTask Read() { VRCAsyncGPUReadbackRequest q = VRCAsyncGPUReadback.Request(tex, 0, this); await q.ToUniTask(); width = q.width; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
        }

        [Test]
        public void TheUsersEventResumesFirstAndIsNotGeneratedTwice()
        {
            string code = Lowered(nameof(TheUsersEventResumesFirstAndIsNotGeneratedTwice), Fields +
                "public int seen;\n" +
                "public async UniTask Read() { await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); }\n" +
                "public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest req) { seen++; }");
            StringAssert.Contains("OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest req) { __co_xres(req); seen++; }", code);
            Assert.That(code.Split(new[] { "void OnAsyncGpuReadbackComplete(" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(1), code);
        }

        [Test]
        public void TheUsersExpressionBodiedEventResumesFirst()
        {
            string code = Lowered(nameof(TheUsersExpressionBodiedEventResumesFirst), Fields +
                "public int seen;\n" +
                "public async UniTask Read() { await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); }\n" +
                "public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest req) => seen++;");
            StringAssert.Contains("{ __co_xres(req); seen++; }", code);
        }

        /// <summary>派生クラスで待つ：イベントは組の基底に足し、派生が自分で書いたイベントにも再開を足す（派生が base を呼んでも、2 度は再開しない作り）</summary>
        [Test]
        public void InADerivedClassTheEventGoesToTheBaseAndTheDerivedOverrideResumesToo()
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusToUniTask_Derived"));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir,
                    new TestSource("TuBase.cs", Head + "public class TuBase : UdonSharpBehaviour\n{\npublic int hp;\n}"),
                    new TestSource("TuDerived.cs", Head + "public class TuDerived : TuBase\n{\n" + Fields +
                        "public int seen;\npublic async UniTask Read() { await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); }\n" +
                        "public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest q) { seen++; base.OnAsyncGpuReadbackComplete(q); }\n}"));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
                string baseCode = File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TuBase.cs"));
                string derivedCode = File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "TuDerived.cs"));
                StringAssert.Contains("public override void OnAsyncGpuReadbackComplete(global::VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest request) { __co_xres(request); }", baseCode);
                StringAssert.Contains("protected void __co_xres(object o)", baseCode);
                StringAssert.Contains("OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest q) { __co_xres(q); seen++;", derivedCode);
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        /// <summary>SDK の Request の 4 つの形（#291）。どれも知らせを受ける引数は udonBehaviour</summary>
        [TestCase("tex, 0, this", TestName = "EveryFormOfRequestCanBeAwaited_Texture")]
        [TestCase("tex, 0, TextureFormat.RGBA32, this", TestName = "EveryFormOfRequestCanBeAwaited_Format")]
        [TestCase("tex, 0, 0, 2, 0, 2, 0, 1, this", TestName = "EveryFormOfRequestCanBeAwaited_Region")]
        [TestCase("tex, 0, 0, 2, 0, 2, 0, 1, TextureFormat.RGBA32, this", TestName = "EveryFormOfRequestCanBeAwaited_RegionAndFormat")]
        [TestCase("udonBehaviour: this, mipIndex: 0, src: tex", TestName = "EveryFormOfRequestCanBeAwaited_NamedArguments")]
        public void EveryFormOfRequestCanBeAwaited(string args)
        {
            string code = Lowered("Form" + args.Length, Fields +
                "public async UniTask Read() { var r = await VRCAsyncGPUReadback.Request(" + args + ").ToUniTask(); width = r.width; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        [TestCase("tex, 0, TextureFormat.RGBA32, other")]
        [TestCase("tex, 0, 0, 2, 0, 2, 0, 1, other")]
        [TestCase("tex, 0, 0, 2, 0, 2, 0, 1, TextureFormat.RGBA32, other")]
        [TestCase("udonBehaviour: other, mipIndex: 0, src: tex")]
        public void AnotherBehaviourAsTheReceiverIsAnErrorInEveryForm(string args) =>
            AssertError(Fields + "public UdonSharpBehaviour other;\npublic async UniTask Read() { await VRCAsyncGPUReadback.Request(" + args + ").ToUniTask(); }",
                "this を渡してください", BodyLine + 2);

        /// <summary>
        /// ToUniTask() を使わない従来の書き方（#291）：完了の知らせを、ほかのビヘイビアに送ってよい。async メソッドの中でも、
        /// 同じクラスで ToUniTask() を使っていても、エラーにしない。ToUniTask() を使わないクラスの完了のイベントは書き換えない
        /// </summary>
        [Test]
        public void WithoutToUniTaskAnotherBehaviourMayBeNotified()
        {
            string code = Lowered(nameof(WithoutToUniTaskAnotherBehaviourMayBeNotified), Fields +
                "public UdonSharpBehaviour other;\npublic int seen;\n" +
                "public void Plain() { VRCAsyncGPUReadback.Request(tex, 0, other); VRCAsyncGPUReadback.Request(tex, 0, TextureFormat.RGBA32, (UdonSharpBehaviour)other); }\n" +
                "public async UniTask InAsync() { await UniTask.Yield(); var q = VRCAsyncGPUReadback.Request(tex, 0, other); width = q.width; }\n" +
                "public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest req) { seen++; }");
            StringAssert.Contains("VRCAsyncGPUReadback.Request(tex, 0, other);", code);
            StringAssert.Contains("OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest req) { seen++; }", code);
            StringAssert.DoesNotContain("__co_xres", code);
        }

        [Test]
        public void WithToUniTaskElsewhereAnotherBehaviourMayStillBeNotified()
        {
            string code = Lowered(nameof(WithToUniTaskElsewhereAnotherBehaviourMayStillBeNotified), Fields +
                "public UdonSharpBehaviour other;\n" +
                "public async UniTask Read() { VRCAsyncGPUReadback.Request(tex, 0, other); var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); width = r.width; }\n" +
                "public void Plain() { VRCAsyncGPUReadback.Request(tex, 0, other); }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            Assert.That(code.Split(new[] { "VRCAsyncGPUReadback.Request(tex, 0, other)" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(2), code);
        }

        // ---- WhenAll・WhenAny に並べる（#298） ----

        private const string Two = "VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), VRCAsyncGPUReadback.Request(tex, 0, TextureFormat.RGBA32, this).ToUniTask()";

        /// <summary>WhenAll：並べた順に要求を作り、順に待つ。まだ終わっていなければ、完了のイベントで再開する。値は要求そのもの</summary>
        [Test]
        public void WhenAllOfToUniTasksWaitsForEachCompletionEvent()
        {
            string code = Lowered(nameof(WhenAllOfToUniTasksWaitsForEachCompletionEvent), Fields +
                "public async UniTask Read() { var (ra, rb) = await UniTask.WhenAll(" + Two + "); width = ra.width + rb.width; }");
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.Contains("__co_wx(__s, __xw1);", code);
            StringAssert.Contains("public override void OnAsyncGpuReadbackComplete(global::VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest request) { __co_xres(request); }", code);
            StringAssert.DoesNotContain("ToUniTask", code);
            StringAssert.DoesNotContain("WhenAll", code);
        }

        [Test]
        public void WhenAllOfToUniTasksWithoutTakingTheValue()
        {
            string code = Lowered(nameof(WhenAllOfToUniTasksWithoutTakingTheValue), Fields +
                "public async UniTask Read() { await UniTask.WhenAll(" + Two + "); }");
            StringAssert.Contains("__co_wx(__s, __xw1);", code);
        }

        /// <summary>UniTask&lt;T&gt; は UniTask に変換できるので、値を返さない async メソッドと混ぜて並べられる（値を返さない WhenAll）</summary>
        [Test]
        public void WhenAllMixesToUniTaskAndAsyncMethods()
        {
            string code = Lowered(nameof(WhenAllMixesToUniTaskAndAsyncMethods), Fields +
                "public async UniTask Foo() { await UniTask.Yield(); }\n" +
                "public async UniTask<int> Add() { await UniTask.Yield(); return 1; }\n" +
                "public async UniTask Read() { var q = VRCAsyncGPUReadback.Request(tex, 0, this); await UniTask.WhenAll(Foo(), q.ToUniTask(), Add()); await UniTask.WhenAll(Foo(), Add()); }");
            StringAssert.Contains("__co_wx(__s, __xw", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        /// <summary>WhenAny：1 フレームごとに done を見る（完了のイベントでは起きないので、イベントは足さない）</summary>
        [Test]
        public void WhenAnyOfToUniTasksLooksAtDoneEveryFrame()
        {
            string code = Lowered(nameof(WhenAnyOfToUniTasksLooksAtDoneEveryFrame), Fields +
                "public async UniTask Read() { var (i, r1, r2) = await UniTask.WhenAny(" + Two + "); width = i + (i == 0 ? r1.width : r2.width); }");
            StringAssert.Contains("!__xw0.done", code);
            StringAssert.Contains("!__xw1.done", code);
            StringAssert.DoesNotContain("__co_xres", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        [Test]
        public void WhenAnyMixesToUniTaskAndAsyncMethods()
        {
            string code = Lowered(nameof(WhenAnyMixesToUniTaskAndAsyncMethods), Fields +
                "public async UniTask Foo() { await UniTask.Yield(); }\n" +
                "public async UniTask Read() { int i = await UniTask.WhenAny(Foo(), VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask()); width = i; }");
            StringAssert.Contains("!__xw", code);
            StringAssert.DoesNotContain("ToUniTask", code);
        }

        [Test]
        public void AnotherBehaviourAsTheReceiverInWhenAllIsAnError() =>
            AssertError(Fields + "public UdonSharpBehaviour other;\npublic async UniTask Read() { await UniTask.WhenAll(VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(), VRCAsyncGPUReadback.Request(tex, 0, other).ToUniTask()); }",
                "this を渡してください", BodyLine + 2);

        /// <summary>変数に入れた ToUniTask を await しても、エラーは ToUniTask の 1 つだけ（「この await は未対応」は出さない）</summary>
        [Test]
        public void AwaitingAVariableThatHoldsToUniTaskGivesOneError()
        {
            CompileResult r = Compile(Fields + "public async UniTask Read() { var q = VRCAsyncGPUReadback.Request(tex, 0, this); var t = q.ToUniTask(); var v = await t; width = v.width; }");
            var errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
            StringAssert.Contains("X（要求など）を変数に入れ、あとで await X.ToUniTask()", errors[0]);
        }

        [Test]
        public void AnotherBehaviourAsTheReceiverIsAnError() =>
            AssertError(Fields + "public UdonSharpBehaviour other;\npublic async UniTask Read() { await VRCAsyncGPUReadback.Request(tex, 0, other).ToUniTask(); }",
                "this を渡してください", BodyLine + 2);

        [Test]
        public void ToUniTaskOutsideAnAwaitStatementIsAnError() =>
            AssertError(Fields + "public void Read() { var t = VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); }",
                "ToUniTask() は、async メソッドの中の文の await", BodyLine + 1);

        [Test]
        public void ToUniTaskForgetIsAnError() =>
            AssertError(Fields + "public async UniTask Read() { await UniTask.Yield(); VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask().Forget(); }",
                "ToUniTask() は、async メソッドの中の文の await", BodyLine + 1);
    }
}
