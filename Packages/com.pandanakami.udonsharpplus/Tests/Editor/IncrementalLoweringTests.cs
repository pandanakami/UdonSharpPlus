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
                string path = Path.Combine(dir, "Assets", "UdonSharpPlusTests", s.FileName);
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
