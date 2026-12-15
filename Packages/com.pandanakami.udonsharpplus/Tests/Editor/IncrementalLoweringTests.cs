using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 変更分だけの書き換え（#204）。前回のキャッシュから、変えたファイルとそれに関係するファイルだけを書き換えた結果が、
    /// 同じソースを全部書き換えた結果と同じになること
    /// </summary>
    // 重いクラス（#297）。コミットの前のテストでは、カテゴリー Slow を外す（wiki「テストの運用」）
    [Category("Slow")]
    public class IncrementalLoweringTests
    {
        private const string User = @"using UdonSharp;
using UnityEngine;
public class IncUser : UdonSharpBehaviour
{
    private Counter _counter = new Counter();
    private void Start()
    {
        _counter.Add(1);
        var pair = (_counter.Value, ""a"");
        Debug.Log(pair.Item1 + pair.Item2 + Twice(3));
        int Twice(int x) => x * 2;
    }
}";

        private const string Other = @"using UdonSharp;
using UnityEngine;
public class IncOther : UdonSharpBehaviour
{
    private void Start()
    {
        var p = new { Name = ""x"", Score = 1 };
        Debug.Log(p.Name + p.Score);
    }
}";

        private const string CounterSource = @"public class Counter
{
    public int Value;
    public void Add(int n) { Value += n; }
}";

        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine("Temp", "UdonSharpPlusTests", "Incremental-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            IncrementalLowering.CachePathOverride = Path.Combine(_root, "cache.json");
            IncrementalLowering.EnabledOverride = true;
            IncrementalLowering.LaunchDoneOverride = false;
        }

        [TearDown]
        public void TearDown()
        {
            IncrementalLowering.CachePathOverride = null;
            IncrementalLowering.EnabledOverride = null;
            IncrementalLowering.LaunchDoneOverride = null;
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        /// <summary>sources を書き換え、書き換え後のソース（ファイル名 → 中身。書き換えなかったファイルは元のまま）と、書き換えの様子を返す</summary>
        private (string[] Texts, string Summary) Lower(string name, params TestSource[] sources)
        {
            string dir = Path.Combine(_root, name);
            CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, dir, sources);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
            string summary = IncrementalLowering.LastSummary;
            string[] texts = sources.Select(s =>
            {
                // パスを書いたソース（U# の asmdef の真似。#272）は、そのパスに出る
                string path = s.FileName.StartsWith("Assets/", StringComparison.Ordinal) || s.FileName.StartsWith("Packages/", StringComparison.Ordinal)
                    ? Path.Combine(dir, s.FileName)
                    : Path.Combine(dir, "Assets", "UdonSharpPlusTests", s.FileName);
                return File.Exists(path) ? File.ReadAllText(path) : s.Text;
            }).ToArray();
            return (texts, summary);
        }

        /// <summary>同じソースを、キャッシュを使わずに全部書き換えた結果</summary>
        private string[] Full(string name, params TestSource[] sources)
        {
            IncrementalLowering.EnabledOverride = false;
            try
            {
                return Lower(name, sources).Texts;
            }
            finally
            {
                IncrementalLowering.EnabledOverride = true;
            }
        }

        private static TestSource[] Sources(string user, string other, string counter) =>
            new[] { new TestSource("IncUser.cs", user), new TestSource("IncOther.cs", other), new TestSource("Counter.cs", counter) };

        [Test]
        public void TheFirstCompileAfterLaunchLowersEverything()
        {
            var (_, summary) = Lower("first", Sources(User, Other, CounterSource));
            Assert.That(summary, Does.StartWith("full (first compile after launch)"));
            Assert.That(File.Exists(IncrementalLowering.CachePathOverride), "全部を書き換えたあと、キャッシュを作る");
        }

        [Test]
        public void EditingTheBodyOfABehaviourLowersOnlyThatFile()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;

            string edited = User.Replace("_counter.Add(1);", "_counter.Add(5);");
            var (texts, summary) = Lower("inc", Sources(edited, Other, CounterSource));
            Assert.That(summary, Does.StartWith("incremental (changed 1, rewritten 1,"));
            Assert.That(texts, Is.EqualTo(Full("full", Sources(edited, Other, CounterSource))));
        }

        /// <summary>
        /// U# の asmdef（パッケージの中に置き、そのアセンブリだけのシンボルがある）のファイルと、Assembly-CSharp のファイルを、
        /// それぞれ編集しても、全部の書き換えと同じになる（#272）
        /// </summary>
        [Test]
        public void EditingFilesInAnUdonSharpAsmdefStaysCorrect()
        {
            TestSource[] Files(string library, string user) => new[]
            {
                new TestSource("Packages/com.example.mylib/Runtime/Library.cs", library, new[] { "MYLIB" }),
                new TestSource("AsmUser.cs", user),
            };
            string library0 = AssemblyPlacementTests.Library, user0 = AssemblyPlacementTests.User;
            Lower("base", Files(library0, user0));
            IncrementalLowering.LaunchDoneOverride = true;

            string user1 = user0.Replace("sq.L.Add(2);", "sq.L.Add(7);");
            var (texts, summary) = Lower("inc1", Files(library0, user1));
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts, Is.EqualTo(Full("full1", Files(library0, user1))), summary);

            string library1 = library0.Replace("return S * S;", "return S * S + 1;");
            (texts, summary) = Lower("inc2", Files(library1, user1));
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts, Is.EqualTo(Full("full2", Files(library1, user1))), summary);
        }

        /// <summary>
        /// #if UNITY_EDITOR で囲んだエディタ用クラスだけのファイルを足す・消す（#273。#249 の手順の 3）。
        /// 足しても消しても、全部の書き換えと同じになり、エラーが出ない
        /// </summary>
        [Test]
        public void AddingAndRemovingAFileOfEditorClasses()
        {
            TestSource[] withProbe = CompileVariantTests.Sources("EditorClassesInTheirOwnFile");
            TestSource[] without = withProbe.Where(s => s.FileName != "PlusEditorProbe.cs").ToArray();
            Assert.That(without.Length, Is.EqualTo(withProbe.Length - 1));

            Lower("base", without);
            IncrementalLowering.LaunchDoneOverride = true;

            var (added, summary) = Lower("added", withProbe);
            Assert.That(added, Is.EqualTo(Full("full-added", withProbe)), summary);

            var (removed, again) = Lower("removed", without);
            Assert.That(removed, Is.EqualTo(Full("full-removed", without)), again);
        }

        /// <summary>
        /// 改行コードだけを変える（CRLF → LF → CR、エディタや git の設定で変わる。#276）。
        /// 変更分だけの結果は、全部のときと同じになる
        /// </summary>
        [Test]
        public void ChangingOnlyLineEndingsStaysCorrect()
        {
            string Lf(string s) => s.Replace("\r\n", "\n");
            string Crlf(string s) => Lf(s).Replace("\n", "\r\n");
            string Cr(string s) => Lf(s).Replace("\n", "\r");
            Lower("base", Sources(Crlf(User), Crlf(Other), Crlf(CounterSource)));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] step1 = Sources(Lf(User), Crlf(Other), Crlf(CounterSource));
            var (texts, summary) = Lower("lf", step1);
            Assert.That(texts, Is.EqualTo(Full("full-lf", step1)), summary);

            TestSource[] step2 = Sources(Lf(User), Crlf(Other), Cr(CounterSource));
            (texts, summary) = Lower("cr", step2);
            Assert.That(texts, Is.EqualTo(Full("full-cr", step2)), summary);
        }

        /// <summary>
        /// 書き換え直したファイルは、次のコンパイル（変わったファイルがなくても）でも「書き換え直した」ままにする。
        /// U# は 1 回のコンパイルで書き換えを 2 回呼ぶことがあり、2 回目に忘れると、本当のエラーで全部をやり直してしまう
        /// </summary>
        [Test]
        public void AReloweredFileStaysMarkedUntilTheNextFullLowering()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            string edited = User.Replace("_counter.Add(1);", "_counter.Add(5);");
            Lower("inc", Sources(edited, Other, CounterSource));
            Assert.That(IncrementalLowering.LastRelowered, Is.EquivalentTo(new[] { "Assets/UdonSharpPlusTests/IncUser.cs" }));

            var (_, summary) = Lower("again", Sources(edited, Other, CounterSource));
            Assert.That(summary, Does.StartWith("incremental (nothing to rewrite)"));
            Assert.That(IncrementalLowering.LastRelowered, Is.EquivalentTo(new[] { "Assets/UdonSharpPlusTests/IncUser.cs" }));
        }

        /// <summary>
        /// 本文の値を変える以外の編集（メンバーを足す・シグネチャを変える・クラスを使わなくする・使い始める など）でも、
        /// 変更分だけの結果は、全部のときと同じになる（全部に切り替わってもよい）
        /// </summary>
        [TestCase("Counter", "public void Add(int n) { Value += n; }", "public int Bonus = 2; public void Add(int n) { Value += n; } public int Twice() { return Value * 2 + Bonus; }", TestName = "PlainClass_AddMembers")]
        [TestCase("Counter", "public void Add(int n) { Value += n; }", "public void Add(int n, int m = 1) { Value += n * m; }", TestName = "PlainClass_ChangeSignature")]
        [TestCase("User", "private void Start()", "public int extra = 4; public int Extra(int k) { return k + extra; } private void Start()", TestName = "Behaviour_AddMembers")]
        [TestCase("User", "_counter.Add(1);", "_counter.Add(1); Debug.Log(new Counter().Value);", TestName = "Behaviour_NewUseOfAClass")]
        [TestCase("User", "private Counter _counter = new Counter();", "private int _counterGone;", TestName = "Behaviour_StopUsingAClass")]
        [TestCase("Other", "Debug.Log(p.Name + p.Score);", "System.Func<int, int> f = x => x + p.Score; Debug.Log(p.Name + f(2));", TestName = "Behaviour_AddLambda")]
        [TestCase("Other", "Debug.Log(p.Name + p.Score);", "var q = (p.Score, 1.5f); Debug.Log(p.Name + q.Item2);", TestName = "Behaviour_AddTuple")]
        [TestCase("User", @"var pair = (_counter.Value, ""a"");", @"var pair = new { Item1 = _counter.Value, Item2 = ""a"" };", TestName = "Behaviour_TupleToAnonymous")]
        public void OtherKindsOfEditsMatchTheFullLowering(string file, string from, string to)
        {
            // クラスを使わなくする編集は、フィールドの宣言だけで使うようにしておく（宣言を消すと、使わなくなる）
            string user = file == "User" && from == "private Counter _counter = new Counter();"
                ? User.Replace("_counter.Add(1);", "").Replace("_counter.Value", "1")
                : User;
            Lower("base", Sources(user, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;

            string Edit(string name, string text) => name == file ? Replace(text) : text;
            string Replace(string text)
            {
                Assert.That(text, Does.Contain(from), "編集する場所がない");
                return text.Replace(from, to);
            }
            TestSource[] edited = Sources(Edit("User", user), Edit("Other", Other), Edit("Counter", CounterSource));
            var (texts, summary) = Lower("inc", edited);
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
        }

        /// <summary>
        /// ジェネリックメソッドの写し（Same__float など）は、宣言したクラスに作る。呼ぶ側で新しい型引数を使い始めたら、宣言したファイルも書き換える。
        /// 拡張メソッド（1.5f.Same()）・型引数の推論では、呼ぶ側にクラスの名前が出てこない
        /// </summary>
        [TestCase("float f = 1.5f.Same();", TestName = "GenericMethod_ExtensionWithInference")]
        [TestCase("float f = GenUtil.Max<float>(1f, 2f);", TestName = "GenericMethod_StaticWithTypeArgument")]
        [TestCase("float f = GenUtil.Max(1f, 2f);", TestName = "GenericMethod_StaticWithInference")]
        public void NewTypeArgumentsOfAGenericMethodAreLowered(string added)
        {
            const string util = @"public static class GenUtil
{
    public static T Same<T>(this T v) { return v; }
    public static T Max<T>(T a, T b) { return b; }
}";
            const string caller = @"using UdonSharp;
using UnityEngine;
public class GenCaller : UdonSharpBehaviour
{
    private void Start()
    {
        int i = 3.Same() + GenUtil.Max<int>(1, 2);
        // ADD
        Debug.Log(i);
    }
}";
            const string other = @"using UdonSharp;
using UnityEngine;
public class GenOther : UdonSharpBehaviour
{
    private void Start() { Debug.Log(""x"".Same() + GenUtil.Max(1.0, 2.0)); }
}";
            TestSource[] Files(string c) => new[]
            {
                new TestSource("GenUtil.cs", util), new TestSource("GenCaller.cs", c), new TestSource("GenOther.cs", other),
            }.Concat(Enumerable.Range(0, 6).Select(i => new TestSource($"Pad{i}.cs",
                $"using UdonSharp;\npublic class Pad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            Lower("base", Files(caller));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(caller.Replace("// ADD", added + " i += (int)f;"));
            var (texts, summary) = Lower("inc", edited);
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
        }

        private const string LocalUserA = @"using UdonSharp;
using UnityEngine;
public class LocA : UdonSharpBehaviour
{
    private Counter _c = new Counter();
    private void Start()
    {
        _c.Add(2);
        System.Func<int, int> g = x => x * 3;
        var box = new LocBox<int>(4);
        var p = new { A = 1, B = 2 };
        Debug.Log(_c.Value + g(1) + box.Get() + p.A);
    }
}";

        private const string LocalUserB = @"using UdonSharp;
using UnityEngine;
public class LocB : UdonSharpBehaviour
{
    private void Start()
    {
        int v = 1;
        // EDIT
        Debug.Log(v);
    }
    private int F(int x) { return x + 1; }
}";

        private static TestSource[] LocalFiles(string b, string counter = CounterSource) => new[]
        {
            new TestSource("Counter.cs", counter), new TestSource("LocA.cs", LocalUserA), new TestSource("LocB.cs", b),
            new TestSource("LocBox.cs", "public class LocBox<T> { private T _v; public LocBox(T v) { _v = v; } public T Get() { return _v; } }"),
        }.Concat(Enumerable.Range(0, 6).Select(i => new TestSource($"Pad{i}.cs",
            $"using UdonSharp;\npublic class Pad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        /// <summary>
        /// ほかのビヘイビアでもう使っているクラス・デリゲート型を、あるビヘイビアで使い始める・やめる（#244）。
        /// 増える・減るのは、そのビヘイビアの中の写し（__cls_）・中継メソッド（__dlg_）だけなので、全部にしない
        /// （同じクラス・デリゲート型を使うファイルは、写し・生成したクラスの仲間として一緒に書き換えることがある）
        /// </summary>
        [TestCase("var c = new Counter(); c.Add(v); v = c.Value;", false, TestName = "Local_StartUsingAClass")]
        [TestCase("var c = new Counter(); c.Add(v); v = c.Value;", true, TestName = "Local_StopUsingAClass")]
        [TestCase("System.Func<int, int> h = x => x + 1; v = h(2);", false, TestName = "Local_AddAStaticLambda")]
        [TestCase("System.Func<int, int> h = x => x + 1; v = h(2);", true, TestName = "Local_RemoveAStaticLambda")]
        [TestCase("System.Func<int, int> h = x => x + v; v = h(2);", false, TestName = "Local_AddAClosure")]
        [TestCase("System.Func<int, int> h = x => x + v; v = h(2);", true, TestName = "Local_RemoveAClosure")]
        [TestCase("System.Func<int, int> h = F; v = h(2);", false, TestName = "Local_AddAMethodGroup")]
        [TestCase("System.Func<int, int> h = F; v = h(2);", true, TestName = "Local_RemoveAMethodGroup")]
        [TestCase("var b = new LocBox<int>(v); v = b.Get();", false, TestName = "Local_StartUsingAGenericClass")]
        [TestCase("var b = new LocBox<int>(v); v = b.Get();", true, TestName = "Local_StopUsingAGenericClass")]
        [TestCase("var p = new { A = v, B = 2 }; v = p.A + p.B;", false, TestName = "Local_StartUsingAnAnonymousShape")]
        [TestCase("var p = new { A = v, B = 2 }; v = p.A + p.B;", true, TestName = "Local_StopUsingAnAnonymousShape")]
        public void UsesLocalToABehaviourLowerOnlyThatFile(string statement, bool remove)
        {
            string with = LocalUserB.Replace("// EDIT", statement);
            string before = remove ? with : LocalUserB, after = remove ? LocalUserB : with;
            Lower("base", LocalFiles(before));
            IncrementalLowering.LaunchDoneOverride = true;

            var (texts, summary) = Lower("inc", LocalFiles(after));
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", LocalFiles(after))), summary);
            Assert.That(summary, Does.StartWith("incremental (changed 1,"));
        }

        /// <summary>
        /// 足あとの検査をゆるめた（#244）すぐ外側の編集。全部に切り替わってもよいが、結果は全部のときと同じ
        /// </summary>
        [TestCase("System.Func<string, int> h = s => s.Length; v = h(\"ab\");", false, TestName = "Near_NewDelegateType")]
        [TestCase("System.Func<string, int> h = s => s.Length; v = h(\"ab\");", true, TestName = "Near_LastUseOfADelegateType")]
        [TestCase("var b = new LocBox<float>(1f); v = (int)b.Get();", false, TestName = "Near_NewTypeArgumentOfAGenericClass")]
        [TestCase("var b = new LocBox<float>(1f); v = (int)b.Get();", true, TestName = "Near_LastUseOfATypeArgument")]
        [TestCase("System.Func<int, int> h = x => x + 1; h += x => x * 2; v = h(2);", false, TestName = "Near_FirstCombine")]
        [TestCase("System.Func<int, int> h = x => x + 1; h += x => x * 2; v = h(2);", true, TestName = "Near_LastCombine")]
        [TestCase("var q = new { C = \"x\" }; v = q.C.Length;", false, TestName = "Near_NewAnonymousShape")]
        [TestCase("var q = new { A = v, B = 2 }; v = q.Equals(new { A = 1, B = 2 }) ? 1 : 0;", false, TestName = "Near_KnownShapeWithANewHelper")]
        [TestCase("var c = new Counter(); System.Func<int, int> h = x => x + c.Value; v = h(1);", false, TestName = "Near_ClassAndClosure")]
        public void EditsNextToTheLocalRuleMatchTheFullLowering(string statement, bool remove)
        {
            string with = LocalUserB.Replace("// EDIT", statement);
            Lower("base", LocalFiles(remove ? with : LocalUserB));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = LocalFiles(remove ? LocalUserB : with);
            var (texts, summary) = Lower("inc", edited);
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
        }

        /// <summary>
        /// 普通のクラスにラムダを足す・消す（#244）。振り分け（__static）に入るので、そのデリゲート型を使うファイルも一緒に書き換える（全部にはしない）
        /// </summary>
        [TestCase(false, TestName = "PlainClass_AddALambda")]
        [TestCase(true, TestName = "PlainClass_RemoveALambda")]
        public void ALambdaInAPlainClassLowersTheCallersOfThatDelegateType(bool remove)
        {
            string with = CounterSource.Replace("public void Add(int n) { Value += n; }",
                "public void Add(int n) { Value += n; } public int Apply() { System.Func<int, int> k = x => x + 1; return k(Value); }");
            string b = LocalUserB.Replace("// EDIT", "var c = new Counter(); v = c.Value;");
            string before = remove ? with : CounterSource, after = remove ? CounterSource : with;
            Lower("base", LocalFiles(b, before));
            IncrementalLowering.LaunchDoneOverride = true;

            var (texts, summary) = Lower("inc", LocalFiles(b, after));
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", LocalFiles(b, after))), summary);
            Assert.That(summary, Does.StartWith("incremental (changed 1,"));
        }

        private const string CrossUtil = @"public static class XUtil
{
    public static T Pick<T>(T a, T b, bool first) { return first ? a : b; }
    public static T Same<T>(this T v) { return v; }
    public static int Twice(int x) { return x * 2; }
}";

        private const string CrossShapes = @"public interface IXShape { int Area(); }
public class XSquare : IXShape { public int S = 2; public int Area() { return S * S; } }
public class XCircle : IXShape { public int R = 3; public int Area() { return R * 3; } }
public class XBox { public int N = 4; public int Area() { return N; } }
public static class XMaker { public static XBox Make() { return new XBox(); } }
public class XHold { public IXShape S; public int Get() { return S == null ? 0 : S.Area(); } }";

        private static string CrossBehaviour(string name, string head, string body) =>
            head + "using UdonSharp;\nusing UnityEngine;\npublic class " + name + " : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        int v = 1;\n" +
            body + "\n        Debug.Log(v);\n    }\n}";

        private static TestSource[] CrossFiles(string a, string b, string headB = "") => new[]
        {
            new TestSource("XUtil.cs", CrossUtil), new TestSource("XShapes.cs", CrossShapes),
            new TestSource("XA.cs", CrossBehaviour("XA", "", a)), new TestSource("XB.cs", CrossBehaviour("XB", headB, b)),
        }.Concat(Enumerable.Range(0, 6).Select(i => new TestSource($"XPad{i}.cs",
            $"using UdonSharp;\npublic class XPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        /// <summary>
        /// ほかのファイルに置く写し・振り分けの組が、使う側すべてで決まり、呼ぶ側に宣言したクラスの名前が出ないことがある形（#248。小さな材料の自動の比べで見つけたもの）。
        /// a・b は 2 つのビヘイビアの本文、edit は b の書き換え（from → to）。全部に切り替わってもよいが、結果は全部のときと同じ、エラーも出ない
        /// </summary>
        // 見つけたもの：ジェネリックメソッドの写しが、最後の使う側がやめても、宣言したファイルに残っていた
        [TestCase("v += XUtil.Pick<int>(v, 1, true);", "Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", "", "Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", "", TestName = "Cross_LastUseOfAGenericMethodTypeArgument")]
        // 見つけたもの：拡張メソッドを、ほかのファイルで初めて呼ぶと、宣言したファイルが材料に入らず CS1061 になっていた
        [TestCase("v += v.Same();", "v += 2;", "", "v += 2;", "Debug.Log(\"s\".Same()); v += 2;", TestName = "Cross_FirstCallOfAnExtensionMethod")]
        // 似た形：拡張メソッドのジェネリックの、最後の使いをやめる
        [TestCase("v += v.Same();", "Debug.Log(\"s\".Same());", "", "Debug.Log(\"s\".Same());", "", TestName = "Cross_LastUseOfAnExtensionTypeArgument")]
        // 似た形：using static で初めて呼ぶ（呼ぶところにはクラスの名前が出ない）
        [TestCase("v += XUtil.Twice(v);", "v += 2;", "using static XUtil;\n", "v += 2;", "v += Twice(v) + Pick<float>(1f, 2f, false) > 0 ? 1 : 0;", TestName = "Cross_FirstCallThroughUsingStatic")]
        // 似た形：戻り値の型だけで使う（XBox の名前が出ない）
        [TestCase("v += 1;", "v += 2;", "", "v += 2;", "var b = XMaker.Make(); v += b.Area();", TestName = "Cross_TypeOnlyThroughAReturnValue")]
        // 似た形：インタフェースの実装クラスを、唯一使っていたファイルがやめる（ほかのファイルの振り分けの case が変わるか）
        [TestCase("IXShape s = new XSquare(); v += s.Area();", "IXShape c = new XCircle(); v += c.Area();", "", "IXShape c = new XCircle(); v += c.Area();", "", TestName = "Cross_LastUserOfAnImplementationStops")]
        public void CrossFileFormsMatchTheFullLowering(string a, string b, string headB, string from, string to)
        {
            Lower("base", CrossFiles(a, b, headB));
            IncrementalLowering.LaunchDoneOverride = true;

            Assert.That(b, Does.Contain(from), "編集する場所がない");
            TestSource[] edited = CrossFiles(a, b.Replace(from, to), headB);
            var (texts, summary) = Lower("inc", edited);
            TestContext.WriteLine(summary);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
        }

        /// <summary>
        /// 普通のクラスを初めて使う・最後の使いをやめる（#243）。全部にせず、そのクラスを宣言したファイルも書き換え直す
        /// （使われないクラスは元に戻すので、宣言したファイルの出力が変わる。インタフェースを実装するクラスで起きる）
        /// </summary>
        [TestCase("v += 2;", "v += 2;", "var b = XMaker.Make(); v += b.Area();", true, TestName = "UsedClass_FirstUseThroughAReturnValue")]
        [TestCase("v += 2;", "v += 2;", "var q = new XSquare(); v += q.Area();", true, TestName = "UsedClass_FirstUseOfAnImplementation")]
        [TestCase("var q = new XSquare(); v += q.Area();", "var q = new XSquare(); v += q.Area();", "v += 2;", true, TestName = "UsedClass_LastUseOfAnImplementationStops")]
        [TestCase("var b = XMaker.Make(); v += b.Area();", "var b = XMaker.Make(); v += b.Area();", "", true, TestName = "UsedClass_LastUseThroughAReturnValueStops")]
        // 中でインタフェースを使うクラス（XHold）は、使われないと宣言したファイルで元に戻すので、宣言したファイルの出力が変わる。
        // 補助メソッドの名前（__if_Area__call）が宣言したファイルに出入りする（#250 で、足あとの検査で見逃すようにした）
        [TestCase("IXShape c = new XCircle(); v += c.Area();", "v += c.Area();", "v += c.Area(); var h = new XHold(); v += h.Get();", true, TestName = "UsedClass_FirstUseOfAClassThatUsesAnInterface")]
        [TestCase("IXShape c = new XCircle(); v += c.Area(); var h = new XHold(); v += h.Get();", " var h = new XHold(); v += h.Get();", "", true, TestName = "UsedClass_LastUseOfAClassThatUsesAnInterfaceStops")]
        public void UsingAPlainClassForTheFirstOrLastTimeStaysIncremental(string b, string from, string to, bool stays)
        {
            Lower("base", CrossFiles("v += 1;", b));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = CrossFiles("v += 1;", b.Replace(from, to));
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            if (stays)
                Assert.That(summary, Does.StartWith("incremental"));

            // 戻す（前回の組と比べるので、キャッシュの組も直っている）
            var (back, again) = Lower("back", CrossFiles("v += 1;", b));
            Assert.That(back, Is.EqualTo(Full("full2", CrossFiles("v += 1;", b))), again);
            if (stays)
                Assert.That(again, Does.StartWith("incremental"));
        }

        /// <summary>
        /// ジェネリックメソッドの写し（Pick__string など）が増えた・減ったときも、全部にせず、宣言したファイルと使うファイルを書き換える（#251）。
        /// ほかのファイル（XC）が別の型引数で使っている写しは消えない。XC は、using static・拡張メソッドで、呼ぶところにクラスの名前が出ない
        /// </summary>
        [TestCase("v += XUtil.Pick<int>(v, 1, true);", "Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", "", TestName = "MethodCopy_LastUseStops")]
        [TestCase("v += 2;", "v += 2;", "Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", TestName = "MethodCopy_NewTypeArgument")]
        [TestCase("v += 2;", "v += 2;", "Debug.Log(\"s\".Same());", TestName = "MethodCopy_NewExtensionTypeArgument")]
        [TestCase("Debug.Log(\"s\".Same());", "Debug.Log(\"s\".Same());", "", TestName = "MethodCopy_LastExtensionUseStops")]
        [TestCase("v += 2;", "v += 2;", "Debug.Log(XUtil.Pick(1.5f, 2.5f, true));", TestName = "MethodCopy_SameTypeArgumentAsAnotherFile")]
        public void GenericMethodCopiesStayIncremental(string b, string from, string to)
        {
            const string c = "using static XUtil;\n";
            TestSource[] Files(string bb) => CrossFiles("v += 1;", bb).Concat(new[]
            {
                new TestSource("XC.cs", CrossBehaviour("XC", c, "Debug.Log(Pick(1.5f, 2.5f, false)); v += v.Same();")),
            }).ToArray();
            Lower("base", Files(b));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(b.Replace(from, to));
            var (texts, summary) = Lower("inc", edited);
            string[] full = Full("full", edited);
            Assert.That(texts, Is.EqualTo(full), summary);
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts.Single(t => t.Contains("class XUtil")), Does.Contain("Pick__float").And.Contain("Same__int"), "ほかのファイルが使う写しは残る");
        }

        /// <summary>
        /// 宣言したファイル（XLib.cs）が材料に入るだけのとき（XB は同じファイルの enum だけを使う）、書き換えに入れなかったファイル（XA）が使う写しは、
        /// 材料の出力では減って見える。XA が前回の結果でまだ使っているなら、XLib.cs は書き換え直さない（#255。FeatureTests で、匿名型を型引数にした
        /// 写しを持つファイルが材料に入るたびに、使うファイルがすべて入って全部に切り替わっていた）。
        /// XB が XLib の写しを持つ（XLib のメソッドを呼ぶ）ときは、減った写しが XB にも入らないので、これまでどおり書き換え直す
        /// </summary>
        [TestCase("Debug.Log(XLib.Pick<string>(\"a\", \"b\", true));", "", true, TestName = "MethodCopy_UsedOnlyOutsideTheSubset")]
        [TestCase("Debug.Log(\"s\".Same());", "", true, TestName = "MethodCopy_ExtensionUsedOnlyOutsideTheSubset")]
        [TestCase("Debug.Log(XLib.Pick<string>(\"a\", \"b\", true));", " v += XLib.Twice(v);", false, TestName = "MethodCopy_UsedOutsideButTheEditedFileHostsTheClass")]
        public void CopiesUsedOutsideTheSubsetDoNotRelowerTheirFile(string a, string extraB, bool onlyTheEditedFile)
        {
            const string lib = @"public static class XLib
{
    public static T Pick<T>(T a, T b, bool first) { return first ? a : b; }
    public static T Same<T>(this T v) { return v; }
    public static int Twice(int x) { return x * 2; }
}
public enum XKind { One, Two }";
            TestSource[] Files(string b) => new[]
            {
                new TestSource("XLib.cs", lib),
                new TestSource("XA.cs", CrossBehaviour("XA", "", a)), new TestSource("XB.cs", CrossBehaviour("XB", "", b + extraB)),
            }.Concat(Enumerable.Range(0, 6).Select(i => new TestSource($"XPad{i}.cs",
                $"using UdonSharp;\npublic class XPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            Lower("base", Files("XKind k = XKind.Two; v += (int)k;"));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files("XKind k = XKind.Two; v += (int)k + 1;");
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            Assert.That(summary, Does.StartWith("incremental"));
            if (onlyTheEditedFile)
                Assert.That(summary, Does.StartWith("incremental (changed 1, rewritten 1,"));
        }

        /// <summary>
        /// 普通のクラス（static クラス）のメソッドは、使うビヘイビアの中にすべて写すので、ジェネリックメソッドの写しが減ると、
        /// そのクラスを使うほかのビヘイビア（XA・XD。減った写しは呼ばない）の中の写しも減る（#251 の自動の比べで見つけた。前回の結果が残っていた）
        /// </summary>
        [TestCase("Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", "", TestName = "MethodCopy_OtherHostsLoseTheCopy")]
        [TestCase("v += 2;", "Debug.Log(XUtil.Pick<string>(\"a\", \"b\", true));", TestName = "MethodCopy_OtherHostsGainTheCopy")]
        // 見つけた形：using static で呼ぶファイルが、同じ編集で別の型引数を足し、最後の使いをやめる
        [TestCase("v += Pick<int>(v, 32, false); Debug.Log(Pick(\"a\", \"b\", true));", "v += Pick<int>(v, 32, false); v += Pick<int>(v, 17, false);", TestName = "MethodCopy_UsingStaticSwapsTheTypeArgument")]
        public void HostsOfAClassFollowItsMethodCopies(string from, string to)
        {
            TestSource[] Files(string b) => CrossFiles("v += XUtil.Twice(v);", b, "using static XUtil;\n").Concat(new[]
            {
                new TestSource("XD.cs", CrossBehaviour("XD", "", "v += XUtil.Pick<int>(v, 1, true);")),
            }).ToArray();
            Lower("base", Files(from));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(to);
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
        }

        // ---- インタフェースの補助メソッド（__if_）を足あとの検査で見逃す（#250） ----

        private const string IfCall = "IXShape s = new XSquare(); v += s.Area();";
        private const string IfIs = "object o = new XCircle(); if (o is IXShape) v += 1;";

        private static TestSource[] IfFiles(string baseBody, string derivedBody, string holdBody, string partA, string partB, string user) => new[]
        {
            new TestSource("XShapes.cs", CrossShapes),
            // 基底と派生のビヘイビア：両方に同じ名前の補助メソッドができると、派生の側の名前を変える（#111）
            new TestSource("IfBase.cs", "using UdonSharp;\nusing UnityEngine;\npublic class IfBase : UdonSharpBehaviour\n{\n    public virtual void Run()\n    {\n        int v = 1;\n" + baseBody + "\n        Debug.Log(v);\n    }\n}"),
            new TestSource("IfDerived.cs", "using UnityEngine;\npublic class IfDerived : IfBase\n{\n    public override void Run()\n    {\n        int v = 2;\n" + derivedBody + "\n        Debug.Log(v);\n    }\n}"),
            // 普通のクラスの中で、インタフェースのメソッドを呼ぶ（補助メソッドは普通のクラスの中にでき、使うビヘイビアへ写す）
            new TestSource("IfHold.cs", "public class IfHold\n{\n    public int Get()\n    {\n        int v = 0;\n" + holdBody + "\n        return v;\n    }\n}"),
            new TestSource("IfHoldUser.cs", CrossBehaviour("IfHoldUser", "", "var h = new IfHold(); v += h.Get();")),
            // partial のビヘイビア（別のファイルの部分）
            new TestSource("IfPartA.cs", "using UdonSharp;\nusing UnityEngine;\npublic partial class IfPart : UdonSharpBehaviour\n{\n    private void Start()\n    {\n        int v = 1;\n" + partA + "\n        Debug.Log(v + More());\n    }\n}"),
            new TestSource("IfPartB.cs", "public partial class IfPart\n{\n    private int More()\n    {\n        int v = 0;\n" + partB + "\n        return v;\n    }\n}"),
            new TestSource("IfUser.cs", CrossBehaviour("IfUser", "", user)),
        }.Concat(Enumerable.Range(0, 8).Select(i => new TestSource($"IfPad{i}.cs",
            $"using UdonSharp;\npublic class IfPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        /// <summary>
        /// ビヘイビアが初めてインタフェースのメソッドを呼ぶ・呼ぶのをやめる・is で確かめる。補助メソッドが増えても減っても、全部にせず、全部のときと同じ（#250）。
        /// 基底と派生（名前の付け替え #111）、普通のクラスの中、partial の別のファイルの部分でも同じ
        /// </summary>
        // ふつうのビヘイビア
        [TestCase(5, "v += 2;", IfCall, TestName = "If_FirstCall")]
        [TestCase(5, IfCall, "v += 2;", TestName = "If_LastCallStops")]
        [TestCase(5, "v += 2;", IfIs, TestName = "If_FirstIs")]
        // 基底が初めて呼ぶ（派生はもう呼んでいる）→ 派生の側の補助メソッドの名前が変わる。やめると元に戻る
        [TestCase(0, "v += 2;", IfCall, TestName = "If_BaseStartsCallingWhileTheDerivedCalls")]
        [TestCase(0, IfCall, "v += 2;", TestName = "If_BaseStopsCallingWhileTheDerivedCalls")]
        // 派生が初めて呼ぶ（基底はもう呼んでいる）
        [TestCase(1, "v += 2;", IfCall, TestName = "If_DerivedStartsCallingWhileTheBaseCalls")]
        // 普通のクラスの中で、初めて呼ぶ・やめる
        [TestCase(2, "v += 2;", IfCall, TestName = "If_PlainClassStartsCalling")]
        [TestCase(2, IfCall, "v += 2;", TestName = "If_PlainClassStopsCalling")]
        // partial の別のファイルの部分で、初めて呼ぶ（もう一方の部分はもう呼んでいる）・やめる
        [TestCase(4, "v += 2;", IfCall, TestName = "If_OtherPartStartsCalling")]
        [TestCase(4, IfCall, "v += 2;", TestName = "If_OtherPartStopsCalling")]
        // partial の両方で初めて呼ぶ（もう一方の部分は呼んでいない）
        [TestCase(3, "v += 2;", IfCall, TestName = "If_PartStartsCallingAlone")]
        public void InterfaceHelpersStayIncremental(int slot, string from, string to)
        {
            // 編集する場所（slot）以外は、それぞれの形の前提にする：基底・派生・普通のクラス・partial の一方・ほかのビヘイビア
            string[] Bodies(string body)
            {
                string[] b = { IfCall, IfCall, "v += 2;", IfCall, "v += 2;", "v += 2;" };
                if (slot == 1) b[0] = IfCall;
                if (slot == 3) { b[3] = "v += 2;"; b[4] = "v += 2;"; }
                int at = slot == 0 ? 0 : slot == 1 ? 1 : slot == 2 ? 2 : slot == 3 ? 3 : slot == 4 ? 4 : 5;
                b[at] = body;
                return b;
            }
            TestSource[] Files(string body)
            {
                string[] b = Bodies(body);
                return IfFiles(b[0], b[1], b[2], b[3], b[4], b[5]);
            }
            Lower("base", Files(from));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(to);
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            Assert.That(summary, Does.StartWith("incremental"));

            // 戻す（続けて変更分だけ）
            var (back, again) = Lower("back", Files(from));
            Assert.That(back, Is.EqualTo(Full("full2", Files(from))), again);
            Assert.That(again, Does.StartWith("incremental"));
        }

        // ---- #290 の待ち（ToUniTask・LoadStringAsync・RequestSerializationAsync・トークン）。完了のイベント・受け取り券のメソッドは組の基底に置くので、
        //      派生・partial のほかの部分で初めて待つと、基底のファイルの出力も変わる（#301） ----

        private const string XwHead = "using System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Components;\nusing VRC.SDK3.Image;\nusing VRC.SDK3.Rendering;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDKBase;\nusing VRC.Udon.Common;\n";
        private const string XwNone = "n += 1;";

        private static TestSource[] XwFiles(string baseBody, string derivedBody, string partA, string partB) => new[]
        {
            new TestSource("XwIncBase.cs", XwHead + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic class XwIncBase : UdonSharpBehaviour\n{\n" +
                "    public GameObject target; public Texture tex; public VRCUrl url; public Material mat; public int n;\n" +
                "    protected VRCImageDownloader _loader = new VRCImageDownloader();\n    protected CancellationTokenSource _cts = new CancellationTokenSource();\n" +
                "    public async UniTask BaseRun()\n    {\n        await UniTask.Yield();\n" + baseBody + "\n    }\n}"),
            new TestSource("XwIncDerived.cs", XwHead + "public class XwIncDerived : XwIncBase\n{\n    public async UniTask DerivedRun()\n    {\n        await UniTask.Yield();\n" + derivedBody + "\n    }\n}"),
            new TestSource("XwIncPartA.cs", XwHead + "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]\npublic partial class XwIncPart : UdonSharpBehaviour\n{\n" +
                "    public GameObject target; public Texture tex; public VRCUrl url; public Material mat; public int n;\n" +
                "    protected VRCImageDownloader _loader = new VRCImageDownloader();\n    protected CancellationTokenSource _cts = new CancellationTokenSource();\n" +
                "    public async UniTask ARun()\n    {\n        await UniTask.Yield();\n" + partA + "\n    }\n}"),
            new TestSource("XwIncPartB.cs", XwHead + "public partial class XwIncPart\n{\n    public async UniTask BRun()\n    {\n        await UniTask.Yield();\n" + partB + "\n    }\n}"),
        }.Concat(Enumerable.Range(0, 8).Select(i => new TestSource($"XwPad{i}.cs",
            $"using UdonSharp;\npublic class XwPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        private const string XwString = "var s = await this.LoadStringAsync(url); n = s.Result.Length;";
        private const string XwSer = "var q = await this.RequestSerializationAsync(); n = q.byteCount;";
        private const string XwImage = "var d = await _loader.DownloadImage(url, mat, this, null).ToUniTask(); n = d.Result != null ? 1 : 0;";
        private const string XwGpu = "var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask(); n = r.width;";
        private const string XwTween = "await VRCTween.TweenPosition(target, Vector3.one, 0.5f, VRCTweenEase.Linear).ToUniTask();";
        private const string XwToken = "var s = await this.LoadStringAsync(url, _cts.Token); n = s.Result.Length;";
        private const string XwLink = "var c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); c.CancelAfter(100); if (c.IsCancellationRequested) n = 0;";
        private const string XwCancel = "_cts.Cancel(); if (_cts.IsCancellationRequested) n = 0;";
        // キャンセルを catch で受け止める（#305）・SuppressCancellationThrow（#304）
        private const string XwCatch = "try { var s = await this.LoadStringAsync(url, _cts.Token); n = s.Result.Length; } catch (System.OperationCanceledException) { n = 0; }";
        private const string XwThrowIf = "try { _cts.Token.ThrowIfCancellationRequested(); await UniTask.Yield(); } catch (System.OperationCanceledException) { n = 0; }";
        private const string XwSuppress = "bool c = await UniTask.Delay(10, cancellationToken: _cts.Token).SuppressCancellationThrow(); if (c) n = 0;";

        /// <summary>
        /// 基底・派生・partial の一方で、初めて待つ・待つのをやめる。変更分だけでも、全部のときと同じ（#301）。
        /// slot：0 基底・1 派生・2 partial の A・3 partial の B
        /// </summary>
        [TestCase(1, XwNone, XwString, TestName = "Xw_DerivedStartsLoadStringAsync")]
        [TestCase(1, XwString, XwNone, TestName = "Xw_DerivedStopsLoadStringAsync")]
        [TestCase(1, XwNone, XwSer, TestName = "Xw_DerivedStartsRequestSerializationAsync")]
        [TestCase(1, XwNone, XwImage, TestName = "Xw_DerivedStartsImage")]
        [TestCase(1, XwNone, XwGpu, TestName = "Xw_DerivedStartsGpuReadback")]
        [TestCase(1, XwNone, XwTween, TestName = "Xw_DerivedStartsTween")]
        [TestCase(1, XwNone, XwToken, TestName = "Xw_DerivedStartsAToken")]
        [TestCase(1, XwNone, XwLink, TestName = "Xw_DerivedStartsLinking")]
        [TestCase(1, XwNone, XwCancel, TestName = "Xw_DerivedCancelsTheBaseSource")]
        [TestCase(0, XwNone, XwString, TestName = "Xw_BaseStartsLoadStringAsync")]
        [TestCase(0, XwString, XwNone, TestName = "Xw_BaseStopsLoadStringAsync")]
        [TestCase(3, XwNone, XwString, TestName = "Xw_OtherPartStartsLoadStringAsync")]
        [TestCase(3, XwString, XwNone, TestName = "Xw_OtherPartStopsLoadStringAsync")]
        [TestCase(3, XwNone, XwSer, TestName = "Xw_OtherPartStartsRequestSerializationAsync")]
        [TestCase(3, XwNone, XwImage, TestName = "Xw_OtherPartStartsImage")]
        [TestCase(3, XwNone, XwTween, TestName = "Xw_OtherPartStartsTween")]
        [TestCase(3, XwNone, XwLink, TestName = "Xw_OtherPartStartsLinking")]
        [TestCase(3, XwNone, XwCancel, TestName = "Xw_OtherPartCancelsTheSource")]
        [TestCase(2, XwNone, XwLink, TestName = "Xw_FirstPartStartsLinking")]
        [TestCase(1, XwNone, XwCatch, TestName = "Xw_DerivedStartsCatching")]
        [TestCase(1, XwCatch, XwNone, TestName = "Xw_DerivedStopsCatching")]
        [TestCase(1, XwToken, XwCatch, TestName = "Xw_DerivedWrapsATokenInACatch")]
        [TestCase(1, XwNone, XwThrowIf, TestName = "Xw_DerivedStartsThrowIfInACatch")]
        [TestCase(1, XwNone, XwSuppress, TestName = "Xw_DerivedStartsSuppressing")]
        [TestCase(0, XwNone, XwCatch, TestName = "Xw_BaseStartsCatching")]
        [TestCase(3, XwNone, XwCatch, TestName = "Xw_OtherPartStartsCatching")]
        [TestCase(3, XwCatch, XwNone, TestName = "Xw_OtherPartStopsCatching")]
        [TestCase(3, XwNone, XwSuppress, TestName = "Xw_OtherPartStartsSuppressing")]
        public void ExternalWaitsMatchTheFullLowering(int slot, string from, string to)
        {
            TestSource[] Files(string body)
            {
                string[] b = { XwNone, XwNone, XwNone, XwNone };
                b[slot] = body;
                return XwFiles(b[0], b[1], b[2], b[3]);
            }
            Lower("base", Files(from));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(to);
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);

            var (back, again) = Lower("back", Files(from));
            Assert.That(back, Is.EqualTo(Full("full2", Files(from))), again);
        }

        /// <summary>
        /// [Conditional]（#307）：呼ぶ側のファイルの出力は、呼ばれるメソッド（別のファイル）の [Conditional] で決まる。
        /// 属性を足す・外す・シンボルを変えると、呼ぶ側のファイルも書き換え直す
        /// </summary>
        [TestCase("", "[Conditional(\"CD_NONE\")]", TestName = "Cd_AddAttribute")]
        [TestCase("[Conditional(\"CD_NONE\")]", "", TestName = "Cd_RemoveAttribute")]
        [TestCase("[Conditional(\"CD_NONE\")]", "[Conditional(\"UNITY_EDITOR\")]", TestName = "Cd_ChangeToADefinedSymbol")]
        public void ConditionalAttributeEditsMatchTheFullLowering(string from, string to)
        {
            TestSource[] Files(string attribute) => new[]
            {
                new TestSource("CdLib.cs", @"using System.Diagnostics;
using UdonSharp;
public static class CdLib
{
    " + attribute + @" public static void Log(string s) { UnityEngine.Debug.Log(s); }
    " + attribute + @" public static void Ext(this int n, string s) { UnityEngine.Debug.Log(s + n); }
    public static CdNote Make() { return new CdNote(); }
}
public class CdNote
{
    " + attribute + @" public void Note(string s) { UnityEngine.Debug.Log(s); }
}
public class CdBase : UdonSharpBehaviour
{
    " + attribute + @" public void Trace(string s) { UnityEngine.Debug.Log(s); }
}
"),
                new TestSource("CdStatic.cs", "using UdonSharp;\npublic class CdStatic : UdonSharpBehaviour { private void Start() { CdLib.Log(\"a\" + name); } }\n"),
                new TestSource("CdVar.cs", "using UdonSharp;\npublic class CdVar : UdonSharpBehaviour { private void Start() { var n = CdLib.Make(); n.Note(\"b\"); } }\n"),
                new TestSource("CdExt.cs", "using UdonSharp;\npublic class CdExt : UdonSharpBehaviour { private void Start() { 3.Ext(\"c\"); } }\n"),
                new TestSource("CdDerived.cs", "using UdonSharp;\npublic class CdDerived : CdBase { private void Start() { Trace(\"d\"); } }\n"),
                new TestSource("CdOther.cs", "using UdonSharp;\npublic class CdOther : UdonSharpBehaviour { private void Start() { UnityEngine.Debug.Log(1); } }\n"),
            };
            Lower("base", Files(from));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(to);
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            // 呼び出しが消える側（CD_NONE）では、4 つの呼ぶ側のどれにも呼び出しが残らない
            string[] removedSide = to.Contains("CD_NONE") ? texts : Full("full-from", Files(from));
            Assert.That(removedSide.Skip(1).Take(4), Has.None.Contains("(\""), string.Join("\n", removedSide));

            var (back, again) = Lower("back", Files(from));
            Assert.That(back, Is.EqualTo(Full("full2", Files(from))), again);
        }

        /// <summary>
        /// 同じ普通のクラス・インタフェースを使うビヘイビアが多くても、1 つの本文を直したときは、ほかの使う側を材料に入れない（#247）。
        /// 前は、使う型を宣言したファイルの、すべての使う側を入れていた（つながりの多いプロジェクトで、6 割を超えて全部になっていた）
        /// </summary>
        [Test]
        public void EditingOneUserOfASharedClassDoesNotPullInTheOtherUsers()
        {
            TestSource[] Files(string first) => new[] { new TestSource("XUtil.cs", CrossUtil), new TestSource("XShapes.cs", CrossShapes) }
                .Concat(Enumerable.Range(0, 8).Select(i => new TestSource($"XU{i}.cs", CrossBehaviour($"XU{i}", "",
                    (i == 0 ? first : $"v += {i};") + " v += XUtil.Twice(v); var c = new XBox(); v += c.Area();")))).ToArray();
            Lower("base", Files("v += 0;"));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files("v += 100;");
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            Assert.That(summary, Does.StartWith("incremental (changed 1, rewritten 1, run 3/"), "直したファイルと、使う型を宣言したファイル 2 つだけ");
        }

        [Test]
        public void EditingAPlainClassAlsoLowersTheFilesThatUseIt()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;

            // 普通のクラスのメソッドは、使う UdonSharpBehaviour の中にコピーされるので、使うファイルも書き換え直す
            string edited = CounterSource.Replace("Value += n;", "Value += n * 2;");
            var (texts, summary) = Lower("inc", Sources(User, Other, edited));
            Assert.That(summary, Does.StartWith("incremental (changed 1, rewritten 2,"));
            Assert.That(texts, Is.EqualTo(Full("full", Sources(User, Other, edited))));
        }

        [Test]
        public void NothingChangedReusesEverything()
        {
            var (before, _) = Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;

            var (texts, summary) = Lower("inc", Sources(User, Other, CounterSource));
            Assert.That(summary, Does.StartWith("incremental (nothing to rewrite)"));
            Assert.That(texts, Is.EqualTo(before));
        }

        [Test]
        public void WhenTheSettingIsOffItAlwaysLowersEverything()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            IncrementalLowering.EnabledOverride = false;

            var (_, summary) = Lower("off", Sources(User.Replace("Add(1)", "Add(2)"), Other, CounterSource));
            Assert.That(summary, Is.Null, "設定がオフなら、変更分だけの書き換えを試さない");
        }

        /// <summary>
        /// 変更分だけで書き換えたあと、U# が書き換えなかったファイルでエラーを出したら、全部でやり直す。
        /// 書き換え直したファイルのエラー（書きかけなど）では、やり直さない
        /// </summary>
        [Test]
        public void AnUdonSharpErrorInAReusedFileRecompilesEverything()
        {
            Action saved = IncrementalLowering.Recompile;
            int recompiled = 0;
            IncrementalLowering.Recompile = () => recompiled++;
            try
            {
                IncrementalLowering.Watching = new System.Collections.Generic.HashSet<string> { "Assets/Edited.cs" };
                IncrementalLowering.OnLog("[<color=#FF00FF>UdonSharp</color>] Assets/Edited.cs(3,5): error CS0103: x", "", UnityEngine.LogType.Error);
                Assert.That(recompiled, Is.EqualTo(0), "書き換え直したファイルのエラーでは、やり直さない");
                // U# がファイルのエラーのあとに出す、ファイルのないエラーでも、やり直さない
                IncrementalLowering.OnLog("[<color=#FF00FF>UdonSharp</color>] U# scripts have compile errors, scene upgrade deferred until script errors are resolved.", "", UnityEngine.LogType.Error);
                Assert.That(recompiled, Is.EqualTo(0), "ファイルのないエラーでは、やり直さない");

                IncrementalLowering.OnLog("[<color=#FF00FF>UdonSharp</color>] Assets/Other.cs(10,1): error CS0246: y", "", UnityEngine.LogType.Error);
                Assert.That(recompiled, Is.EqualTo(1), "書き換えなかったファイルのエラーで、やり直す");
                Assert.That(IncrementalLowering.Watching, Is.Null, "やり直すのは 1 回だけ");

                // エラーなく終わったら、見張りをやめる
                IncrementalLowering.Watching = new System.Collections.Generic.HashSet<string>();
                IncrementalLowering.OnLog("[<color=#0c824c>UdonSharp</color>] Compile of 3 scripts finished in 00:01.000", "", UnityEngine.LogType.Log);
                IncrementalLowering.OnLog("[<color=#FF00FF>UdonSharp</color>] Assets/Other.cs(10,1): error", "", UnityEngine.LogType.Error);
                Assert.That(recompiled, Is.EqualTo(1));
            }
            finally
            {
                IncrementalLowering.Recompile = saved;
                IncrementalLowering.Watching = null;
            }
        }

        /// <summary>
        /// AssetImportWorker の中（#258）では、変更分だけの書き換えを使わず（キャッシュを読まない・書かない）、本体のキャッシュを消さず、
        /// U# のエラーを見張らない（見張ると、worker の中のエラーで本体のキャッシュを消して、本体の次のコンパイルが全部になっていた）
        /// </summary>
        [Test]
        public void AnAssetImportWorkerLeavesTheCacheAlone()
        {
            Action saved = IncrementalLowering.Recompile;
            int recompiled = 0;
            IncrementalLowering.Recompile = () => recompiled++;
            File.WriteAllText(IncrementalLowering.CachePathOverride, "{}");
            IncrementalLowering.EnabledOverride = null;
            ImportWorker.Override = true;
            try
            {
                Assert.That(IncrementalLowering.Enabled, Is.False, "設定がオンでも、変更分だけの書き換えを使わない");
                IncrementalLowering.Clear();
                Assert.That(File.Exists(IncrementalLowering.CachePathOverride), Is.True, "本体のキャッシュを消さない");
                IncrementalLowering.Watching = new System.Collections.Generic.HashSet<string> { "Assets/Edited.cs" };
                IncrementalLowering.OnLog("[<color=#FF00FF>UdonSharp</color>] Assets/Other.cs(10,1): error CS0246: y", "", UnityEngine.LogType.Error);
                Assert.That(recompiled, Is.EqualTo(0), "エラーを見張らない（やり直さない）");
            }
            finally
            {
                ImportWorker.Override = null;
                IncrementalLowering.Recompile = saved;
                IncrementalLowering.Watching = null;
            }
        }

        /// <summary>AssetImportWorker は、コマンドラインの「-name AssetImportWorkerN」で見分ける（ワーカースレッドからも読めるように）</summary>
        [TestCase("Unity.exe -adb2 -batchMode -noUpm -name AssetImportWorker0 -projectPath E:/p -logFile Logs/AssetImportWorker0.log", true)]
        [TestCase("Unity.exe -name AssetImportWorker12", true)]
        [TestCase("Unity.exe -projectPath E:/p -accept-apiupdate", false)]
        [TestCase("Unity.exe -batchmode -projectPath E:/p -runTests -testPlatform EditMode", false)]
        [TestCase("Unity.exe -name", false)]
        [TestCase("Unity.exe -name SomethingElse", false)]
        public void AssetImportWorkersAreFoundByTheCommandLine(string commandLine, bool expected)
        {
            Assert.That(ImportWorker.Detect(commandLine.Split(' ')), Is.EqualTo(expected));
        }

        /// <summary>このエディター（テストを流している本体）は、AssetImportWorker ではない</summary>
        [Test]
        public void ThisEditorIsNotAnAssetImportWorker()
        {
            Assert.That(ImportWorker.IsCurrent, Is.False);
        }

        // ---- 警告・注意（前回の結果を使ったファイルの分も、出し直す） ----

        /// <summary>警告の出るファイル（インタフェースのプロパティは未対応の警告）</summary>
        private const string Warned = @"using UdonSharp;
public interface IWarned
{
    int Value { get; }
    void Run();
}
public class WarnedImpl : UdonSharpBehaviour, IWarned
{
    public int Value => 1;
    public void Run() { }
}";

        /// <summary>注意（USP001：LINQ の結果を変数に入れる）の出るファイル</summary>
        private const string Noticed = @"using System.Collections.Generic;
using System.Linq;
using UdonSharp;
public class Noticed : UdonSharpBehaviour
{
    private List<int> list = new List<int>();
    private void Start()
    {
        var q = list.Where(x => x > 1);
    }
}";

        private CompileResult CompileWithNotices(string name, params TestSource[] sources)
        {
            UdonSharpPlusSettings.NoticeOverride = r => r.Id == "USP001";
            try
            {
                return UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, Path.Combine(_root, name), sources);
            }
            finally
            {
                UdonSharpPlusSettings.NoticeOverride = null;
            }
        }

        private static int Count(CompileResult r, string text) => r.Diagnostics.Concat(r.Logs).Count(l => l.Contains(text));

        [Test]
        public void WarningsAndNoticesOfReusedFilesAreReportedAgain()
        {
            TestSource[] Files(string user) => new[]
            {
                new TestSource("IncUser.cs", user), new TestSource("Counter.cs", CounterSource),
                new TestSource("IWarned.cs", Warned), new TestSource("Noticed.cs", Noticed),
            };
            const string warning = "インタフェースはメソッドのみ対応しています";
            const string notice = ": USP001: ";

            CompileResult full = CompileWithNotices("base", Files(User));
            Assert.That(Count(full, warning), Is.EqualTo(1), string.Join("\n", full.Diagnostics.Concat(full.Logs)));
            Assert.That(Count(full, notice), Is.EqualTo(1), string.Join("\n", full.Diagnostics.Concat(full.Logs)));
            IncrementalLowering.LaunchDoneOverride = true;

            // 警告・注意のないファイルだけを直す：前回の結果を使ったファイルの警告・注意も、1 回ずつ出る
            CompileResult inc = CompileWithNotices("inc", Files(User.Replace("_counter.Add(1);", "_counter.Add(5);")));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental (changed 1, rewritten 1,"));
            Assert.That(Count(inc, warning), Is.EqualTo(1), string.Join("\n", inc.Diagnostics.Concat(inc.Logs)));
            Assert.That(Count(inc, notice), Is.EqualTo(1), string.Join("\n", inc.Diagnostics.Concat(inc.Logs)));
            Assert.That(inc.Diagnostics.Where(d => d.Contains(warning)), Is.EqualTo(full.Diagnostics.Where(d => d.Contains(warning))), "同じ位置・文");

            // 何も変えずにもう一度（U# は 1 回のコンパイルで書き換えを何度か呼ぶ）
            CompileResult again = CompileWithNotices("again", Files(User.Replace("_counter.Add(1);", "_counter.Add(5);")));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental (nothing to rewrite)"));
            Assert.That(Count(again, warning), Is.EqualTo(1));
            Assert.That(Count(again, notice), Is.EqualTo(1));
        }

        /// <summary>
        /// 注意の出るコードを持つ普通のクラスを、初めて使う・最後の使いをやめる（#243）。使われないクラスの注意は出さないので、
        /// 宣言したファイルも書き換え直し、注意を出し直す
        /// </summary>
        [Test]
        public void NoticesOfANewlyUsedClassAppearAndGoAway()
        {
            const string noticedClass = @"using System.Collections.Generic;
using System.Linq;
public class NoticedHelper
{
    private List<int> list = new List<int>();
    public int Run() { var q = list.Where(x => x > 1); return list.Count; }
}";
            const string unused = "public class IncUser2 : UdonSharp.UdonSharpBehaviour { private int _v; private void Start() { _v = 1; } }";
            const string using_ = "public class IncUser2 : UdonSharp.UdonSharpBehaviour { private int _v; private void Start() { _v = new NoticedHelper().Run(); } }";
            TestSource[] Files(string user2) => new[]
            {
                new TestSource("IncUser.cs", User), new TestSource("Counter.cs", CounterSource),
                new TestSource("IncUser2.cs", user2), new TestSource("NoticedHelper.cs", noticedClass),
            }.Concat(Enumerable.Range(0, 4).Select(i => new TestSource($"NPad{i}.cs",
                $"using UdonSharp;\npublic class NPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            const string notice = ": USP001: ";

            CompileResult full = CompileWithNotices("base", Files(unused));
            Assert.That(Count(full, notice), Is.EqualTo(0), "使われないクラスの注意は出ない");
            IncrementalLowering.LaunchDoneOverride = true;

            CompileResult inc = CompileWithNotices("inc", Files(using_));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental"));
            Assert.That(Count(inc, notice), Is.EqualTo(1), string.Join("\n", inc.Diagnostics.Concat(inc.Logs)));

            CompileResult back = CompileWithNotices("back", Files(unused));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental"));
            Assert.That(Count(back, notice), Is.EqualTo(0), string.Join("\n", back.Diagnostics.Concat(back.Logs)));
        }

        [Test]
        public void FixingTheNoticedCodeRemovesTheNotice()
        {
            TestSource[] Files(string noticed) => new[] { new TestSource("IncUser.cs", User), new TestSource("Counter.cs", CounterSource), new TestSource("Noticed.cs", noticed) };
            CompileWithNotices("base", Files(Noticed));
            IncrementalLowering.LaunchDoneOverride = true;

            CompileResult inc = CompileWithNotices("inc", Files(Noticed.Replace("var q = list.Where(x => x > 1);", "int c = list.Count;")));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental"));
            Assert.That(Count(inc, ": USP001: "), Is.EqualTo(0), "直したファイルの古い注意は出ない");
        }

        /// <summary>
        /// 前回の結果を使ったファイルで U# が出すエラー（本パッケージの検査をすり抜けたもの）も、全部を書き換えたときと同じ位置・文で、1 回だけ出る（#279）
        /// </summary>
        [Test]
        public void UdonSharpErrorsOfReusedFilesKeepTheirPosition()
        {
            const string bad = "using System.Collections.Generic; using UdonSharp;\npublic class BadUser : UdonSharpBehaviour\n{\n    private List<int> _l = new List<int> { 1 };\n    private void Start()\n    {\n        var t = (1, \"a\");\n        System.IO.File.Exists(\"x\");\n    }\n}";
            TestSource[] Files(string user) => new[] { new TestSource("IncUser.cs", user), new TestSource("Counter.cs", CounterSource), new TestSource("BadUser.cs", bad) }
                .Concat(Enumerable.Range(0, 4).Select(i => new TestSource($"EPad{i}.cs",
                    $"using UdonSharp;\npublic class EPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            string[] Errors(CompileResult r) => r.Diagnostics.Where(d => d.Contains("File.Exists")).ToArray();

            CompileResult full = CompileWithNotices("base", Files(User));
            Assert.That(Errors(full).Length, Is.EqualTo(1), string.Join("\n", full.Diagnostics));
            Assert.That(Errors(full)[0], Does.Contain("BadUser.cs(8,"));
            IncrementalLowering.LaunchDoneOverride = true;

            CompileResult inc = CompileWithNotices("inc", Files(User.Replace("_counter.Add(1);", "_counter.Add(5);")));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("incremental (changed 1, rewritten 1,"));
            Assert.That(Errors(inc), Is.EqualTo(Errors(full)), string.Join("\n", inc.Diagnostics));
        }

        /// <summary>前回の結果を使ったファイルの位置の印（SourceMap）が、表に戻り、そのファイルを指す（エラー・例外の位置のため）</summary>
        [Test]
        public void MarkersOfReusedFilesPointToTheirFiles()
        {
            var (before, _) = Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            var (texts, summary) = Lower("inc", Sources(User, Other.Replace("Score = 1", "Score = 2"), CounterSource));
            Assert.That(summary, Does.StartWith("incremental"));

            // IncUser（前回の結果を使った）の印
            var ids = System.Text.RegularExpressions.Regex.Matches(texts[0], @"/\*cus@(\d+)\*/").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => long.Parse(m.Groups[1].Value)).Distinct().ToList();
            Assert.That(ids, Is.Not.Empty, texts[0]);
            foreach (long id in ids)
            {
                SourceMap.Entry entry = SourceMap.EntryOf(id);
                Assert.That(entry, Is.Not.Null, "印 " + id);
                Assert.That(entry.FileKey, Is.EqualTo("Assets/UdonSharpPlusTests/IncUser.cs").Or.EqualTo("Assets/UdonSharpPlusTests/Counter.cs"));
            }
        }

        // ---- 間接の依存・後ろ向きの依存 ----

        private const string Chain = @"using UdonSharp;
using UnityEngine;
public class ChainUser : UdonSharpBehaviour
{
    private Middle _m = new Middle();
    private void Start() { Debug.Log(_m.Get()); }
}";
        private const string MiddleSource = @"public class Middle
{
    private Box<int> _box = new Box<int>();
    public int Get() { _box.Put(3); return _box.Take(); }
}";
        private const string BoxSource = @"public class Box<T>
{
    private T _v;
    public void Put(T v) { _v = v; }
    public T Take() { return _v; }
}";

        /// <summary>Behaviour → 普通のクラス → ジェネリッククラスの末端だけを直すと、間に挟まった使う側も書き換え直して、全部のときと同じになる</summary>
        [Test]
        public void EditingTheEndOfAChainRelowersTheBehaviour()
        {
            // ほかとつながらないビヘイビアを足して、関係するファイルの割合（4 割を超えると全部）を実際に近くする（#253）
            TestSource[] Files(string box) => new[] { new TestSource("ChainUser.cs", Chain), new TestSource("Middle.cs", MiddleSource), new TestSource("Box.cs", box) }
                .Concat(Enumerable.Range(0, 4).Select(i => new TestSource($"CPad{i}.cs",
                    $"using UdonSharp;\npublic class CPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            Lower("base", Files(BoxSource));
            IncrementalLowering.LaunchDoneOverride = true;

            string edited = BoxSource.Replace("_v = v;", "_v = v; _v = v;");
            var (texts, summary) = Lower("inc", Files(edited));
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts, Is.EqualTo(Full("full", Files(edited))));
        }

        private const string Shape = @"public interface IShape { int Area(); }";
        private const string Square = @"using UdonSharp;
public class Square : UdonSharpBehaviour, IShape { public int Area() { return 4; } }";
        private const string Circle = @"using UdonSharp;
public class Circle : UdonSharpBehaviour, IShape { public int Area() { return 3; } }";
        private const string ShapeUser = @"using UdonSharp;
using UnityEngine;
public class ShapeUser : UdonSharpBehaviour
{
    public UdonSharpBehaviour target;
    private void Start() { IShape s = (IShape)(object)target; Debug.Log(s.Area()); }
}";

        /// <summary>インタフェースの実装を足す・消すと、直していない呼び出し側も、全部のときと同じになる</summary>
        [Test]
        public void AddingAndRemovingAnImplementationKeepsTheCallersUpToDate()
        {
            var two = new[] { new TestSource("IShape.cs", Shape), new TestSource("Square.cs", Square), new TestSource("ShapeUser.cs", ShapeUser) };
            var three = two.Concat(new[] { new TestSource("Circle.cs", Circle) }).ToArray();
            Lower("base", two);
            IncrementalLowering.LaunchDoneOverride = true;

            var (added, s1) = Lower("added", three);
            Assert.That(s1, Does.StartWith("full (file added"));
            Assert.That(added, Is.EqualTo(Full("full-added", three)));

            var (removed, s2) = Lower("removed", two);
            Assert.That(s2, Does.StartWith("full (file removed"));
            Assert.That(removed, Is.EqualTo(Full("full-removed", two)));
        }

        /// <summary>
        /// 生成するクラス（匿名型・タプル）は、最初に使ったファイルに置く。パスの順で先頭のファイルに足してから、そのファイルを消しても、
        /// ほかのファイルが、なくなった定義を使ったままにならない（コンパイルが通る）
        /// </summary>
        [Test]
        public void MovingTheFirstUserOfAGeneratedClassStillCompiles()
        {
            const string first = @"using UdonSharp;
using UnityEngine;
public class AaaFirst : UdonSharpBehaviour
{
    private void Start() { var p = new { Name = ""x"", Score = 1 }; var t = (1, ""a""); Debug.Log(p.Name + t.Item2); }
}";
            const string later = @"using UdonSharp;
using UnityEngine;
public class ZzzLater : UdonSharpBehaviour
{
    private void Start() { var p = new { Name = ""y"", Score = 2 }; var t = (2, ""b""); Debug.Log(p.Name + t.Item2); }
}";
            var withFirst = new[] { new TestSource("AaaFirst.cs", first), new TestSource("ZzzLater.cs", later) };
            var withoutFirst = new[] { new TestSource("ZzzLater.cs", later) };
            Lower("base", new[] { new TestSource("ZzzLater.cs", later) });
            IncrementalLowering.LaunchDoneOverride = true;

            // 先頭に足すと、生成するクラスが新しいファイルにもでき、前回の結果（ZzzLater の中）と重なる → 全部に切り替える
            var (added, s1) = Lower("added", withFirst);   // Lower の中で、エラーがないことを確かめる
            Assert.That(s1, Does.StartWith("full ("));
            Assert.That(added, Is.EqualTo(Full("full-added", withFirst)));

            // 先頭のファイルを消す。前回の結果（ZzzLater）に定義がなければ全部に切り替え、あればそのまま使う。どちらでも、全部のときと同じ
            var (removed, _) = Lower("removed", withoutFirst);
            Assert.That(removed, Is.EqualTo(Full("full-removed", withoutFirst)));
        }

        [Test]
        public void CheckGeneratedClassesFindsDuplicatesAndMissingDefinitions()
        {
            const string def = "public class __Anon_12 { public int A; }";
            const string use = "class U { void M() { var p = new __Anon_12(); } }";
            Assert.That(IncrementalLowering.CheckGeneratedClasses(new[] { def, use }), Is.Null);
            Assert.That(IncrementalLowering.CheckGeneratedClasses(new[] { def, use + " " + def }), Does.StartWith("generated class declared twice: __Anon_12"));
            Assert.That(IncrementalLowering.CheckGeneratedClasses(new[] { use }), Does.StartWith("generated class missing: __Anon_12"));
            // partial でないユーザーのクラスは見ない（__ で始まらない）
            Assert.That(IncrementalLowering.CheckGeneratedClasses(new[] { "class Foo { }", "class Foo { }" }), Is.Null);
        }

        // ---- 全体で決めるもの（型番号・補助メソッドの名前）は、全部のときの値を使う ----

        private const string Hit = @"public interface IHit { int Power(); }";
        private static string Shot(string name, int power) => "public class " + name + " : IHit { public int Power() { return " + power + "; } }";
        private const string HitUser = @"using UdonSharp;
using UnityEngine;
public class HitUser : UdonSharpBehaviour
{
    private IHit[] _all;
    private void Start()
    {
        _all = new IHit[] { new ShotA(), new ShotB(), new ShotC(), new ShotD(), new ShotE() };
        int sum = 0;
        foreach (IHit h in _all) sum += h.Power();
        Debug.Log(sum);
    }
}";

        private static TestSource[] HitFiles(string shotC) => new[]
        {
            new TestSource("IHit.cs", Hit), new TestSource("HitUser.cs", HitUser),
            new TestSource("ShotA.cs", Shot("ShotA", 1)), new TestSource("ShotB.cs", Shot("ShotB", 2)), new TestSource("ShotC.cs", shotC),
            new TestSource("ShotD.cs", Shot("ShotD", 4)), new TestSource("ShotE.cs", Shot("ShotE", 5)),
        }.Concat(Enumerable.Range(0, 10).Select(i => new TestSource($"Pad{i}.cs",
            $"using UdonSharp;\npublic class Pad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        /// <summary>
        /// インタフェースを実装する普通のクラス（5 つ。型番号の switch で振り分ける）の 1 つの本文だけを直すと、変更分だけで書き換え、
        /// 型番号・補助メソッドの名前は全部のときと同じになる（一部のファイルだけで決め直すと、番号がずれて、別のクラスに振り分けられる）
        /// </summary>
        [Test]
        public void EditingAnImplementationKeepsTheClassNumbers()
        {
            Lower("base", HitFiles(Shot("ShotC", 3)));
            IncrementalLowering.LaunchDoneOverride = true;

            string edited = Shot("ShotC", 30);
            var (texts, summary) = Lower("inc", HitFiles(edited));
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts, Is.EqualTo(Full("full", HitFiles(edited))));
            Assert.That(string.Join("\n", texts), Does.Contain("case "), "型番号の switch で振り分けている");
        }

        /// <summary>
        /// 補助メソッドを共有する別のインタフェース（同じシグネチャ）を、ジェネリックのクラスが実装していると、その写し（Box__int）も振り分けに入る。
        /// 写しは使う側が書いた型引数ごとに作るので、型引数を書いたファイル（BoxMaker）も書き換えに入れる（入れないと、写しが抜ける）
        /// </summary>
        [Test]
        public void GenericImplementationsOfAPartnerInterfaceAreKept()
        {
            TestSource[] Files(string user) => HitFiles(Shot("ShotC", 3)).Select(f => f.FileName == "HitUser.cs" ? new TestSource("HitUser.cs", user) : f)
                .Concat(new[]
                {
                    new TestSource("IBox.cs", "public interface IBox { int Power(); }"),
                    new TestSource("Box.cs", "public class Box<T> : IBox { private T _v; public Box(T v) { _v = v; } public int Power() { return 7; } }"),
                    new TestSource("BoxMaker.cs", @"using UdonSharp;
using UnityEngine;
public class BoxMaker : UdonSharpBehaviour { private IBox _b; private void Start() { _b = new Box<int>(1); Debug.Log(_b.Power()); } }"),
                })
                // ほかとつながらないビヘイビアを足して、関係するファイルの割合（4 割を超えると全部）を実際に近くする（#253）
                .Concat(Enumerable.Range(0, 6).Select(i => new TestSource($"GPad{i}.cs",
                    $"using UdonSharp;\npublic class GPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();
            Lower("base", Files(HitUser));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(HitUser.Replace("int sum = 0;", "int sum = 1;"));
            var (texts, summary) = Lower("inc", edited);
            Assert.That(summary, Does.StartWith("incremental"));
            var full = Full("full", edited);
            Assert.That(full.Single(t => t.Contains("class HitUser")), Does.Contain("Box__int"), "共有した振り分けに、ジェネリックの写しが入る");
            Assert.That(texts, Is.EqualTo(full));
        }

        // ---- 型番号の枠（#243） ----

        private static TestSource[] BlockFiles(string f1, string f2, string f3) => new[]
        {
            new TestSource("IBArea.cs", "public interface IBArea { int Area(); }"),
            new TestSource("BBox.cs", "public class BBox<T> : IBArea { private T _v; private int _n; public BBox(T v, int n) { _v = v; _n = n; } public int Area() { return _n; } }"),
            new TestSource("BSquare.cs", "public class BSquare : IBArea { public int S = 2; public int Area() { return S * S; } }"),
            // インタフェースを実装しないジェネリックのクラス（型番号が要らないので、枠も取らない）
            new TestSource("PBox.cs", "public class PBox<T> { private T _v; public PBox(T v) { _v = v; } public T Get() { return _v; } }"),
            new TestSource("BF1.cs", CrossBehaviour("BF1", "", f1)),
            new TestSource("BF2.cs", CrossBehaviour("BF2", "", f2)),
            new TestSource("BF3.cs", CrossBehaviour("BF3", "", f3)),
            // インタフェースのメソッドを呼ぶだけのファイル（振り分けに BBox の写しの case が入る）
            new TestSource("BCaller.cs", "using UdonSharp;\nusing UnityEngine;\npublic class BCaller : UdonSharpBehaviour\n{\n    public IBArea a;\n    private void Start() { if (a != null) Debug.Log(a.Area()); }\n}"),
        }.Concat(Enumerable.Range(0, 8).Select(i => new TestSource($"BPad{i}.cs",
            $"using UdonSharp;\npublic class BPad{i} : UdonSharpBehaviour {{ private int _n; private void Start() {{ _n = {i}; }} }}"))).ToArray();

        private const string BInt = "IBArea p = new BBox<int>(1, 2); v += p.Area();";
        private const string BFloat = "IBArea q = new BBox<float>(1.5f, 3); v += q.Area();";
        private const string BDouble = "IBArea r = new BBox<double>(2.5, 4); v += r.Area();";
        private const string BLong = "IBArea w = new BBox<long>(5L, 6); v += w.Area();";
        private const string BSq = "IBArea s = new BSquare(); v += s.Area();";

        /// <summary>
        /// ファイル 1 が BBox&lt;int&gt;、ファイル 2 が BBox&lt;int&gt;・BBox&lt;float&gt; を使い（枠 2/4）、ファイル 3 で BBox&lt;double&gt; を使い始める。
        /// 枠の中の番号が名前の順で振り直されるので、ファイル 1・2・3、BBox を宣言したファイル、インタフェースのメソッドを呼ぶファイルを書き換え、全部と同じになる（枠 3/4）
        /// </summary>
        [Test]
        public void ANewTypeArgumentInsideTheBlockRelowersOnlyItsUsers()
        {
            // ファイル 3 は、もとからインタフェースのメソッドを呼ぶ（初めて呼ぶと、補助メソッドの名前が増え、足あとの検査で全部になる。別の話）
            Lower("base", BlockFiles(BInt + BSq, BInt + BFloat, BSq));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = BlockFiles(BInt + BSq, BInt + BFloat, BSq + BDouble);
            var (texts, summary) = Lower("inc", edited);
            var rewritten = IncrementalLowering.LastRelowered;
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            foreach (string f in new[] { "BF1.cs", "BF2.cs", "BF3.cs", "BBox.cs", "BCaller.cs" })
                Assert.That(rewritten.Any(p => p.EndsWith("/" + f)), f + " を書き換える：" + string.Join(", ", rewritten));
            Assert.That(rewritten.Any(p => p.Contains("BPad")), Is.False, "ほかのファイルは書き換えない");
        }

        /// <summary>
        /// 全部のままの形（#243 の方針）：プロジェクトで初めてジェネリックのクラスを使う（枠が増え、あとの枠の位置がずれることがある）、
        /// 最後の写しをやめる（枠が消える）。どちらも全部のときと同じ。
        /// （型引数のあるインタフェース IF_A&lt;T&gt; の形は、UdonSharp Plus が対応していないので起きない）
        /// </summary>
        [TestCase("v += 2;", BInt, "full (new class number block", TestName = "Block_FirstUseOfAGenericClassLowersEverything")]
        [TestCase(BInt, "v += 2;", "full (class number block emptied", TestName = "Block_LastUseOfAGenericClassLowersEverything")]
        public void FormsThatStillLowerEverythingMatchTheFullLowering(string before, string after, string reason)
        {
            TestSource[] Files(string f2) => BlockFiles(BSq, f2, BSq);
            Lower("base", Files(before));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = Files(after);
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            Assert.That(summary, Does.StartWith(reason));
        }

        /// <summary>枠が溢れる（4 つ目の写し）と、枠が広がり、あとの枠の位置がずれるので全部。写しを減らして枠に収まるうちは、変更分だけ</summary>
        [TestCase(BInt + BFloat + BDouble, BInt + BFloat + BDouble + BLong, false, TestName = "Block_OverflowLowersEverything")]
        [TestCase(BInt + BFloat + BDouble, BInt + BDouble, true, TestName = "Block_RemovingATypeArgumentStaysIncremental")]
        [TestCase(BInt + BFloat, BFloat, true, TestName = "Block_RemovingTheFirstTypeArgumentStaysIncremental")]
        // インタフェースを実装しないジェネリックのクラスは、プロジェクトで初めて使う・最後の使いをやめても、変更分だけ
        [TestCase("v += 2;", "var pb = new PBox<int>(1); v += pb.Get();", true, TestName = "Block_FirstUseOfAGenericClassWithoutAnInterfaceStaysIncremental")]
        [TestCase("var pb = new PBox<int>(1); v += pb.Get();", "v += 2;", true, TestName = "Block_LastUseOfAGenericClassWithoutAnInterfaceStaysIncremental")]
        public void TypeArgumentsChangingTheBlockMatchTheFullLowering(string before, string after, bool stays)
        {
            Lower("base", BlockFiles(BSq, before, "v += 2;"));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] edited = BlockFiles(BSq, after, "v += 2;");
            var (texts, summary) = Lower("inc", edited);
            Assert.That(texts, Is.EqualTo(Full("full", edited)), summary);
            Assert.That(summary, stays ? Does.StartWith("incremental") : Does.StartWith("full (class number block resized"));
        }

        /// <summary>
        /// ジェネリックのクラスの型引数をなくし、あとで戻す（変更分だけのコンパイルを続ける）。写し（Box__string）は振り分けで呼ぶファイルにもあるので、
        /// 戻したときに、写しのないまま前回の結果を使うファイルが残っていた。写しの組が変わったら、写しを使うファイルと振り分けで呼ぶファイルを書き換える（#243。前は全部）
        /// </summary>
        [Test]
        public void RemovingAndRestoringATypeArgumentMatchesTheFullLowering()
        {
            const string maker = @"using UdonSharp;
using UnityEngine;
public class BoxMaker : UdonSharpBehaviour { private IBox[] _b; private void Start() { _b = new IBox[] { new Box<int>(1), new Box<string>(""s"") }; Debug.Log(_b[1].Power()); } }";
            TestSource[] Files(string user, string m) => HitFiles(Shot("ShotC", 3)).Select(f => f.FileName == "HitUser.cs" ? new TestSource("HitUser.cs", user) : f)
                .Concat(new[]
                {
                    new TestSource("IBox.cs", "public interface IBox { int Power(); }"),
                    new TestSource("Box.cs", "public class Box<T> : IBox { private T _v; public Box(T v) { _v = v; } public int Power() { return 7; } }"),
                    new TestSource("BoxMaker.cs", m),
                }).ToArray();
            string removed = maker.Replace(", new Box<string>(\"s\")", "").Replace("_b[1]", "_b[0]");
            Lower("base", Files(HitUser, maker));
            IncrementalLowering.LaunchDoneOverride = true;

            // 型引数をなくす → 別のファイルを変える（変更分だけ）→ 型引数を戻す。毎回、全部のときと同じ
            var steps = new[]
            {
                Files(HitUser, removed),
                Files(HitUser.Replace("int sum = 0;", "int sum = 1;"), removed),
                Files(HitUser.Replace("int sum = 0;", "int sum = 1;"), maker),
            };
            for (int i = 0; i < steps.Length; i++)
            {
                var (texts, summary) = Lower("inc" + i, steps[i]);
                string cache = File.ReadAllText(IncrementalLowering.CachePathOverride);   // 次の回は、変更分だけの回のキャッシュを使う
                string[] full = Full("full" + i, steps[i]);
                File.WriteAllText(IncrementalLowering.CachePathOverride, cache);
                Assert.That(texts, Is.EqualTo(full), $"#{i + 1} {summary}");
                TestContext.WriteLine($"#{i + 1} {summary}");
            }
        }

        /// <summary>
        /// U# がプログラムを作るときに使う、インタフェースを実装するメソッドの一覧（InterfaceNaming.ImplementationKeys）に、
        /// 前回の結果を使ったファイルの実装メソッドも入る（入らないと、インタフェースから呼べなくなる）
        /// </summary>
        [Test]
        public void ImplementationKeysOfReusedFilesAreKept()
        {
            const string impl = @"using UdonSharp;
public class BehaviourShot : UdonSharpBehaviour, IHit { public int Power() { return 9; } }";
            TestSource[] Files(string user) => HitFiles(Shot("ShotC", 3)).Select(f => f.FileName == "HitUser.cs" ? new TestSource("HitUser.cs", user) : f)
                .Concat(new[] { new TestSource("BehaviourShot.cs", impl) }).ToArray();
            Lower("base", Files(HitUser));
            var before = new System.Collections.Generic.HashSet<string>(InterfaceNaming.ImplementationKeys);
            Assert.That(before.Any(k => k.Contains("BehaviourShot")), string.Join("\n", before));
            IncrementalLowering.LaunchDoneOverride = true;

            var (_, summary) = Lower("inc", Files(HitUser.Replace("int sum = 0;", "int sum = 1;")));
            Assert.That(summary, Does.StartWith("incremental"));
            Assert.That(InterfaceNaming.ImplementationKeys, Is.SupersetOf(before));
        }

        /// <summary>クラスの実装するインタフェースを変えたら、全部を書き換える（振り分けの組と型番号が変わるため）</summary>
        [Test]
        public void ChangingTheBaseTypesLowersEverything()
        {
            Lower("base", HitFiles(Shot("ShotC", 3)));
            IncrementalLowering.LaunchDoneOverride = true;

            var (texts, summary) = Lower("inc", HitFiles("public class ShotC { public int Power() { return 3; } }").Where(f => true).ToArray()
                .Select(f => f.FileName == "HitUser.cs" ? new TestSource("HitUser.cs", HitUser.Replace("new ShotC(), ", "")) : f).ToArray());
            Assert.That(summary, Does.StartWith("full (base types changed"));
        }

        /// <summary>インタフェースの宣言を変えたら、全部を書き換える（補助メソッドの名前が変わりうるため）</summary>
        [Test]
        public void ChangingAnInterfaceLowersEverything()
        {
            Lower("base", HitFiles(Shot("ShotC", 3)));
            IncrementalLowering.LaunchDoneOverride = true;

            TestSource[] files = HitFiles(Shot("ShotC", 3)).Select(f => f.FileName == "IHit.cs" ? new TestSource("IHit.cs", "public interface IHit { int Power(); void Reset(); }") : f).ToArray();
            CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, Path.Combine(_root, "iface"), files);
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("full (interface changed"));
        }

        // ---- キャッシュが使えないとき ----

        [TestCase("missing")]
        [TestCase("truncated")]
        [TestCase("garbage")]
        public void ABrokenCacheFallsBackToFullAndIsRebuilt(string how)
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            string cache = IncrementalLowering.CachePathOverride;
            if (how == "missing")
                File.Delete(cache);
            else if (how == "truncated")
                File.WriteAllText(cache, File.ReadAllText(cache).Substring(0, 200));
            else
                File.WriteAllText(cache, "not json");

            string edited = User.Replace("_counter.Add(1);", "_counter.Add(5);");
            var (texts, summary) = Lower("broken", Sources(edited, Other, CounterSource));
            Assert.That(summary, Does.StartWith("full (no cache"));
            Assert.That(texts, Is.EqualTo(Full("full", Sources(edited, Other, CounterSource))));

            // 全部を書き換えたので、キャッシュは作り直され、次は変更分だけになる
            var (_, next) = Lower("next", Sources(edited.Replace("Add(5)", "Add(6)"), Other, CounterSource));
            Assert.That(next, Does.StartWith("incremental"));
        }

        /// <summary>プリプロセッサのシンボル（UNITY_EDITOR など）が変わったら、全部を書き換える</summary>
        [Test]
        public void ChangingThePreprocessorSymbolsLowersEverything()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines.Concat(new[] { "MY_SYMBOL" }).ToArray(),
                Path.Combine(_root, "defines"), Sources(User, Other, CounterSource));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
            Assert.That(IncrementalLowering.LastSummary, Is.EqualTo("full (version changed: defines +MY_SYMBOL)"));
        }

        /// <summary>「版が変わった」で全部になるときの理由は、違う項目だけを 1 行で出す（#236。前はシンボルの一覧ごと出て長かった）</summary>
        [TestCase("8|2022.3|3.7|1.0|1|A,B,UNITY_EDITOR|x.dll:1:1;", "9|2022.3|3.7|1.0|1|A,B,UNITY_EDITOR|x.dll:1:1;", "cache format 8 -> 9")]
        [TestCase("8|2022.3|3.7|1.0|1|A|x.dll:1:1;", "8|2022.3|3.8|1.0|1|A|x.dll:1:1;", "VRChat SDK 3.7 -> 3.8")]
        [TestCase("8|2022.3|3.7|1.0|1|A|x.dll:1:1;", "8|2022.3|3.7|1.0|2|A|x.dll:1:1;", "UdonSharp Plus rebuilt")]
        [TestCase("8|u|s|p|1|A,B,C/A,B|x.dll:1:1;", "8|u|s|p|1|A,C,MY_SYMBOL/A|x.dll:1:1;", "defines +MY_SYMBOL -B")]
        [TestCase("8|u|s|p|1|A|x.dll:1:1;y.dll:2:2;", "8|u|s|p|1|A|x.dll:1:1;y.dll:2:3;z.dll:1:1;", "assemblies changed: y.dll z.dll")]
        [TestCase("8|u|s|p|1|A|a.dll:1:1;", "8|u|s|p|1|A|a.dll:2:1;b.dll:1:1;c.dll:1:1;d.dll:1:1;", "assemblies changed: a.dll b.dll c.dll (+1 more)")]
        public void AVersionChangeIsReportedInOneShortLine(string before, string after, string expected)
        {
            Assert.That(IncrementalLowering.FirstDifference(before, after), Is.EqualTo(expected));
        }

        /// <summary>ファイルを消したら、全部を書き換える（型番号などの前提が変わるため）</summary>
        [Test]
        public void RemovingAFileLowersEverything()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            // Counter を IncUser の中に移す（Counter.cs を消す）
            string merged = User + "\n" + CounterSource;
            var sources = new[] { new TestSource("IncUser.cs", merged), new TestSource("IncOther.cs", Other) };
            var (texts, summary) = Lower("removed", sources);
            Assert.That(summary, Does.StartWith("full (file removed"));
            Assert.That(texts, Is.EqualTo(Full("full", sources)));
        }

        // U# の CompilationContext・UdonSharpCompileOptions の代わり（Options.IsEditorBuild だけを見る）
        private sealed class FakeOptions { public bool IsEditorBuild { get; set; } }
        private sealed class FakeContext { public FakeOptions Options { get; set; } }

        /// <summary>アップロード時のビルド（IsEditorBuild が false）は、いつも全部を書き換える</summary>
        [Test]
        public void AnUploadBuildAlwaysLowersEverything()
        {
            Assert.That(IncrementalLowering.IsUploadBuild(new FakeContext { Options = new FakeOptions { IsEditorBuild = false } }), Is.True);
            Assert.That(IncrementalLowering.IsUploadBuild(new FakeContext { Options = new FakeOptions { IsEditorBuild = true } }), Is.False);
            Assert.That(IncrementalLowering.IsUploadBuild(null), Is.False);

            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;
            bool done = IncrementalLowering.TryProcess(Array.Empty<object>(), null, null, null, new FakeContext { Options = new FakeOptions { IsEditorBuild = false } });
            Assert.That(done, Is.False);
            Assert.That(IncrementalLowering.LastSummary, Is.EqualTo("full (upload build)"));
        }

        [Test]
        public void AnErrorInTheChangedFileIsReportedAndTheCacheIsKept()
        {
            Lower("base", Sources(User, Other, CounterSource));
            IncrementalLowering.LaunchDoneOverride = true;

            // 書き換えの段で出るエラー（匿名型をキーにする GroupBy。#140）。変更分だけの書き換えはやめ、全部を書き換えて、エラーを出す
            string broken = Other.Replace("Debug.Log(p.Name + p.Score);",
                "Debug.Log(p.Name + p.Score); var g = System.Linq.Enumerable.GroupBy(new System.Collections.Generic.List<int>(), x => new { A = x });");
            CompileResult r = UdonSharpTestCompiler.Compile(UdonSharpTestCompiler.EditorDefines, Path.Combine(_root, "broken"), Sources(User, broken, CounterSource));
            Assert.That(r.Diagnostics.Any(d => d.StartsWith("Error")), r.Diagnostics.Count == 0 ? "エラーが出ない" : string.Join("\n", r.Diagnostics));
            Assert.That(IncrementalLowering.LastSummary, Does.StartWith("full (errors in the subset)"));

            // 直せば、また変更分だけで書き換えられる（エラーのときは、キャッシュを書き換えない）
            var (_, summary) = Lower("fixed", Sources(User, Other, CounterSource));
            Assert.That(summary, Does.StartWith("incremental"));
        }
    }
}
