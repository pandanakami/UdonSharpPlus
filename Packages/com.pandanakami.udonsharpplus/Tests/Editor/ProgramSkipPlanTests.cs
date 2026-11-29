using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 変わらないプログラムの作り直しを飛ばす（Redmine #234）ときの、飛ばすかの判定（ProgramSkip.Plan）と控えの扱い（ProgramSkip.Commit）。
    /// 間違えると、古いプログラムがエラーも出さずに残るので、飛ばしてよい条件がそろわないときは、いつも作り直すことを確かめる
    /// </summary>
    public class ProgramSkipPlanTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine("Temp", "UdonSharpPlusTests", "ProgramSkip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            ProgramSkip.StorePathOverride = Path.Combine(_root, "program-fingerprints.json");
            ProgramSkip.SessionOverride = "session-1";
        }

        [TearDown]
        public void TearDown()
        {
            ProgramSkip.StorePathOverride = null;
            ProgramSkip.SessionOverride = null;
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        private static List<ProgramSkip.Program> Programs(params (string Key, int Asset, string Fingerprint)[] items) =>
            items.Select(p => new ProgramSkip.Program { Key = p.Key, Asset = p.Asset, Fingerprint = p.Fingerprint }).ToList();

        private static List<ProgramSkip.Program> Three() => Programs(("A.cs", 1, "fa"), ("B.cs", 2, "fb"), ("C.cs", 3, "fc"));

        /// <summary>作り直して、最後まで成功した（控えに入る）</summary>
        private static ProgramSkip.PlanResult BuildAndSucceed(bool incremental, List<ProgramSkip.Program> programs)
        {
            ProgramSkip.PlanResult plan = ProgramSkip.Plan(true, incremental, programs);
            ProgramSkip.Commit(plan.Pending);
            return plan;
        }

        private static string Names(List<ProgramSkip.Program> programs, IEnumerable<int> indexes) => string.Join(",", indexes.Select(i => programs[i].Key));

        [Test]
        public void WithoutAStoreEverythingIsRebuilt()
        {
            List<ProgramSkip.Program> programs = Three();
            ProgramSkip.PlanResult plan = ProgramSkip.Plan(true, true, programs);
            Assert.That(Names(programs, plan.Emit), Is.EqualTo("A.cs,B.cs,C.cs"));
            Assert.That(plan.Skip, Is.Empty);
            Assert.That(plan.Pending.Select(e => e.key), Is.EqualTo(new[] { "A.cs", "B.cs", "C.cs" }));
        }

        [Test]
        public void UnchangedProgramsAreSkippedAfterASuccessfulBuild()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> programs = Three();
            ProgramSkip.PlanResult plan = ProgramSkip.Plan(true, true, programs);
            Assert.That(plan.Emit, Is.Empty);
            Assert.That(Names(programs, plan.Skip), Is.EqualTo("A.cs,B.cs,C.cs"));
            Assert.That(plan.Pending, Is.Empty);
        }

        [Test]
        public void OnlyTheProgramWhoseFingerprintChangedIsRebuilt()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> programs = Programs(("A.cs", 1, "fa"), ("B.cs", 2, "fb2"), ("C.cs", 3, "fc"));
            ProgramSkip.PlanResult plan = ProgramSkip.Plan(true, true, programs);
            Assert.That(Names(programs, plan.Emit), Is.EqualTo("B.cs"));
            Assert.That(Names(programs, plan.Skip), Is.EqualTo("A.cs,C.cs"));
        }

        /// <summary>Plus が全部を書き換えた回は、指紋が同じでも作り直す。控えは、その回の指紋で入れ直す</summary>
        [Test]
        public void AFullLoweringRebuildsEverything()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> programs = Three();
            ProgramSkip.PlanResult plan = BuildAndSucceed(false, programs);
            Assert.That(Names(programs, plan.Emit), Is.EqualTo("A.cs,B.cs,C.cs"));
            Assert.That(ProgramSkip.Plan(true, true, Three()).Skip.Count, Is.EqualTo(3), "全部の回のあとは、その指紋で飛ばせる");
        }

        /// <summary>プログラムのアセットを作り直した（InstanceID が変わった）・取れないときは、作り直す。取れないものは控えに入れない</summary>
        [Test]
        public void AChangedOrUnknownAssetIsRebuilt()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> programs = Programs(("A.cs", 11, "fa"), ("B.cs", 0, "fb"), ("C.cs", 3, "fc"));
            ProgramSkip.PlanResult plan = BuildAndSucceed(true, programs);
            Assert.That(Names(programs, plan.Emit), Is.EqualTo("A.cs,B.cs"));
            Assert.That(plan.Pending.Select(e => e.key), Is.EqualTo(new[] { "A.cs" }));
            List<ProgramSkip.Program> again = Programs(("A.cs", 11, "fa"), ("B.cs", 2, "fb"), ("C.cs", 3, "fc"));
            Assert.That(Names(again, ProgramSkip.Plan(true, true, again).Emit), Is.EqualTo("B.cs"), "取れなかった回のあと、B は控えにない");
        }

        /// <summary>
        /// 途中で失敗した（Commit しない）ときは、作り直そうとしたプログラムの控えが消えている（アセットのプログラムは、作りかけで変わっているかもしれない）。
        /// 飛ばしたプログラムは、アセットに触れていないので、次も飛ばせる
        /// </summary>
        [Test]
        public void AFailedBuildForgetsOnlyTheProgramsItTriedToRebuild()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> changed = Programs(("A.cs", 1, "fa2"), ("B.cs", 2, "fb"), ("C.cs", 3, "fc"));
            ProgramSkip.Plan(true, true, changed);   // ここでコンパイルが止まった（Commit しない）
            List<ProgramSkip.Program> back = Three();   // 編集を元に戻した（指紋は前回の成功と同じ）
            ProgramSkip.PlanResult plan = ProgramSkip.Plan(true, true, back);
            Assert.That(Names(back, plan.Emit), Is.EqualTo("A.cs"), "作りかけで止まった A は、指紋が前回の成功と同じでも作り直す");
            Assert.That(Names(back, plan.Skip), Is.EqualTo("B.cs,C.cs"));
        }

        /// <summary>エディターを起動し直したら（起動の印が違えば）、控えを使わない（InstanceID は起動ごとに変わる）</summary>
        [Test]
        public void AnotherEditorSessionDoesNotUseTheStore()
        {
            BuildAndSucceed(false, Three());
            ProgramSkip.SessionOverride = "session-2";
            List<ProgramSkip.Program> programs = Three();
            Assert.That(Names(programs, ProgramSkip.Plan(true, true, programs).Emit), Is.EqualTo("A.cs,B.cs,C.cs"));
        }

        /// <summary>設定がオフなら、控えを消して、すべて作り直す（オフの間のコンパイルで、アセットのプログラムは控えと合わなくなる）</summary>
        [Test]
        public void TurningTheSettingOffClearsTheStore()
        {
            BuildAndSucceed(false, Three());
            List<ProgramSkip.Program> programs = Three();
            ProgramSkip.PlanResult off = ProgramSkip.Plan(false, true, programs);
            Assert.That(Names(programs, off.Emit), Is.EqualTo("A.cs,B.cs,C.cs"));
            Assert.That(off.Pending, Is.Empty);
            Assert.That(File.Exists(ProgramSkip.StorePathOverride), Is.False);
            Assert.That(ProgramSkip.Plan(true, true, Three()).Skip, Is.Empty, "オンに戻した最初の回も、すべて作り直す");
        }

        /// <summary>メニューの Compile All（IncrementalLowering.Clear）でも、控えを消す</summary>
        [Test]
        public void ClearForgetsEverything()
        {
            BuildAndSucceed(false, Three());
            ProgramSkip.Clear();
            Assert.That(ProgramSkip.Plan(true, true, Three()).Skip, Is.Empty);
        }

        /// <summary>壊れた控え・形の違う控えは使わない</summary>
        [TestCase("not json")]
        [TestCase("{\"version\":999,\"session\":\"session-1\",\"entries\":[{\"key\":\"A.cs\",\"asset\":1,\"fingerprint\":\"fa\"}]}")]
        [TestCase("{\"version\":1,\"session\":\"session-1\"}")]
        public void ABrokenStoreIsNotUsed(string content)
        {
            File.WriteAllText(ProgramSkip.StorePathOverride, content);
            List<ProgramSkip.Program> programs = Three();
            Assert.That(Names(programs, ProgramSkip.Plan(true, true, programs).Emit), Is.EqualTo("A.cs,B.cs,C.cs"));
        }

        /// <summary>同じ控えの形（版 1）なら使う（上の「版が違う」の比べが、版の違いで落ちていることの裏付け）</summary>
        [Test]
        public void AStoreOfTheSameVersionIsUsed()
        {
            File.WriteAllText(ProgramSkip.StorePathOverride, "{\"version\":1,\"session\":\"session-1\",\"entries\":[{\"key\":\"A.cs\",\"asset\":1,\"fingerprint\":\"fa\"}]}");
            List<ProgramSkip.Program> programs = Three();
            Assert.That(Names(programs, ProgramSkip.Plan(true, true, programs).Skip), Is.EqualTo("A.cs"));
        }

        /// <summary>「変更分だけコンパイルする」がオフなら、飛ばす設定がオンでも飛ばさない</summary>
        [TestCase(true, true, true)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, false)]
        public void SkippingNeedsIncrementalCompile(bool incrementalCompile, bool skipUnchangedPrograms, bool expected)
        {
            Assert.That(UdonSharpPlusSettings.SkipEffective(incrementalCompile, skipUnchangedPrograms), Is.EqualTo(expected));
        }
    }
}
