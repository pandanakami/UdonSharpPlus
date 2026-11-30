using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 変わらないプログラムの作り直しを飛ばす（Redmine #234）ときの指紋（ProgramSkip.Fingerprints）。
    /// 指紋が前のコンパイルと同じプログラムは、作り直しても出力（UASM・ヒープの初期値・通信用の情報・デバッグ情報）がまったく同じでなければならない
    /// （同じでないのに指紋が同じだと、古いプログラムがエラーも出さずに残る）。
    /// テスト用のコンパイラーは、本物と同じく Bind のあと・Emit の前に指紋を出す
    /// </summary>
    public class ProgramSkipTests
    {
        private const string Head = "using UdonSharp;\nusing UnityEngine;\n";

        [SetUp]
        public void SetUp()
        {
            Assume.That(ProgramSkip.Available, "ProgramSkip のパッチが当たっていない（U# の内部が見つからない、または AssetImportWorker）");
            UdonSharpTestCompiler.ComputeFingerprints = true;
        }

        [TearDown]
        public void TearDown()
        {
            UdonSharpTestCompiler.ComputeFingerprints = false;
        }

        /// <summary>プログラムの出力のうち、飛ばしたときに前回のものが残るもの</summary>
        private static string Output(ProgramResult p)
        {
            var text = new StringBuilder(p.Uasm);
            foreach (var pair in p.HeapDefaults)
                text.Append('\n').Append(pair.Key).Append('=').Append(pair.Value);
            foreach (NetworkEventInfo e in p.NetworkEvents)
                text.Append('\n').Append(e);
            foreach (DebugMethodInfo m in p.DebugMethods)
                text.Append('\n').Append(m);
            return text.ToString();
        }

        private static CompileResult Compile(IEnumerable<(string File, string Text)> files)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(files.Select(f => new TestSource(f.File, f.Text)).ToArray());
            Assert.That(r.HasErrors, Is.False, string.Join("\n", r.Diagnostics));
            Assert.That(r.Programs.All(p => p.Fingerprint != null), "指紋が出ていない");
            return r;
        }

        /// <summary>指紋が同じプログラムは、出力も同じ。指紋が同じだったプログラムの名前を返す</summary>
        private static List<string> AssertSameFingerprintMeansSameOutput(CompileResult before, CompileResult after, string what)
        {
            var same = new List<string>();
            foreach (ProgramResult b in after.Programs)
            {
                ProgramResult a = before.Programs.FirstOrDefault(p => p.TypeName == b.TypeName);
                if (a == null || a.Fingerprint != b.Fingerprint)
                    continue;
                same.Add(b.TypeName);
                string x = Output(a), y = Output(b);
                Assert.That(y, Is.EqualTo(x), $"{what}：{b.TypeName} の指紋は同じなのに、出力が違う（飛ばすと古いプログラムが残る）\n{IncrementalLowering.FirstDifference(x, y)}");
            }
            return same;
        }

        // ---- 依存の形ごと ------------------------------------------------------------------------------

        private static List<(string File, string Text)> Material() => new List<(string, string)>
        {
            ("SkBase.cs", Head + "public abstract class SkBase : UdonSharpBehaviour\n{\n    public int b = 1;\n    public virtual int V() { return b; }\n}\n"),
            ("SkPeer.cs", Head + "public class SkPeer : UdonSharpBehaviour\n{\n    public int value = 1;\n    public int Get() { return value + 1; }\n" +
                "    public static int Twice(int x) { return x * 2; }\n    /*PEER*/\n}\n"),
            ("SkConsts.cs", "public static class SkConsts\n{\n    public const int Max = 5;\n}\n"),
            ("SkKind.cs", "public enum SkKind { A = 1, B = 2 }\n"),
            ("SkBox.cs", "public class SkBox\n{\n    public int n = 2;\n    public int Get() { return n; }\n}\n"),
            ("SkUser.cs", Head + "public class SkUser : SkBase\n{\n    public SkPeer peer;\n    public override int V() { return 0; }\n" +
                "    private void Start()\n    {\n        int v = SkConsts.Max + (int)SkKind.B + SkPeer.Twice(3);\n        if (peer != null) v += peer.Get();\n" +
                "        var box = new SkBox(); v += box.Get();\n        Debug.Log(v);\n    }\n}\n"),
            ("SkLonely.cs", Head + "public class SkLonely : UdonSharpBehaviour\n{\n    private void Start() { Debug.Log(1); }\n}\n"),
        };

        private static List<(string File, string Text)> Replace(List<(string File, string Text)> files, string file, string from, string to)
        {
            int i = files.FindIndex(f => f.File == file);
            Assert.That(files[i].Text, Does.Contain(from), file);
            var copy = files.ToList();
            copy[i] = (file, files[i].Text.Replace(from, to));
            return copy;
        }

        /// <summary>
        /// 1 つのファイルの編集で、SkUser のプログラムの出力が変わる形。どれも、SkUser の指紋が変わらなければならない
        /// （本体が呼ぶ側に入る静的メソッド・定数・enum の値・基底の初期値・普通のクラスの中身・別の Behaviour のフィールドの並び）
        /// </summary>
        [TestCase("SkConsts.cs", "Max = 5", "Max = 6", TestName = "Constant")]
        [TestCase("SkKind.cs", "B = 2", "B = 3", TestName = "EnumValue")]
        [TestCase("SkPeer.cs", "return x * 2;", "return x * 3;", TestName = "StaticMethodOfAnotherBehaviour")]
        [TestCase("SkBase.cs", "public int b = 1;", "public int b = 1; public int b2 = 4;", TestName = "BaseField")]
        [TestCase("SkBox.cs", "return n;", "return n + 5;", TestName = "PlainClassMethod")]
        [TestCase("SkPeer.cs", "    public int Get()", "    public int Get(int a) { return a; }\n    public int Get()", TestName = "OverloadInAnotherBehaviour")]
        public void EditsThatChangeTheProgramChangeTheFingerprint(string file, string from, string to)
        {
            List<(string File, string Text)> files = Material();
            CompileResult before = Compile(files);
            CompileResult after = Compile(Replace(files, file, from, to));
            AssertSameFingerprintMeansSameOutput(before, after, file);
            Assert.That(Output(after["SkUser"]), Is.Not.EqualTo(Output(before["SkUser"])), "この編集で SkUser の出力が変わる（変わらないなら、テストの形を見直す）");
        }

        /// <summary>
        /// 1 つのファイルの編集で、SkUser のプログラムの出力が変わるかもしれない形（変わるかは U# 次第）。指紋が同じなら、出力も同じ
        /// </summary>
        [TestCase("SkPeer.cs", "/*PEER*/", "public int extra;", TestName = "FieldOfAnotherBehaviour")]
        [TestCase("SkPeer.cs", "/*PEER*/", "public int Get(int a) { return a; }", TestName = "OverloadAfterInAnotherBehaviour")]
        // 初期値は、本物の U# では組み立て（AssembleProgram）でヒープに入れるので、テスト用のコンパイラーの出力には出ない
        [TestCase("SkBase.cs", "public int b = 1;", "public int b = 7;", TestName = "BaseFieldInitializer")]
        [TestCase("SkPeer.cs", "return value + 1;", "return value + 2;", TestName = "InstanceMethodBodyOfAnotherBehaviour")]
        [TestCase("SkPeer.cs", "/*PEER*/", "public int Get2() { return 4; }", TestName = "MethodOfAnotherBehaviour")]
        [TestCase("SkUser.cs", "Debug.Log(v);", "Debug.Log(v);\n        // comment", TestName = "CommentInTheOwnFile")]
        [TestCase("SkUser.cs", "    private void Start()", "\n    private void Start()", TestName = "LineMovedInTheOwnFile")]
        public void EditsThatMayChangeTheProgram(string file, string from, string to)
        {
            List<(string File, string Text)> files = Material();
            AssertSameFingerprintMeansSameOutput(Compile(files), Compile(Replace(files, file, from, to)), file);
        }

        /// <summary>
        /// UdonSharpBehaviour を直に継ぐビヘイビアに派生を足すと、そのプログラムに型の番号の配列が入る（U# の HasInheritedUdonSharpBehaviours）。
        /// 派生は別のファイルなので、継承の表から見る
        /// </summary>
        [Test]
        public void AddingADerivedBehaviourChangesTheBaseProgram()
        {
            List<(string File, string Text)> files = Material();
            files[files.FindIndex(f => f.File == "SkLonely.cs")] = ("SkLonely.cs", Head + "public class SkLonely : UdonSharpBehaviour\n{\n    protected virtual void Start() { Debug.Log(1); }\n}\n");
            CompileResult before = Compile(files);
            var added = files.ToList();
            added.Add(("SkLonelyChild.cs", Head + "public class SkLonelyChild : SkLonely\n{\n}\n"));
            CompileResult after = Compile(added);
            AssertSameFingerprintMeansSameOutput(before, after, "SkLonelyChild.cs を足す");
            Assert.That(Output(after["SkLonely"]), Is.Not.EqualTo(Output(before["SkLonely"])), "派生を足すと SkLonely の出力が変わる（変わらないなら、テストの形を見直す）");
        }

        /// <summary>関係のないファイルの編集では、指紋が変わらない（飛ばせる）</summary>
        [Test]
        public void UnrelatedEditsKeepTheFingerprint()
        {
            List<(string File, string Text)> files = Material();
            CompileResult before = Compile(files);
            CompileResult after = Compile(Replace(files, "SkLonely.cs", "Debug.Log(1);", "Debug.Log(2);"));
            List<string> same = AssertSameFingerprintMeansSameOutput(before, after, "SkLonely.cs");
            Assert.That(same, Does.Contain("SkUser").And.Contain("SkPeer"));
            Assert.That(same, Does.Not.Contain("SkLonely"));
        }

        /// <summary>
        /// ビルドの対象（CurrentBuildTarget）だけが違う（U# の入口で、CompileAllCsPrograms は NoTarget、CompileSync は今の対象）なら、指紋は変わらない。
        /// ビルドの対象が効くのはプリプロセッサのシンボルだけで、それは指紋に入っている
        /// </summary>
        [Test]
        public void TheBuildTargetAloneDoesNotChangeTheFingerprint()
        {
            List<(string File, string Text)> files = Material();
            UdonSharpTestCompiler.BuildTargetOverride = UnityEditor.BuildTarget.NoTarget;
            CompileResult noTarget;
            try
            {
                noTarget = Compile(files);
            }
            finally
            {
                UdonSharpTestCompiler.BuildTargetOverride = null;
            }
            CompileResult current = Compile(files);
            List<string> same = AssertSameFingerprintMeansSameOutput(noTarget, current, "ビルドの対象だけが違う");
            Assert.That(same.Count, Is.EqualTo(current.Programs.Count), "どのプログラムも飛ばせる");
        }

        /// <summary>プリプロセッサのシンボルが違えば、指紋が変わる（#if で中身が変わりうる）</summary>
        [Test]
        public void DifferentDefinesChangeTheFingerprint()
        {
            List<(string File, string Text)> files = Material();
            files[files.FindIndex(f => f.File == "SkLonely.cs")] = ("SkLonely.cs", Head + "public class SkLonely : UdonSharpBehaviour\n{\n" +
                "    private void Start()\n    {\n#if SK_EXTRA\n        Debug.Log(2);\n#else\n        Debug.Log(1);\n#endif\n    }\n}\n");
            TestSource[] sources = files.Select(f => new TestSource(f.File, f.Text)).ToArray();
            CompileResult plain = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, sources);
            CompileResult extra = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines.Concat(new[] { "SK_EXTRA" }).ToArray(), sources);
            Assert.That(plain.HasErrors || extra.HasErrors, Is.False);
            List<string> same = AssertSameFingerprintMeansSameOutput(plain, extra, "シンボルを足す");
            Assert.That(same, Is.Empty, "シンボルが違えば、どのプログラムも作り直す");
            Assert.That(Output(extra["SkLonely"]), Is.Not.EqualTo(Output(plain["SkLonely"])), "#if で SkLonely の出力が変わる（変わらないなら、テストの形を見直す）");
        }

        // ---- 自動の比べ ----------------------------------------------------------------------------

        /// <summary>
        /// 変更分だけの書き換えの自動の比べ（IncrementalFuzzTests）の材料と編集を使い、編集を重ねる。
        /// 毎段、指紋が前の段と同じプログラムは、出力も前の段と同じことを確かめる。飛ばせたプログラムが実際にあることも数える。
        /// 長い（2 個で約 1.5〜2.5 分）ので、カテゴリー RandomEdits を付け、CI では外す（#260。手元の全部のテスト・push の前の最終確認では流す）
        /// </summary>
        [Category("RandomEdits")]
        [TestCase(1, 20)]
        [TestCase(2, 20)]
        public void RandomEditsNeverKeepTheFingerprintOfAChangedProgram(int seed, int steps)
        {
            var z = new IncrementalFuzzTests.Fuzz { Rng = new Random(seed), Files = IncrementalFuzzTests.Corpus() };
            CompileResult previous = Compile(z.Files);
            var log = new StringBuilder();
            int kept = 0, changed = 0, compared = 0, reverted = 0;
            for (int step = 1; step <= steps; step++)
            {
                var before = z.Files.ToList();
                var appliedBefore = z.Applied.ToList();
                string edit = IncrementalFuzzTests.Edit(z);
                CompileResult current = UdonSharpTestCompiler.Compile(z.Files.Select(f => new TestSource(f.File, f.Text)).ToArray());
                if (current.HasErrors)
                {
                    // 書けない形になった編集は取り消す
                    reverted++;
                    z.Files = before;
                    z.Applied.Clear();
                    z.Applied.AddRange(appliedBefore);
                    log.AppendLine($"ERR  #{step} {edit}");
                    continue;
                }
                compared++;
                List<string> same = AssertSameFingerprintMeansSameOutput(previous, current, $"#{step} {edit}\nここまで:\n{log}");
                kept += same.Count;
                changed += current.Programs.Count - same.Count;
                log.AppendLine($"#{step} {edit}  kept {same.Count}/{current.Programs.Count}");
                previous = current;
            }
            TestContext.WriteLine($"seed={seed} steps={steps} compared={compared} reverted={reverted} kept={kept} changed={changed}\n{log}");
            Assert.That(kept, Is.GreaterThan(0), "飛ばせたプログラムがない（指紋が毎回変わっている）\n" + log);
        }
    }
}
