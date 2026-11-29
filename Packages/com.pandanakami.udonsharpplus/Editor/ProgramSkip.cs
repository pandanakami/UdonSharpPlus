using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>
    /// 変わらないプログラムの、U# の Emit（Udon のコードを作り、Udon Assembly に組み立てる）と反映（ApplyProgram）を飛ばす（Redmine #234）。
    ///
    /// 飛ばすのは、次のすべてがそろったプログラムだけ。
    ///   - 設定「変わらないプログラムの作り直しを飛ばす」がオン（「変更分だけコンパイルする」がオンのときだけ）
    ///   - この回の UdonSharp Plus の書き換えが、変更分だけで済んだ（全部を書き換えた回・アップロードのビルドは、U# もすべて作り直す）
    ///   - プログラムの指紋が、前回このエディターで作り直して反映したときと同じ
    /// 指紋の材料は、そのプログラムがたどるファイル（Dependencies）の、書き換えたあとのソースと元のソース、
    /// それに全体で決まるもの（版・コンパイルの設定・プリプロセッサのシンボル・Behaviour の継承の表・インタフェースの実装の印）。
    ///
    /// たどるファイルは、U# が Bind で記録した依存（Symbol.DirectDependencies）から集める。U# の EmitContext.Emit と同じく、
    /// 自分と基底のメンバー・静的メソッド・普通のクラスのメンバーは中までたどり（呼ぶ側のプログラムに本体が入る）、
    /// 別の Behaviour のインスタンスのメンバーは、その型と基底を宣言したファイルだけを入れる（呼ぶ側に入るのは、名前の並び＝レイアウトだけ）。
    ///
    /// 必要な U# の内部が見つからないときは、この機能だけ使わない（ほかの機能は止めない）
    /// </summary>
    internal static class ProgramSkip
    {
        private const int StoreVersion = 1;
        internal const string StorePath = "Library/UdonSharpPlusCache/program-fingerprints.json";

        /// <summary>テストで保存先を差し替える</summary>
        internal static string StorePathOverride;

        /// <summary>使える（U# の内部が見つかり、パッチが当たった）</summary>
        internal static bool Available { get; private set; }

        /// <summary>直近のコンパイルの様子（ログ・テスト用）。例：「作り直し 3 · 飛ばし 88」</summary>
        internal static string LastSummary;

        // ---- U# の内部 ----------------------------------------------------------------------

        private static FieldInfo _typeSymbolLookup;   // CompilationContext._typeSymbolLookup（ConcurrentDictionary<ITypeSymbol, TypeSymbol>）
        private static FieldInfo _memberSymbols;      // TypeSymbol._typeSymbols（ConcurrentDictionary<ISymbol, Symbol>。Bind で作ったメンバー）
        private static PropertyInfo _directDependencies;   // Symbol.DirectDependencies（ImmutableArray<Symbol>）
        private static PropertyInfo _options;         // CompilationContext.Options
        private static FieldInfo _programAsset;       // ModuleBinding.programAsset
        private static MethodInfo _emitAllPrograms;   // UdonSharpCompilerV1.EmitAllPrograms

        internal static void Apply(Harmony harmony)
        {
            try
            {
                // アセットの読み込みの手伝いのプロセス（AssetImportWorker）も、エディターのコードを読み込んで U# のコンパイルを走らせる。
                // 控え（Library の下）を本体と取り合わないように、そちらでは使わない
                if (ImportWorker.Active)
                    return;
                Type compiler = AccessTools.TypeByName("UdonSharp.Compiler.UdonSharpCompilerV1");
                Type programAsset = AccessTools.TypeByName("UdonSharp.UdonSharpProgramAsset");
                Type editorCache = AccessTools.TypeByName("UdonSharp.UdonSharpEditorCache");
                Type editorManager = AccessTools.TypeByName("UdonSharpEditor.UdonSharpEditorManager");

                _typeSymbolLookup = AccessTools.Field(UdonSharpInternals.CompilationContext, "_typeSymbolLookup");
                _memberSymbols = AccessTools.Field(UdonSharpInternals.TypeSymbol, "_typeSymbols");
                _directDependencies = AccessTools.Property(UdonSharpInternals.Symbol, "DirectDependencies");
                _options = AccessTools.Property(UdonSharpInternals.CompilationContext, "Options");
                _programAsset = AccessTools.Field(UdonSharpInternals.ModuleBinding, "programAsset");
                _emitAllPrograms = compiler == null ? null : AccessTools.Method(compiler, "EmitAllPrograms");
                MethodInfo cleanup = compiler == null ? null : AccessTools.Method(compiler, "CleanupCompile");
                MethodInfo apply = programAsset == null ? null : AccessTools.Method(programAsset, "ApplyProgram");
                MethodInfo setUasm = editorCache == null ? null : AccessTools.Method(editorCache, "SetUASMStr");
                MethodInfo fixup = editorManager == null ? null : AccessTools.Method(editorManager, "RunPostBuildSceneFixup");

                if (_typeSymbolLookup == null || _memberSymbols == null || _directDependencies == null || _options == null || _programAsset == null
                    || _emitAllPrograms == null || cleanup == null || apply == null || setUasm == null || fixup == null)
                    return;

                harmony.Patch(_emitAllPrograms, prefix: new HarmonyMethod(typeof(ProgramSkip), nameof(PrefixEmitAll)));
                harmony.Patch(apply, prefix: new HarmonyMethod(typeof(ProgramSkip), nameof(PrefixApply)));
                harmony.Patch(setUasm, prefix: new HarmonyMethod(typeof(ProgramSkip), nameof(PrefixSetUasm)));
                harmony.Patch(fixup, postfix: new HarmonyMethod(typeof(ProgramSkip), nameof(PostfixFixup)));
                harmony.Patch(cleanup, postfix: new HarmonyMethod(typeof(ProgramSkip), nameof(PostfixCleanup)));
                Available = true;
            }
            catch (Exception)
            {
                // この機能だけ使わない（作り直しを飛ばさないだけで、コンパイルは変わらない）
                Available = false;
            }
        }

        // ---- 書き換えの側から受け取るもの ----------------------------------------------------

        /// <summary>変更分だけで書き換えた U# のコンパイル（CompilationContext）</summary>
        private static readonly ConditionalWeakTable<object, object> IncrementalContexts = new ConditionalWeakTable<object, object>();

        /// <summary>書き換える前のソース（パス → ハッシュ）。U# のコンパイルごと</summary>
        private static readonly ConditionalWeakTable<object, Dictionary<string, string>> Originals = new ConditionalWeakTable<object, Dictionary<string, string>>();

        /// <summary>UdonSharp Plus の書き換えが、変更分だけで済んだ（IncrementalLowering.TryProcess から）</summary>
        internal static void MarkIncremental(object context)
        {
            if (context == null)
                return;
            lock (IncrementalContexts)
            {
                IncrementalContexts.Remove(context);
                IncrementalContexts.Add(context, null);
            }
        }

        private static bool IsIncremental(object context)
        {
            lock (IncrementalContexts)
                return IncrementalContexts.TryGetValue(context, out _);
        }

        /// <summary>書き換える前のソースを控える（書き換えると、ModuleBinding のソースは書き換えたあとのものになる）</summary>
        internal static void CaptureOriginals(object context, Array bindings)
        {
            try
            {
                if (context == null || !Available || !UdonSharpPlusSettings.SkipUnchangedPrograms)
                    return;
                var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (object b in bindings)
                {
                    if (!(UdonSharpInternals.BindingTree.GetValue(b) is SyntaxTree tree) || !(UdonSharpInternals.BindingFilePath.GetValue(b) is string path))
                        continue;
                    hashes[path] = Hash(tree.GetText().ToString());
                }
                lock (Originals)
                {
                    Originals.Remove(context);
                    Originals.Add(context, hashes);
                }
            }
            catch (Exception)
            {
                // 控えがなければ、その回は作り直しを飛ばさない（Decide で originals が null）
            }
        }

        // ---- たどるファイル ----------------------------------------------------------------------

        /// <summary>
        /// プログラム（ルートの型）の中身が変わりうるファイル（ModuleBinding のパス）。Bind のあとに呼ぶ。
        /// 自分と基底の型と、そのメンバーがたどる型・メンバーを宣言したファイル
        /// </summary>
        internal static SortedSet<string> Dependencies(object context, INamedTypeSymbol root) => Dependencies(context, root, TreePaths(context));

        /// <summary>
        /// SyntaxTree → ファイルのパス。U# はソースをパスなしで読む（SyntaxTree.FilePath が空）ので、ModuleBinding のパスで引く
        /// </summary>
        internal static Dictionary<SyntaxTree, string> TreePaths(object context)
        {
            var paths = new Dictionary<SyntaxTree, string>();
            foreach (object b in (Array)UdonSharpInternals.ModuleBindings.GetValue(context))
                if (UdonSharpInternals.BindingTree.GetValue(b) is SyntaxTree tree && UdonSharpInternals.BindingFilePath.GetValue(b) is string path)
                    paths[tree] = path;
            return paths;
        }

        private static SortedSet<string> Dependencies(object context, INamedTypeSymbol root, Dictionary<SyntaxTree, string> paths)
        {
            var lookup = (IDictionary)_typeSymbolLookup.GetValue(context);
            var walk = new Walk(paths);
            for (INamedTypeSymbol t = root; t != null && !IsUdonSharpBehaviourBase(t); t = t.BaseType)
                walk.Hierarchy.Add(t.OriginalDefinition);
            foreach (INamedTypeSymbol t in walk.Hierarchy.ToList())
            {
                walk.AddType(t);
                object typeSymbol = lookup.Contains(t) ? lookup[t] : null;
                if (typeSymbol == null || !(_memberSymbols.GetValue(typeSymbol) is IDictionary members))
                    continue;
                foreach (object member in members.Values.Cast<object>().ToList())
                    walk.Visit(member);
            }
            return walk.Files;
        }

        private static bool IsUdonSharpBehaviourBase(INamedTypeSymbol t) =>
            t.Name == "UdonSharpBehaviour" && t.ContainingNamespace?.ToDisplayString() == "UdonSharp";

        private sealed class Walk
        {
            public readonly SortedSet<string> Files = new SortedSet<string>(StringComparer.Ordinal);
            public readonly HashSet<INamedTypeSymbol> Hierarchy = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            private readonly HashSet<object> _visited = new HashSet<object>(ReferenceComparer.Instance);
            private readonly HashSet<ITypeSymbol> _types = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            private readonly Dictionary<SyntaxTree, string> _paths;

            public Walk(Dictionary<SyntaxTree, string> paths) => _paths = paths;

            public void Visit(object symbol)
            {
                if (symbol == null || !_visited.Add(symbol))
                    return;
                if (!(UdonSharpInternals.SymbolRoslynSymbol.GetValue(symbol) is ISymbol roslyn))
                    return;
                if (roslyn is ITypeSymbol type)
                {
                    AddType(type);
                    return;
                }
                AddFiles(roslyn);
                INamedTypeSymbol containing = roslyn.ContainingType;
                if (containing != null)
                    AddType(containing);
                if (roslyn is IMethodSymbol method)
                {
                    foreach (ITypeSymbol argument in method.TypeArguments)
                        AddType(argument);
                    AddType(method.ReturnType);
                    foreach (IParameterSymbol parameter in method.Parameters)
                        AddType(parameter.Type);
                }
                else if (roslyn is IFieldSymbol field)
                    AddType(field.Type);
                else if (roslyn is IPropertySymbol property)
                    AddType(property.Type);

                // 別の Behaviour のインスタンスのメンバーは、呼ぶ側に名前（レイアウト）しか入らないので、中はたどらない（U# の EmitContext.Emit と同じ線引き）
                if (!roslyn.IsStatic && containing != null && containing.IsUdonSharpBehaviourType() && !Hierarchy.Contains(containing.OriginalDefinition))
                    return;
                foreach (object dependency in Dependencies(symbol))
                    Visit(dependency);
            }

            public void AddType(ITypeSymbol type)
            {
                while (type is IArrayTypeSymbol array)
                    type = array.ElementType;
                if (type == null || type is ITypeParameterSymbol || !_types.Add(type))
                    return;
                if (type is INamedTypeSymbol named)
                {
                    foreach (ITypeSymbol argument in named.TypeArguments)
                        AddType(argument);
                    if (!SymbolEqualityComparer.Default.Equals(named, named.OriginalDefinition))
                    {
                        AddType(named.OriginalDefinition);
                        return;
                    }
                    if (named.ContainingType != null)
                        AddType(named.ContainingType);
                }
                AddFiles(type);
                // 基底：Behaviour のレイアウト（メソッドの名前の番号）は、基底のメンバーの並びで決まる
                if (type.BaseType != null)
                    AddType(type.BaseType);
                // 型が Bind されて、メンバーの依存がわかっているなら、それ自体はたどらない（使ったメンバーは、Visit で個別にたどる）
            }

            private void AddFiles(ISymbol symbol)
            {
                foreach (SyntaxReference reference in symbol.OriginalDefinition.DeclaringSyntaxReferences)
                {
                    // U# がコンパイルするソースのものだけ（参照するアセンブリの型は、版・署名で見る）
                    if (reference.SyntaxTree != null && _paths.TryGetValue(reference.SyntaxTree, out string path))
                        Files.Add(path);
                }
            }

            private static IEnumerable<object> Dependencies(object symbol)
            {
                object value = _directDependencies.GetValue(symbol);
                if (value == null)
                    return Array.Empty<object>();
                // 依存がまだ決まっていない（Bind していない）シンボルは、ImmutableArray の既定値
                if (value.GetType().GetProperty("IsDefault")?.GetValue(value) is bool isDefault && isDefault)
                    return Array.Empty<object>();
                return ((IEnumerable)value).Cast<object>().ToList();
            }
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private static bool IsUdonSharpBehaviourType(this INamedTypeSymbol type)
        {
            for (INamedTypeSymbol t = type; t != null; t = t.BaseType)
                if (IsUdonSharpBehaviourBase(t))
                    return true;
            return false;
        }

        // ---- 指紋 --------------------------------------------------------------------------------

        /// <summary>全体で決まるもの（どのプログラムの指紋にも入れる）</summary>
        internal static string GlobalPart(object context, IEnumerable<INamedTypeSymbol> roots, IEnumerable<SyntaxTree> trees)
        {
            var text = new StringBuilder();
            text.Append("v").Append(StoreVersion).Append('|').Append(IncrementalLowering.Versions).Append('\n');
            // コンパイルの設定。並列に組むか（ConcurrentBuild）は、結果に関わらない。
            // ビルドの対象（CurrentBuildTarget）は、U# の入口で違う（CompileAllCsPrograms は NoTarget、CompileSync は今の対象）が、
            // 効くのは各アセンブリのプリプロセッサのシンボル（UdonSharpUtils.GetProjectDefines）だけなので、そちらで見る
            object options = _options?.GetValue(context);
            if (options != null)
                foreach (PropertyInfo p in options.GetType().GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal))
                    if (p.Name != "ConcurrentBuild" && p.Name != "CurrentBuildTarget")
                        text.Append(p.Name).Append('=').Append(p.GetValue(options)).Append('\n');
            // プリプロセッサのシンボル（アセンブリごとに違うので、全部の組）
            var defines = new SortedSet<string>(StringComparer.Ordinal);
            foreach (SyntaxTree tree in trees)
                if (tree.Options is CSharpParseOptions parse)
                    defines.Add(string.Join(";", parse.PreprocessorSymbolNames.OrderBy(s => s, StringComparer.Ordinal)));
            foreach (string set in defines)
                text.Append("defines=").Append(set).Append('\n');
            // Behaviour の継承の表（U# は、継承されている型かどうかで、型の番号の配列・GetComponent の作り方を変える）
            foreach (string line in roots.Select(r =>
                         {
                             var chain = new List<string>();
                             for (INamedTypeSymbol t = r; t != null && !IsUdonSharpBehaviourBase(t); t = t.BaseType)
                                 chain.Add(t.ToDisplayString());
                             return string.Join("<", chain);
                         }).OrderBy(s => s, StringComparer.Ordinal))
                text.Append("root=").Append(line).Append('\n');
            // インタフェースの実装の印（MethodExportLayoutPatch がメソッドの名前を決めるのに使う）
            text.Append("keys=").Append(string.Join(";", InterfaceNaming.ImplementationKeys.OrderBy(s => s, StringComparer.Ordinal))).Append('\n');
            return text.ToString();
        }

        /// <summary>プログラムの指紋：全体で決まるもの＋たどるファイルの、書き換えたあとと元のソースのハッシュ</summary>
        internal static string Fingerprint(string global, SortedSet<string> files, IReadOnlyDictionary<string, string> lowered, IReadOnlyDictionary<string, string> originals)
        {
            var text = new StringBuilder(global);
            foreach (string path in files)
            {
                text.Append(path).Append('|');
                text.Append(lowered.TryGetValue(path, out string l) ? l : "-").Append('|');
                text.Append(originals != null && originals.TryGetValue(path, out string o) ? o : "-").Append('\n');
            }
            return Hash(text.ToString());
        }

        /// <summary>
        /// ルートの型ごとの指紋（Bind のあと、Emit の前に呼ぶ）。originals は、書き換える前のソースのハッシュ（パス → Hash）。
        /// テスト用のコンパイラーからも呼ぶ（指紋が同じなら、出力も同じことを確かめる）
        /// </summary>
        internal static string[] Fingerprints(object context, IReadOnlyList<INamedTypeSymbol> roots, IReadOnlyDictionary<string, string> originals)
        {
            var lowered = new Dictionary<string, string>(StringComparer.Ordinal);
            var trees = new List<SyntaxTree>();
            Dictionary<SyntaxTree, string> paths = TreePaths(context);
            foreach (object b in (Array)UdonSharpInternals.ModuleBindings.GetValue(context))
                if (UdonSharpInternals.BindingTree.GetValue(b) is SyntaxTree tree)
                {
                    trees.Add(tree);
                    if (paths.TryGetValue(tree, out string path))
                        lowered[path] = Hash(tree.GetText().ToString());
                }
            string global = GlobalPart(context, roots, trees);
            var fingerprints = new string[roots.Count];
            for (int i = 0; i < roots.Count; i++)
                fingerprints[i] = Fingerprint(global, Dependencies(context, roots[i], paths), lowered, originals);
            return fingerprints;
        }

        internal static string Hash(string text)
        {
            using (SHA1 sha = SHA1.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        // ---- 保存 --------------------------------------------------------------------------------

        [Serializable]
        internal sealed class Entry
        {
            public string key;           // ソースのパス
            public int asset;            // プログラムのアセットの InstanceID（エディターを起動している間だけ同じ）
            public string fingerprint;
        }

        [Serializable]
        private sealed class Store
        {
            public int version;
            public string session;       // エディターの起動ごとの印（起動し直したら使わない）
            public List<Entry> entries = new List<Entry>();
        }

        /// <summary>テストで、エディターの起動ごとの印を差し替える</summary>
        internal static string SessionOverride;

        /// <summary>テストで、設定（変わらないプログラムの作り直しを飛ばす）を差し替える</summary>
        internal static bool? EnabledOverride;

        private static string Session
        {
            get
            {
                if (SessionOverride != null)
                    return SessionOverride;
                using (var process = System.Diagnostics.Process.GetCurrentProcess())
                    return process.Id + "@" + process.StartTime.ToUniversalTime().Ticks;
            }
        }

        private static string PathOfStore => StorePathOverride ?? StorePath;

        private static Dictionary<string, Entry> ReadStore()
        {
            try
            {
                if (!File.Exists(PathOfStore))
                    return new Dictionary<string, Entry>(StringComparer.Ordinal);
                var store = JsonUtility.FromJson<Store>(File.ReadAllText(PathOfStore));
                if (store == null || store.version != StoreVersion || store.session != Session || store.entries == null)
                    return new Dictionary<string, Entry>(StringComparer.Ordinal);
                var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
                foreach (Entry e in store.entries)
                    if (e?.key != null)
                        map[e.key] = e;
                return map;
            }
            catch (Exception)
            {
                return new Dictionary<string, Entry>(StringComparer.Ordinal);
            }
        }

        private static void WriteStore(Dictionary<string, Entry> map)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathOfStore));
                var store = new Store
                {
                    version = StoreVersion,
                    session = Session,
                    entries = map.Values.OrderBy(e => e.key, StringComparer.Ordinal).ToList(),
                };
                File.WriteAllText(PathOfStore, JsonUtility.ToJson(store, true));
            }
            catch (Exception)
            {
                // 書けなければ、次は作り直すだけ
            }
        }

        /// <summary>控えを消す（次に変わらないプログラムがあっても、作り直す）</summary>
        internal static void Clear()
        {
            try
            {
                if (File.Exists(PathOfStore))
                    File.Delete(PathOfStore);
            }
            catch (Exception)
            {
                // 消せなくても、版・起動の印が合わなければ使わない
            }
        }

        // ---- パッチ ------------------------------------------------------------------------------

        [ThreadStatic] private static bool _inner;

        /// <summary>この回に飛ばしたプログラムのアセット（ApplyProgram・SetUASMStr を飛ばす）</summary>
        private static volatile HashSet<object> _skipped;

        /// <summary>この回に作り直したプログラムの指紋（コンパイルが最後まで成功したら、控えに入れる）</summary>
        private static volatile List<Entry> _pending;

        // 引数名は元のメソッドと揃える（Harmony は名前で対応づける）
        private static bool PrefixEmitAll(object bindings, object compilationContext, Assembly assembly)
        {
            if (_inner || !(bindings is Array all))
                return true;
            return EmitSome(all, compilationContext, assembly);
        }

        private static bool EmitSome(Array bindings, object compilationContext, Assembly assembly)
        {
            _skipped = null;
            _pending = null;
            LastSummary = null;
            Array emit;
            try
            {
                emit = Decide(bindings, compilationContext);
            }
            catch (Exception e)
            {
                // 決められなければ、すべて作り直す（控えも使えないので消す）
                Clear();
                _skipped = null;
                _pending = null;
                if (IncrementalLowering.LogEnabled)
                    Debug.LogWarning("[UdonSharpPlus] " + Loc.T("プログラムの作り直しを飛ばすかを決められなかったため、すべて作り直します：", "Could not decide which programs to skip, so all are rebuilt: ") + e);
                return true;
            }
            if (emit == null || emit.Length == bindings.Length)
                return true;

            _inner = true;
            try
            {
                _emitAllPrograms.Invoke(null, new object[] { emit, compilationContext, assembly });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
            finally
            {
                _inner = false;
            }
            return false;
        }

        /// <summary>作り直すプログラムの binding（元の配列と同じ型）。すべて作り直すなら null</summary>
        private static Array Decide(Array bindings, object context)
        {
            if (!Available || !(EnabledOverride ?? UdonSharpPlusSettings.SkipUnchangedPrograms))
            {
                Plan(false, false, Array.Empty<Program>());
                return null;
            }

            var roots = new List<(INamedTypeSymbol Type, object Binding, object Asset, string Key)>();
            foreach (object tuple in bindings)
            {
                var type = (INamedTypeSymbol)tuple.GetType().GetField("Item1").GetValue(tuple);
                object binding = tuple.GetType().GetField("Item2").GetValue(tuple);
                roots.Add((type, binding, _programAsset.GetValue(binding), UdonSharpInternals.BindingFilePath.GetValue(binding) as string ?? type.ToDisplayString()));
            }

            Dictionary<string, string> originals;
            lock (Originals)
                Originals.TryGetValue(context, out originals);
            string[] fingerprints = Fingerprints(context, roots.Select(r => r.Type).ToList(), originals);

            bool incremental = IsIncremental(context) && originals != null;
            var programs = roots.Select((r, i) => new Program { Key = r.Key, Asset = InstanceId(r.Asset), Fingerprint = fingerprints[i] }).ToList();
            PlanResult plan = Plan(true, incremental, programs);
            var skipped = new HashSet<object>(ReferenceComparer.Instance);
            foreach (int i in plan.Skip)
                skipped.Add(roots[i].Asset);
            List<int> emit = plan.Emit;
            _skipped = skipped;
            _pending = plan.Pending;
            LastSummary = (incremental ? "" : "all (full lowering) · ") + $"rebuilt {emit.Count} · skipped {skipped.Count}";
            if (IncrementalLowering.LogEnabled)
                Debug.Log("[UdonSharpPlus] " + Loc.T($"プログラム：作り直し {emit.Count} · 飛ばし {skipped.Count}", $"Programs: rebuilt {emit.Count} · skipped {skipped.Count}")
                          + (incremental
                              ? Loc.T($"（控えにない {plan.NotStored} · アセットが違う {plan.AssetChanged} · 指紋が違う {plan.FingerprintChanged}）",
                                  $" (not stored {plan.NotStored} · asset changed {plan.AssetChanged} · fingerprint changed {plan.FingerprintChanged})")
                              : Loc.T("（全部を書き換えた回）", " (full lowering)")));
            if (skipped.Count == 0)
                return null;

            Array result = Array.CreateInstance(bindings.GetType().GetElementType(), emit.Count);
            for (int i = 0; i < emit.Count; i++)
                result.SetValue(bindings.GetValue(emit[i]), i);
            return result;
        }

        /// <summary>プログラム 1 つ分の、飛ばすかを決める材料</summary>
        internal sealed class Program
        {
            public string Key;           // ソースのパス
            public int Asset;            // プログラムのアセットの InstanceID（取れなければ 0）
            public string Fingerprint;
        }

        internal sealed class PlanResult
        {
            public readonly List<int> Emit = new List<int>();     // 作り直す（programs の添え字）
            public readonly List<int> Skip = new List<int>();     // 飛ばす
            public readonly List<Entry> Pending = new List<Entry>();   // 成功したら控えに入れる（Commit）
            public int NotStored, AssetChanged, FingerprintChanged;   // 作り直した理由（ログ用。全部の書き換えの回・設定がオフの回は数えない）
        }

        /// <summary>
        /// どのプログラムを飛ばすかを決め、作り直すプログラムの控えを先に消す（コンパイルが途中で止まると、アセットのプログラムは前回の指紋と合わなくなるため）。
        /// 飛ばすのは、設定がオン・変更分だけの書き換え・アセットが同じ・指紋が同じ、がそろったものだけ。
        /// 設定がオフなら控えを消し、全部の書き換えの回は控えを空にする（どちらも、すべて作り直す）
        /// </summary>
        internal static PlanResult Plan(bool enabled, bool incremental, IReadOnlyList<Program> programs)
        {
            var result = new PlanResult();
            if (!enabled)
            {
                Clear();
                result.Emit.AddRange(Enumerable.Range(0, programs.Count));
                return result;
            }
            Dictionary<string, Entry> stored = incremental ? ReadStore() : new Dictionary<string, Entry>(StringComparer.Ordinal);
            for (int i = 0; i < programs.Count; i++)
            {
                Program p = programs[i];
                Entry e = null;
                bool found = incremental && p.Key != null && stored.TryGetValue(p.Key, out e);
                bool same = found && p.Asset != 0 && e.asset == p.Asset && e.fingerprint == p.Fingerprint;
                if (same)
                {
                    result.Skip.Add(i);
                    continue;
                }
                if (incremental)
                {
                    if (!found)
                        result.NotStored++;
                    else if (p.Asset == 0 || e.asset != p.Asset)
                        result.AssetChanged++;
                    else
                        result.FingerprintChanged++;
                }
                result.Emit.Add(i);
                if (p.Key != null)
                    stored.Remove(p.Key);
                if (p.Asset != 0 && p.Key != null)
                    result.Pending.Add(new Entry { key = p.Key, asset = p.Asset, fingerprint = p.Fingerprint });
            }
            WriteStore(stored);
            return result;
        }

        /// <summary>プログラムの反映まで成功した：作り直したプログラムの指紋を控えに入れる</summary>
        internal static void Commit(IReadOnlyList<Entry> pending)
        {
            if (pending == null || pending.Count == 0)
                return;
            Dictionary<string, Entry> stored = ReadStore();
            foreach (Entry e in pending)
                stored[e.key] = e;
            WriteStore(stored);
        }

        // Object.GetInstanceID() は、メインスレッドの外（Emit はワーカースレッドで動く）では使えないので、フィールドを直接読む
        private static readonly FieldInfo InstanceIdField = typeof(UnityEngine.Object).GetField("m_InstanceID", BindingFlags.NonPublic | BindingFlags.Instance);

        private static int InstanceId(object asset)
        {
            try
            {
                return asset is UnityEngine.Object o && !ReferenceEquals(o, null) && InstanceIdField?.GetValue(o) is int id ? id : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool PrefixApply(object __instance) => !IsSkipped(__instance);

        private static bool PrefixSetUasm(object programAsset) => !IsSkipped(programAsset);

        private static bool IsSkipped(object asset)
        {
            HashSet<object> skipped = _skipped;
            return skipped != null && asset != null && skipped.Contains(asset);
        }

        /// <summary>プログラムの反映まで成功した：作り直したプログラムの指紋を控えに入れる</summary>
        private static void PostfixFixup()
        {
            List<Entry> pending = _pending;
            _pending = null;
            Commit(pending);
        }

        /// <summary>U# のコンパイルの後始末（成功しても失敗しても通る）</summary>
        private static void PostfixCleanup()
        {
            _skipped = null;
            _pending = null;
        }
    }
}
