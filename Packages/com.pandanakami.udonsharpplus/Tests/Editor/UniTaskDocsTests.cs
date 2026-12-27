using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// Documentation~/unitask.ja.md（日本語）・unitask.md（英語。#149）の書き方が、実際にコンパイルできること（#207 の追加テスト案）。
    /// ドキュメントの例・「使えるもの」の書き方が古くなったら、ここで気づく
    /// </summary>
    public class UniTaskDocsTests
    {
        private static string Doc(string file)
        {
            string path = Path.Combine("Packages", "com.pandanakami.udonsharpplus", "Documentation~", file);
            Assert.That(File.Exists(path), path);
            return File.ReadAllText(path).Replace("\r\n", "\n");
        }

        /// <summary>節の見出しなど、言語で違う目印（日本語の unitask.ja.md なら ja、英語の unitask.md なら en）</summary>
        private static string Marker(string file, string ja, string en) => file.EndsWith(".ja.md") ? ja : en;

        private static void AssertCompiles(string source, string what)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("DocSample.cs", source));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, what + "\n" + string.Join("\n", r.Diagnostics));
        }

        /// <summary>リポジトリの README（日本語・英語）の ```csharp のブロック（Attacker の例。敵ごとに、VRCTween の動きを ToUniTask() で待つ）が、そのままコンパイルできる</summary>
        [TestCase("README.md")]
        [TestCase("README.ja.md")]
        public void TheExampleInTheReadmeCompiles(string readme)
        {
            Assert.That(File.Exists(readme), readme);
            string doc = File.ReadAllText(readme).Replace("\r\n", "\n");
            int start = doc.IndexOf("```csharp\n", System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "コードのブロックがありません");
            start += "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain(").ToUniTask();").And.Contain("await Hit(e, total)").And.Contain("async UniTask Hit("));
            AssertCompiles(example, readme + " の例");
        }

        /// <summary>ドキュメントの最初の ```csharp のブロック（Door の例）が、そのままコンパイルできる</summary>
        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheExampleInTheDocCompiles(string file)
        {
            string doc = Doc(file);
            int start = doc.IndexOf("```csharp\n", System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "コードのブロックがありません");
            start += "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain("async void Interact"));
            AssertCompiles(example, "ドキュメントの例");
        }

        /// <summary>「使えるもの」に書いた書き方。左は、ドキュメントにその文字があること、右は、その書き方を含むソース</summary>
        private static readonly string[] DocumentedForms =
        {
            "await UniTask.Yield();",
            "await UniTask.NextFrame();",
            "await UniTask.Delay(ms);",
            "await UniTask.Delay(TimeSpan.FromSeconds(x));",
            "await UniTask.Delay(ms, ignoreTimeScale: true);",
            "await UniTask.DelayFrame(n);",
            "await Foo();",
            "Foo().Forget();",
            "_ = Foo();",
            "_ = await Add(1, 2);",
            "var x = await Add(1, 2);",
            "int x = await Add(1, 2);",
            "x = await Add(1, 2);",
            "return await Add(1, 2);",
            "await Add(1, 2);",
            "Add(1, 2).Forget();",
            "var (a, b) = await UniTask.WhenAll(A(), B());",
            "int i = await UniTask.WhenAny(A(), B());",
            "var (i, r1, r2) = await UniTask.WhenAny(A(), B());",
            "UniTask t = Foo();",
            "var t = Foo();",
            "_t = Foo();",
            "await t;",
            "t.Forget();",
        };

        /// <summary>「CancellationToken」の節の例が、そのままコンパイルできる（#225）</summary>
        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheCancellationTokenExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf("## CancellationToken\n", System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "CancellationToken の節がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            AssertCompiles("using System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\npublic class CancelDoc : UdonSharpBehaviour\n{\n" + example + "\n}", "CancellationToken の例");
        }

        /// <summary>「Udon の非同期の機能を待つ（ToUniTask）」の節の例が、そのままコンパイルできる（#295）</summary>
        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheToUniTaskExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf(Marker(file, "## Udon の非同期の機能を待つ（ToUniTask）\n", "## Waiting for Udon async features (ToUniTask)\n"), System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "ToUniTask の節がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain(".ToUniTask()"));
            AssertCompiles("using Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Rendering;\npublic class ToUniTaskDoc : UdonSharpBehaviour\n{\n" + example
                + "\nvoid Start() { ReadFirstPixel().Forget(); }\n}", "ToUniTask の例");
        }

        /// <summary>「VRCTween を待つ」の節の例が、そのままコンパイルできる（#232）</summary>
        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheTweenExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf(Marker(file, "### VRCTween を待つ\n", "### Waiting for VRCTween\n"), System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "VRCTween の節がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain(".ToUniTask()"));
            AssertCompiles("using Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.Components;\npublic class TweenDoc : UdonSharpBehaviour\n{\n" + example
                + "\nvoid Start() { OpenDoor().Forget(); }\n}", "VRCTween の例");
        }

        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheLoadStringAsyncExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf(Marker(file, "### 文字列を読み込む（LoadStringAsync）\n", "### Loading strings (LoadStringAsync)\n"), System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "LoadStringAsync の節がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain("this.LoadStringAsync("));
            AssertCompiles("using Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDK3.StringLoading;\nusing VRC.SDKBase;\npublic class LoadDoc : UdonSharpBehaviour\n{\n" + example
                + "\npublic string text;\nasync void Start() { text = await LoadText(); }\n}", "LoadStringAsync の例");
        }

        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheRequestSerializationAsyncExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf(Marker(file, "### 同期を待つ（RequestSerializationAsync）\n", "### Waiting for sync (RequestSerializationAsync)\n"), System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "RequestSerializationAsync の節がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain("this.RequestSerializationAsync()"));
            AssertCompiles("using Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\nusing VRC.Udon.Common;\n" + example, "RequestSerializationAsync の例");
        }

        /// <summary>「CancellationToken」の節の、破棄とタイムアウトを組み合わせる例が、そのままコンパイルできる（#296）</summary>
        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheTimeoutExampleCompiles(string file)
        {
            string doc = Doc(file);
            int section = doc.IndexOf(Marker(file, "破棄とタイムアウトを組み合わせる例", "Example combining destruction and a timeout"), System.StringComparison.Ordinal);
            Assert.That(section, Is.GreaterThanOrEqualTo(0), "タイムアウトの例がありません");
            int start = doc.IndexOf("```csharp\n", section, System.StringComparison.Ordinal) + "```csharp\n".Length;
            int end = doc.IndexOf("\n```", start, System.StringComparison.Ordinal);
            string example = doc.Substring(start, end - start);
            Assert.That(example, Does.Contain("CancelAfter(").And.Contain("CreateLinkedTokenSource(destroyCancellationToken)"));
            AssertCompiles("using System;\nusing System.Threading;\nusing Cysharp.Threading.Tasks;\nusing UdonSharp;\nusing UnityEngine;\nusing VRC.SDKBase;\npublic class TimeoutDoc : UdonSharpBehaviour\n{\n" + example
                + "\nvoid Start() { LoadWithTimeout().Forget(); }\n}", "タイムアウトの例");
        }

        [TestCase("unitask.ja.md")]
        [TestCase("unitask.md")]
        public void TheFormsListedInTheDocAreInTheDoc(string file)
        {
            string doc = Doc(file);
            foreach (string form in DocumentedForms)
                Assert.That(doc, Does.Contain(form), "ドキュメントから消えました（このテストの一覧も直してください）");
        }

        [Test]
        public void TheFormsListedInTheDocCompile()
        {
            AssertCompiles(@"using System;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
public class DocForms : UdonSharpBehaviour
{
    public int ms = 10;
    public int n = 2;
    public float x = 0.1f;
    public bool flag;
    private int _v;
    private UniTask _t;
    void Start() { Run(); }
    async UniTask Run()
    {
        await UniTask.Yield();
        await UniTask.NextFrame();
        await UniTask.Delay(ms);
        await UniTask.Delay(TimeSpan.FromSeconds(x));
        await UniTask.Delay(TimeSpan.FromMilliseconds(ms));
        await UniTask.Delay(ms, ignoreTimeScale: true);
        await UniTask.Delay(ms, DelayType.UnscaledDeltaTime);
        await UniTask.Delay(ms, DelayType.Realtime);
        await UniTask.DelayFrame(n);
        await UniTask.WaitUntil(() => flag);
        await UniTask.WaitWhile(() => !flag);
        await Foo();
        Foo();
        Foo().Forget();
        _ = Foo();
        _ = await Add(1, 2);
        var v1 = await Add(1, 2);
        int v2 = await Add(1, 2);
        _v = await Add(1, 2);
        await Add(1, 2);
        Add(1, 2);
        Add(1, 2).Forget();
        var (a, b) = await UniTask.WhenAll(Add(1, 2), Add(3, 4));
        await UniTask.WhenAll(A(), B());
        int i = await UniTask.WhenAny(A(), B());
        var (j, r1, r2) = await UniTask.WhenAny(Add(1, 2), Add(3, 4));
        UniTask t = Foo();
        var t2 = Foo();
        _t = Foo();
        await t;
        await _t;
        var t3 = Foo();
        t3.Forget();
        await UniTask.WhenAll(t2, Foo());
        _v = v1 + v2 + a + b + i + j + r1 + r2;
        if (_v > 0) return;
        await Twice();
    }
    async UniTask A() { await UniTask.Yield(); }
    async UniTask B() { await UniTask.Yield(); }
    async UniTask Foo() { await UniTask.Yield(); }
    async UniTask<int> Add(int p, int q) { await UniTask.Yield(); return p + q; }
    async UniTask<int> Twice() { return await Add(1, 2); }
}", "「使えるもの」の書き方");
        }
    }
}
