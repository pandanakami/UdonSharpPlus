using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// await this.RequestSerializationAsync()（#294）：受け取り券を作って RequestSerialization を呼び、OnPostSerialization で、その時点で待っている券の全部を再開する形への書き換え。
    /// 動きは FeatureTests のパネルで見る（ClientSim は OnPostSerialization を呼ばないので、パネルの側でまねる）
    /// </summary>
    public class SerializationTests
    {
        private const string Head = "using System;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\nusing VRC.Udon.Common;\n";

        // SrUse.cs の 1〜6 行目は using、7 行目は属性、8 行目はクラス、9 行目は {。本体は 10 行目から
        private const int BodyLine = 10;

        private const string Manual = "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]";

        private static string Source(string body, string attribute = Manual) => Head + attribute + "\npublic class SrUse : UdonSharpBehaviour\n{\n" + body + "\n}";

        private static void AssertError(string body, string message, int line, string attribute = Manual)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SrUse.cs", Source(body, attribute)));
            Assert.That(r.Diagnostics.Any(d => d.Contains(message) && d.Contains($"SrUse.cs({line},")),
                body + "\n" + (r.Diagnostics.Count == 0 ? "(no diagnostics)" : string.Join("\n", r.Diagnostics)));
        }

        private static string Lowered(string name, string body, string attribute = Manual)
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusSerialization_" + name));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, new TestSource("SrUse.cs", Source(body, attribute)));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, body + "\n" + string.Join("\n", r.Diagnostics));
                return File.ReadAllText(Path.Combine(dir, "Assets", "UdonSharpPlusTests", "SrUse.cs"));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        private const string Fields = "[UdonSynced] public int value; public int bytes; public bool ok;\n";

        [Test]
        public void AwaitMakesATicketAndResumesInOnPostSerialization()
        {
            string code = Lowered(nameof(AwaitMakesATicketAndResumesInOnPostSerialization), Fields +
                "public async UniTask Save() { value++; var r = await this.RequestSerializationAsync(); ok = r.success; bytes = r.byteCount; }");
            StringAssert.Contains("__xw0 = __co_ser();", code);
            StringAssert.Contains("__co_wx(__s, __xw0);", code);
            StringAssert.Contains("((global::VRC.Udon.Common.SerializationResult)__xw0[1])", code);
            StringAssert.Contains("if (!global::VRC.SDKBase.Networking.IsOwner(gameObject)) { t[1] = (new global::VRC.Udon.Common.SerializationResult[1])[0]; return t; }", code);
            StringAssert.Contains("RequestSerialization(); return t; }", code);
            StringAssert.Contains("public override void OnPostSerialization(global::VRC.Udon.Common.SerializationResult result) { __co_serres(result); }", code);
            StringAssert.DoesNotContain("RequestSerializationAsync", code);
        }

        [Test]
        public void TheUsersEventResumesFirst()
        {
            string code = Lowered(nameof(TheUsersEventResumesFirst), Fields +
                "public async UniTask Save() { await this.RequestSerializationAsync(); }\n" +
                "public override void OnPostSerialization(SerializationResult res) { bytes = res.byteCount; }");
            StringAssert.Contains("OnPostSerialization(SerializationResult res) { __co_serres(res); bytes = res.byteCount; }", code);
            Assert.That(code.Split(new[] { "void OnPostSerialization(" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(1), code);
        }

        [Test]
        public void WhenAllWhenAnyVariablesAndFields()
        {
            string code = Lowered(nameof(WhenAllWhenAnyVariablesAndFields), Fields +
                "private UniTask<SerializationResult> _t;\n" +
                "public void Begin() { _t = this.RequestSerializationAsync(); }\n" +
                "public async UniTask Save() {\n" +
                "  var (a, b) = await UniTask.WhenAll(this.RequestSerializationAsync(), Other());\n" +
                "  var (i, c, d) = await UniTask.WhenAny(this.RequestSerializationAsync(), _t);\n" +
                "  var t = this.RequestSerializationAsync(); var e = await t;\n" +
                "  bytes = a.byteCount + b + i + e.byteCount; }\n" +
                "private async UniTask<int> Other() { await UniTask.Yield(); return 1; }");
            StringAssert.Contains("private object[] _t", code);
            StringAssert.Contains("_t = __co_ser();", code);
            StringAssert.Contains("t = __co_ser();", code);
            StringAssert.Contains("void OnPostSerialization(", code);
            StringAssert.DoesNotContain("RequestSerializationAsync", code);
        }

        /// <summary>Manual でないクラス（属性がない・Continuous・None）はエラー</summary>
        [TestCase("")]
        [TestCase("[UdonBehaviourSyncMode(BehaviourSyncMode.Continuous)]")]
        [TestCase("[UdonBehaviourSyncMode(BehaviourSyncMode.None)]")]
        public void NotManualIsAnError(string attribute) =>
            AssertError("public int bytes;\npublic async UniTask Save() { var r = await this.RequestSerializationAsync(); bytes = r.byteCount; }",
                "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] のクラスだけで使えます", BodyLine + 1, attribute);

        /// <summary>基底クラスが Manual なら使える</summary>
        [Test]
        public void ManualOnTheBaseClassIsEnough()
        {
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "UdonSharpPlusSerialization_" + nameof(ManualOnTheBaseClassIsEnough)));
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            try
            {
                CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir,
                    new TestSource("SrBase.cs", Head + Manual + "\npublic class SrBase : UdonSharpBehaviour\n{\n[UdonSynced] public int value;\n}"),
                    new TestSource("SrDerived.cs", Head + "public class SrDerived : SrBase\n{\npublic int bytes;\npublic async UniTask Save() { var r = await this.RequestSerializationAsync(); bytes = r.byteCount; }\n}"));
                Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void AnotherBehaviourIsAnError() =>
            AssertError(Fields + "public SrUse other;\npublic async UniTask Save() { await other.RequestSerializationAsync(); }",
                "this.RequestSerializationAsync(...) の形で書いてください", BodyLine + 2);

        [Test]
        public void ForgetIsAnError() =>
            AssertError(Fields + "public void Save() { this.RequestSerializationAsync().Forget(); }",
                "RequestSerializationAsync() は、async メソッドの中の文の await", BodyLine + 1);

        /// <summary>RequestSerialization だけを使うクラス（RequestSerializationAsync を使わない）は書き換えない</summary>
        [Test]
        public void PlainRequestSerializationIsLeftAlone()
        {
            string code = Lowered(nameof(PlainRequestSerializationIsLeftAlone), Fields +
                "public async UniTask Save() { await UniTask.Yield(); RequestSerialization(); }\n" +
                "public override void OnPostSerialization(SerializationResult res) { bytes = res.byteCount; }");
            StringAssert.DoesNotContain("__co_ser", code);
            StringAssert.Contains("OnPostSerialization(SerializationResult res) { bytes = res.byteCount; }", code);
        }
    }
}
