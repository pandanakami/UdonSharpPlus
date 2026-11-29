using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 変更分だけの書き換え（#204）の自動の比べを、プロジェクトの FeatureTests（Assets/FeatureTests）を材料にして流す（#254）。
    /// ランダムな編集を重ね、変更分だけで書き換えた段は、全部のときと 1 文字も違わないことを確かめる。
    ///
    /// 長い（30 段で 20〜35 分）ので、ふだんの Run All・CI では流さない（Explicit）。push の前の最終確認で、Editor/ の下を変えたときだけ、
    /// Test Runner でこのテストを選んで Run Selected で流す。進み具合は Temp/UdonSharpPlusTests/featuretests-fuzz.txt に 1 段ずつ書く。
    /// U# のコンパイルはせず、UdonSharp Plus の書き換え（InterfaceLowering.Process）だけを動かす（U# までやると 1 段 2 分を超える）
    ///
    /// Explicit でも、アセンブリの名前で絞って流すと（CI の -assemblyNames・MCP の assembly_names）流れてしまうので、カテゴリーも付け、
    /// CI では -testCategory "!FeatureTestsFuzz" で外す
    /// </summary>
    [Explicit("長い（20〜35 分）。push の前の最終確認で、Editor/ の下を変えたときだけ、選んで Run Selected で流す")]
    [Category("FeatureTestsFuzz")]
    public class FeatureTestsFuzzTests
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private const string Prefix = "Assets/FeatureTests/";
        private static readonly Regex RunBody = new Regex(@"public void Run\(\)\s*\{");

        private string _root;
        private Func<Notices.Rule, bool> _notice;
        private bool? _japanese;
        private bool _dump;
        private Action<string> _output;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine("Temp", "UdonSharpPlusTests", "FeatureFuzz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            IncrementalLowering.CachePathOverride = Path.Combine(_root, "cache.json");
            IncrementalLowering.EnabledOverride = true;
            IncrementalLowering.LaunchDoneOverride = false;
            _notice = UdonSharpPlusSettings.NoticeOverride;
            _japanese = UdonSharpPlusSettings.JapaneseOverride;
            _dump = InterfaceLowering.DumpEnabled;
            _output = Notices.Output;
            UdonSharpPlusSettings.NoticeOverride = _ => false;
            UdonSharpPlusSettings.JapaneseOverride = true;
            InterfaceLowering.DumpEnabled = false;
            Notices.Output = _ => { };
        }

        [TearDown]
        public void TearDown()
        {
            IncrementalLowering.CachePathOverride = null;
            IncrementalLowering.EnabledOverride = null;
            IncrementalLowering.LaunchDoneOverride = null;
            UdonSharpPlusSettings.NoticeOverride = _notice;
            UdonSharpPlusSettings.JapaneseOverride = _japanese;
            InterfaceLowering.DumpEnabled = _dump;
            Notices.Output = _output;
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        // ---- 材料と書き換え ----------------------------------------------------------------------------

        /// <summary>U# がコンパイルするソース（プロジェクトの .cs と UdonSharp のライブラリ）。U# と同じ並び</summary>
        private static List<(string Path, string Text)> ProjectSources()
        {
            Assembly editor = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "UdonSharp.Editor");
            Assembly runtime = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "UdonSharp.Runtime");
            Type context = editor.GetType("UdonSharp.Compiler.CompilationContext");
            var files = new List<(string Path, string Text)>();
            foreach (string p in (IEnumerable<string>)context.GetMethod("GetAllFilteredSourcePaths", All).Invoke(null, new object[] { true }))
                files.Add((p.Replace('\\', '/'), File.ReadAllText(p)));
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(runtime);
            string lib = Path.Combine(package.resolvedPath, "Integrations", "UdonSharp", "Runtime", "Libraries");
            foreach (string p in Directory.GetFiles(lib, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
                files.Add((package.assetPath + "/" + p.Substring(package.resolvedPath.Length + 1).Replace('\\', '/'), File.ReadAllText(p)));
            return files.GroupBy(f => f.Path).Select(g => g.First()).ToList();
        }

        /// <summary>ソースの組を、UdonSharp Plus の書き換えにかける（ファイルのパス → 書き換えたあとのテキスト）</summary>
        private static (Dictionary<string, string> Texts, long Ms, string Summary, bool Errors) Lower(List<(string Path, string Text)> files)
        {
            Assembly editor = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "UdonSharp.Editor");
            Type bindingType = editor.GetType("UdonSharp.Compiler.ModuleBinding");
            FieldInfo treeField = bindingType.GetField("tree", All);
            FieldInfo sourceTextField = bindingType.GetField("sourceText", All);
            FieldInfo filePathField = bindingType.GetField("filePath", All);
            CSharpParseOptions parse = CSharpParseOptions.Default.WithDocumentationMode(DocumentationMode.None)
                .WithPreprocessorSymbols("UNITY_EDITOR", "COMPILER_UDONSHARP").WithLanguageVersion(LanguageVersion.CSharp9);

            var watch = Stopwatch.StartNew();
            Array bindings = Array.CreateInstance(bindingType, files.Count);
            for (int i = 0; i < files.Count; i++)
            {
                object b = Activator.CreateInstance(bindingType);
                treeField.SetValue(b, CSharpSyntaxTree.ParseText(files[i].Text, parse));
                filePathField.SetValue(b, files[i].Path);
                sourceTextField.SetValue(b, files[i].Text);
                bindings.SetValue(b, i);
            }
            InterfaceLowering.Process(bindings, treeField, sourceTextField, null);
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (object b in bindings)
                texts[(string)filePathField.GetValue(b)] = ((SyntaxTree)treeField.GetValue(b)).GetText().ToString();
            return (texts, watch.ElapsedMilliseconds, IncrementalLowering.LastSummary, InterfaceLowering.LastHadErrors);
        }

        // ---- 編集 ----------------------------------------------------------------------------------

        private sealed class Fuzz
        {
            public System.Random Rng;
            public List<(string Path, string Text)> Files;
            public readonly List<(string Path, string Inserted)> Applied = new List<(string, string)>();
            /// <summary>そのファイルだけを変えたとき、書き換える範囲が 4 割以内に収まるファイルのパス（段ごとに、キャッシュから数え直す）</summary>
            public HashSet<string> Fits;
            public int Counter;
        }

        /// <summary>
        /// キャッシュ（前の段の結果）から、ファイルごとに、そのファイルだけを変えたときに書き換える範囲を数え、4 割以内に収まるもののパスを返す。
        /// 範囲は IncrementalLowering と同じ数え方（使う・使われる型をたどる。生成したクラスは、その定義を置くファイルも入れる）。
        /// FeatureTests は生成したクラスでつながりが大きく、ランダムに選ぶと、ほとんどが全部に切り替わって比べられない（#254）
        /// </summary>
        private static HashSet<string> FittingFiles()
        {
            Type t = typeof(IncrementalLowering);
            object cache = t.GetMethod("Read", All).Invoke(null, null);
            if (cache == null)
                return null;
            object files = cache.GetType().GetField("files", All).GetValue(cache);
            object pins = cache.GetType().GetField("pins", All).GetValue(cache);
            object index = t.GetNestedType("Indexes", All).GetMethod("Build", All).Invoke(null, new[] { files });
            var list = (System.Collections.IList)files;
            Type record = list.GetType().GetGenericArguments()[0];
            FieldInfo path = record.GetField("path", All), output = record.GetField("output", All);
            var byPath = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), record), StringComparer.Ordinal);
            foreach (object r in list)
                byPath[(string)path.GetValue(r)] = r;
            Type familiesType = t.GetNestedType("GeneratedFamilies", All);
            object families = familiesType.GetMethod("Build", All).Invoke(null, new[] { files, byPath });
            MethodInfo namesIn = familiesType.GetMethod("NamesIn", All), homeOf = familiesType.GetMethod("HomeOf", All);
            MethodInfo closure = t.GetMethod("Closure", All);
            var fits = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                var seeds = new HashSet<int> { i };
                foreach (string g in (IEnumerable<string>)namesIn.Invoke(families, new[] { output.GetValue(list[i]) }))
                {
                    int home = (int)homeOf.Invoke(families, new object[] { g });
                    if (home >= 0)
                        seeds.Add(home);
                }
                var set = (HashSet<int>)closure.Invoke(null, new[] { seeds, files, index, pins });
                if (set.Count * 10 <= list.Count * 4)
                    fits.Add((string)path.GetValue(list[i]));
            }
            return fits;
        }

        /// <summary>編集を 1 つ当てて、その説明を返す（前に足したものを消す・数字を変える・Run の先頭に文を足す・メンバーを足す）</summary>
        private static string Edit(Fuzz z)
        {
            System.Random r = z.Rng;
            int n = ++z.Counter;
            int v = r.Next(1, 50);
            var targets = Enumerable.Range(0, z.Files.Count).Where(i => z.Files[i].Path.StartsWith(Prefix, StringComparison.Ordinal) && RunBody.IsMatch(z.Files[i].Text)).ToList();
            // FeatureTests はつながりが多く、ランダムに選ぶと、ほとんどが全部に切り替わる。9 割は、範囲が 4 割以内に収まるファイルから選ぶ
            // （1 割は、全部に切り替わる編集も混ぜる）
            bool fit = z.Fits != null && r.Next(10) < 9;
            if (fit && targets.Any(i => z.Fits.Contains(z.Files[i].Path)))
                targets = targets.Where(i => z.Fits.Contains(z.Files[i].Path)).ToList();
            int roll = r.Next(100);

            if (roll < 25 && z.Applied.Count > 0)
            {
                int a = r.Next(z.Applied.Count);
                var (path, inserted) = z.Applied[a];
                int idx = z.Files.FindIndex(f => f.Path == path);
                z.Files[idx] = (path, z.Files[idx].Text.Replace(inserted, ""));
                z.Applied.RemoveAt(a);
                return $"remove {Path.GetFileName(path)}: {inserted.Trim()}";
            }
            if (roll < 40)
            {
                var all = Enumerable.Range(0, z.Files.Count).Where(i => z.Files[i].Path.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
                if (fit && all.Any(i => z.Fits.Contains(z.Files[i].Path)))
                    all = all.Where(i => z.Fits.Contains(z.Files[i].Path)).ToList();
                for (int tries = 0; tries < 20; tries++)
                {
                    int idx = all[r.Next(all.Count)];
                    MatchCollection ms = Regex.Matches(z.Files[idx].Text, @"= (\d+);");
                    if (ms.Count == 0)
                        continue;
                    Match m = ms[r.Next(ms.Count)];
                    string text = z.Files[idx].Text;
                    z.Files[idx] = (z.Files[idx].Path, text.Substring(0, m.Groups[1].Index) + v + text.Substring(m.Groups[1].Index + m.Groups[1].Length));
                    return $"literal {Path.GetFileName(z.Files[idx].Path)}@{m.Index}={v}";
                }
            }
            int t = targets[r.Next(targets.Count)];
            string src = z.Files[t].Text;
            Match run = RunBody.Match(src);
            string ins;
            int at;
            if (roll < 85)
            {
                string[] types = { "int", "string", "float" };
                string[] values = { "3", "\"s\"", "1.5f" };
                int ti = r.Next(3);
                string[] stmts =
                {
                    $"var zzA{n} = new {{ Q = {v}, R = \"x\" }}; UnityEngine.Debug.Log(zzA{n}.Q);",
                    $"var zzA{n} = new {{ P = {v}f }}; UnityEngine.Debug.Log(zzA{n}.P);",
                    $"var zzT{n} = ({v}, 2.5f); UnityEngine.Debug.Log(zzT{n}.Item2);",
                    $"System.Func<int, int> zzF{n} = zx{n} => zx{n} + {v}; UnityEngine.Debug.Log(zzF{n}(1));",
                    $"var zzB{n} = new FeatureTests.Class.SwBox<{types[ti]}>({values[ti]}, {v}); zzB{n}.Boost(1);",
                    $"FeatureTests.Class.ISwitchUnit zzU{n} = new FeatureTests.Class.SwUnit{(char)('A' + r.Next(8))}(); zzU{n}.Boost({v}); UnityEngine.Debug.Log(zzU{n}.Power());",
                    $"var zzL{n} = new System.Collections.Generic.List<int> {{ {v}, 2 }}; UnityEngine.Debug.Log(System.Linq.Enumerable.Count(zzL{n}, zx{n} => zx{n} > 1));",
                    $"UnityEngine.Debug.Log({v} + {n});",
                    $"var zzP{n} = new FeatureTests.Class.SwUnitA(); zzP{n}.Boost({v});",
                };
                // 生成したクラスを作る文（匿名型・タプル・ラムダ・LINQ）は 1 割。足すと、その定義を置くファイルからつながりが広がり、
                // 次の段からもそのファイルが全部に切り替わりやすくなる（前は 3 割で、30 段のうち比べられたのが 3 段だけだった。#254）
                int[] generated = { 0, 1, 2, 3, 6 }, plain = { 4, 5, 7, 8 };
                int pick = r.Next(10) < 1 ? generated[r.Next(generated.Length)] : plain[r.Next(plain.Length)];
                ins = " " + stmts[pick] + " ";
                at = run.Index + run.Length;
            }
            else
            {
                string[] members =
                {
                    $"public int zzField{n} = {v};",
                    $"public int ZzM{n}(int k) {{ return k + {v}; }}",
                    $"private string ZzS{n}() {{ return \"{v}\"; }}",
                };
                ins = members[r.Next(members.Length)] + " ";
                at = run.Index;
            }
            z.Files[t] = (z.Files[t].Path, src.Insert(at, ins));
            z.Applied.Add((z.Files[t].Path, ins));
            return $"add {Path.GetFileName(z.Files[t].Path)}: {ins.Trim()}";
        }

        private static string FirstDifference(Dictionary<string, string> inc, Dictionary<string, string> full)
        {
            foreach (var kv in full)
            {
                if (inc.TryGetValue(kv.Key, out string got) && got == kv.Value)
                    continue;
                string[] a = (got ?? "").Split('\n'), b = kv.Value.Split('\n');
                int line = 0;
                while (line < a.Length && line < b.Length && a[line] == b[line])
                    line++;
                string Cut(string[] s) => line < s.Length ? s[line].Trim() : "<end>";
                return $"{kv.Key} line {line + 1}:\n  incremental: {Cut(a)}\n  full:        {Cut(b)}";
            }
            return null;
        }

        // ---- 比べ ----------------------------------------------------------------------------------

        /// <summary>
        /// FeatureTests にランダムな編集を steps 段重ね、変更分だけで書き換えた段は、全部のときと同じかを見る。
        /// 全部の書き換えでもエラーになる編集は取り消す。変更分だけが全部に切り替わった段は、出力が全部のものなので比べない
        /// </summary>
        [TestCase(11, 30)]
        [Timeout(3 * 60 * 60 * 1000)]
        public void RandomEditsOnFeatureTestsMatchTheFullLowering(int seed, int steps)
        {
            List<(string Path, string Text)> files = ProjectSources();
            if (!files.Any(f => f.Path.StartsWith(Prefix, StringComparison.Ordinal) && RunBody.IsMatch(f.Text)))
                Assert.Ignore("Assets/FeatureTests がない（Parked~ に出したまま？）");
            var z = new Fuzz { Rng = new System.Random(seed), Files = files };
            string progress = Path.Combine("Temp", "UdonSharpPlusTests", "featuretests-fuzz.txt");
            var log = new StringBuilder();
            void Write(string line)
            {
                log.AppendLine(line);
                File.WriteAllText(progress, log.ToString());
            }

            var base0 = Lower(z.Files);
            Assert.That(base0.Errors, Is.False, "FeatureTests が書き換えられない");
            Write($"seed={seed} steps={steps} files={z.Files.Count} base: {base0.Summary} ms={base0.Ms}");
            IncrementalLowering.LaunchDoneOverride = true;

            string cache = IncrementalLowering.CachePathOverride;
            int incremental = 0, full = 0, reverted = 0;
            var reasons = new Dictionary<string, int>();
            var watch = Stopwatch.StartNew();
            for (int step = 1; step <= steps; step++)
            {
                var before = z.Files.ToList();
                var appliedBefore = z.Applied.ToList();
                string cacheBefore = File.Exists(cache) ? File.ReadAllText(cache) : null;
                z.Fits = FittingFiles();
                int c = z.Rng.Next(10);
                int count = c < 7 ? 1 : c < 9 ? 2 : 3;
                var edits = Enumerable.Range(0, count).Select(_ => Edit(z)).ToList();
                string head = $"#{step} [{string.Join(" ; ", edits)}]";

                var inc = Lower(z.Files);
                bool isIncremental = inc.Summary != null && inc.Summary.StartsWith("incremental", StringComparison.Ordinal);
                (Dictionary<string, string> Texts, long Ms, string Summary, bool Errors) whole = default;
                if (isIncremental)
                {
                    string saved = File.Exists(cache) ? File.ReadAllText(cache) : null;
                    IncrementalLowering.EnabledOverride = false;
                    whole = Lower(z.Files);
                    IncrementalLowering.EnabledOverride = true;
                    if (saved != null)
                        File.WriteAllText(cache, saved);   // 次の段は、変更分だけの段で更新したキャッシュを使う
                }
                if (isIncremental ? whole.Errors : inc.Errors)
                {
                    // 全部の書き換えでもエラーになる編集（書けない形）は取り消す。ファイルと揃うよう、キャッシュも段の前に戻す
                    reverted++;
                    if (cacheBefore != null)
                        File.WriteAllText(cache, cacheBefore);
                    z.Files = before;
                    z.Applied.Clear();
                    z.Applied.AddRange(appliedBefore);
                    Write($"ERR  {head}");
                    continue;
                }
                string reason = Regex.Replace(Regex.Replace(inc.Summary ?? "?", @":.*$", ")"), @"\d+", "N");
                reasons[reason] = reasons.TryGetValue(reason, out int rc) ? rc + 1 : 1;
                if (!isIncremental)
                {
                    full++;
                    Write($"full {head} ms={inc.Ms} [{inc.Summary}]");
                    continue;
                }
                incremental++;
                string diff = FirstDifference(inc.Texts, whole.Texts);
                Write($"{(diff == null ? "SAME" : "DIFF")} {head} incMs={inc.Ms} fullMs={whole.Ms} [{inc.Summary}]");
                Assert.That(diff, Is.Null, $"{head} [{inc.Summary}]\n{diff}\n\nここまで:\n{log}");
            }
            foreach (var kv in reasons.OrderByDescending(kv => kv.Value))
                log.AppendLine($"  {kv.Value,3} {kv.Key}");
            Write($"END seed={seed} steps={steps} incremental={incremental} full={full} reverted={reverted} minutes={watch.Elapsed.TotalMinutes:F1}");
            TestContext.WriteLine(log.ToString());
        }
    }
}
