using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// ファイルの書き換えの結果が、関係のないほかのファイルに左右されないこと（#204）。
    /// 変更分だけのコンパイルは、書き換えなかったファイルの前回の結果を使うので、全体で数える番号などがあると、全部のときと合わなくなる
    /// （async の一時変数の番号を全ファイル通しで数えていた）。
    /// Cases~ の各ケースを、関係のないファイル（いろいろな書き換えを使う）を先頭に足して書き換え、ケースのファイルの出力が変わらないことを見る。
    /// 生成した型（__Anon_・__Tuple_ など）の定義は、最初に使うファイルに置くので、足したファイルに移ってよい。比べるときは除く
    /// </summary>
    // 重いクラス（#297）。コミットの前のテストでは、カテゴリー Slow を外す（wiki「テストの運用」）
    [Category("Slow")]
    public class IndependenceTests
    {
        // 名前の順で先頭に来るファイル名（ファイルは名前の順に書き換える）。型の名前は Zz で始め、番号の振り方（名前の順）でケースの型より後ろにする
        private const string NoiseFile = "0Noise.cs";

        private const string Noise = @"using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;

public interface IZzNoisePart { int ZzNoiseValue(); }
public class ZzNoisePart : IZzNoisePart { private int _v; public ZzNoisePart(int v) { _v = v; } public int ZzNoiseValue() { return _v; } }
public class ZzNoiseBox<T> { private T _item; public ZzNoiseBox(T item) { _item = item; } public T ZzGet() { return _item; } }

public class ZzNoise : UdonSharpBehaviour
{
    private CancellationTokenSource _cts = new CancellationTokenSource();
    private bool _flag;
    private int _n;

    private async UniTask ZzWork(CancellationToken token)
    {
        await UniTask.Yield(token);
        await UniTask.DelayFrame(2, cancellationToken: token);
        await UniTask.WaitUntil(() => _flag, cancellationToken: token);
        int r = await ZzValue();
        _n += r;
    }

    private async UniTask<int> ZzValue() { await UniTask.Yield(); return 3; }

    private System.Collections.IEnumerator ZzWait()
    {
        yield return new WaitForSecondsRealtime(0.25f);
        _n++;
    }

    private void Start()
    {
        ZzWork(_cts.Token);
        StartCoroutine(ZzWait());
        var a = new { ZzX = _n, ZzY = ""z"" };
        var t = (_n, 2.5f);
        var list = new List<int> { 1, 2, 3 };
        int s = list.Where(x => x > a.ZzX).Select(x => x * 2).Sum();
        Func<int, int> f = x => x + t.Item1;
        int Local(int k) { return k * s; }
        IZzNoisePart p = new ZzNoisePart(Local(f(1)));
        var box = new ZzNoiseBox<string>(a.ZzY);
        switch (p.ZzNoiseValue())
        {
            case 1: _n = 1; break;
            case 2: _n = 2; break;
            default: _n = box.ZzGet().Length; break;
        }
        Debug.Log($""{_n} {t.Item2}"");
    }
}
";

        private static IEnumerable<TestCaseData> Cases()
        {
            foreach (string name in GoldenCases.All())
                yield return new TestCaseData(name).SetName(name);
        }

        [Test]
        public void TheNoiseFileCompiles()
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource(NoiseFile, Noise));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        [TestCaseSource(nameof(Cases))]
        public void AnUnrelatedFileDoesNotChangeTheOutput(string name)
        {
            LogAssert.ignoreFailingMessages = true;
            string dir = Path.Combine(GoldenCases.CasesRoot, name);
            TestSource[] sources = Directory.GetFiles(dir, "*.cs").OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => new TestSource(Path.GetFileName(p), File.ReadAllText(p))).ToArray();
            string definesPath = Path.Combine(dir, "defines");
            string[] defines = File.Exists(definesPath)
                ? File.ReadAllLines(definesPath).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray()
                : UdonSharpTestCompiler.EditorDefines;
            Check(sources, defines);
        }

        /// <summary>Cases~ に async のケースはないので、一時変数を使う async・コルーチンの待ちを別に見る（全ファイル通しの番号だった）</summary>
        [Test]
        public void AsyncAndCoroutineWaitsDoNotDependOnOtherFiles()
        {
            const string asy = @"using System.Collections;
using System.Threading;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;

public class AsyUse : UdonSharpBehaviour
{
    private CancellationTokenSource _cts = new CancellationTokenSource();
    private bool _flag;
    private int _n;

    private async UniTask Work(CancellationToken token)
    {
        await UniTask.Delay(100, cancellationToken: token);
        await UniTask.DelayFrame(3, cancellationToken: token);
        await UniTask.WaitUntil(() => _flag, cancellationToken: token);
        int v = await Value();
        _n += v;
    }

    private async UniTask<int> Value() { await UniTask.Yield(); return 2; }

    private IEnumerator Wait()
    {
        yield return new WaitForSecondsRealtime(0.5f);
        _n++;
    }

    private void Start() { Work(_cts.Token); StartCoroutine(Wait()); }
}
";
            Check(new[] { new TestSource("AsyUse.cs", asy) }, UdonSharpTestCompiler.EditorDefines);
        }

        private static void Check(TestSource[] sources, string[] defines)
        {
            string root = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "Independence-" + Guid.NewGuid().ToString("N")));
            try
            {
                CompileResult alone = UdonSharpTestCompiler.Compile(defines, Path.Combine(root, "alone"), sources);
                if (alone.Diagnostics.Any(d => d.StartsWith("Error")))
                    Assert.Ignore("エラーになるケース");
                CompileResult withNoise = UdonSharpTestCompiler.Compile(defines, Path.Combine(root, "noise"),
                    new[] { new TestSource(NoiseFile, Noise) }.Concat(sources).ToArray());
                Assert.That(withNoise.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", withNoise.Diagnostics));

                foreach (TestSource s in sources)
                {
                    string a = Read(Path.Combine(root, "alone"), s), b = Read(Path.Combine(root, "noise"), s);
                    Assert.That(b, Is.EqualTo(a), s.FileName + " の出力が、関係のないファイルを足すと変わる");
                }
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }

        /// <summary>書き換え後のソース（書き換えなかったファイルは元のまま）から、生成した型の定義と、元の位置の印を除いたもの</summary>
        private static string Read(string dir, TestSource s)
        {
            string path = Path.Combine(dir, "Assets", "UdonSharpPlusTests", s.FileName);
            string text = File.Exists(path) ? File.ReadAllText(path) : s.Text;
            text = Regex.Replace(text, @"/\*cus@\d+\*/", "");
            SyntaxNode root = CSharpSyntaxTree.ParseText(text).GetRoot();
            var generated = root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(t => t.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal)).ToList();
            if (generated.Count > 0)
                root = root.RemoveNodes(generated, SyntaxRemoveOptions.KeepNoTrivia);
            return root.NormalizeWhitespace().ToFullString();
        }
    }
}
