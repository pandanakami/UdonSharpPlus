using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UnityEditor;
using UnityEngine;

namespace UdonSharpPlus.Tests
{
    /// <summary>U# のソース 1 ファイル分（ファイル名はクラス名と同じにする）</summary>
    internal readonly struct TestSource
    {
        public readonly string FileName;
        public readonly string Text;

        /// <summary>
        /// このファイルだけに足すシンボル（null なら足さない）。U# はアセンブリ（Assembly-CSharp・U# Assembly Definition を付けた asmdef）ごとの
        /// シンボルで解析するので、asmdef の Define Constraints・Version Defines のあるファイルを真似る（#272）
        /// </summary>
        public readonly string[] Defines;

        /// <summary>
        /// FileName が "Assets/" か "Packages/" で始まるときは、そのパスに置く（U# の asmdef をパッケージの中に置く場合など。#272）。
        /// ほかは "Assets/UdonSharpPlusTests/" の下に置く
        /// </summary>
        public TestSource(string fileName, string text, string[] defines = null)
        {
            FileName = fileName;
            Text = text;
            Defines = defines;
        }
    }

    internal sealed class NetworkEventInfo
    {
        public string Name;
        public List<(string Name, string Type)> Parameters = new List<(string, string)>();

        public override string ToString() => $"{Name}({string.Join(", ", Parameters.Select(p => $"{p.Name}:{p.Type}"))})";
    }

    internal sealed class DebugMethodInfo
    {
        public string MethodName;
        public string FilePath;
        public List<(int Line, int Character)> Positions = new List<(int, int)>();

        public override string ToString() => $"{MethodName} {FilePath} [{string.Join(", ", Positions.Select(p => $"{p.Line + 1}:{p.Character + 1}"))}]";
    }

    /// <summary>1 つの UdonSharpBehaviour から生成された Udon プログラム</summary>
    internal sealed class ProgramResult
    {
        public string TypeName;

        /// <summary>UdonAssembly（AssemblyModule.BuildUasmStr の結果）</summary>
        public string Uasm;

        /// <summary>
        /// 変わらないプログラムの作り直しを飛ばす（#234）ときの指紋（ProgramSkip.Fingerprints）。
        /// 前のコンパイルと同じなら、ほかの出力もすべて同じでなければならない
        /// </summary>
        public string Fingerprint;

        /// <summary>ヒープの初期値（定数・リフレクション用の値など）。シンボル名 → 値</summary>
        public SortedDictionary<string, string> HeapDefaults = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>[NetworkCallable] の通信用メタデータ</summary>
        public List<NetworkEventInfo> NetworkEvents = new List<NetworkEventInfo>();

        /// <summary>デバッグ情報（AssemblyDebugInfo）：メソッドごとのファイルと、記録された位置（行・列は 0 始まり）</summary>
        public List<DebugMethodInfo> DebugMethods = new List<DebugMethodInfo>();

        /// <summary>
        /// フィールドの初期値（#277）。U# の AssembleProgram と同じく、書き換え後の C# のクラスを作ってフィールドの初期化子を C# として走らせ、
        /// 読んだ値（宣言したクラスのフィールドだけ。名前 → "型名: 値"、null は "null"）。本物の U# は、この値をヒープの初期値にする
        /// </summary>
        public SortedDictionary<string, string> FieldValues = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// 初期化子を走らせる・値を U# の写し方で写すときの例外（なければ null）。本物の U# では、ここで例外が出るとコンパイルが止まる
        /// </summary>
        public string FieldInitializerException;

        /// <summary>コードのエクスポート（エントリポイント）</summary>
        public IEnumerable<string> EntryPoints => Exports(".code_start", ".code_end");

        /// <summary>データのエクスポート（public フィールドなど）</summary>
        public IEnumerable<string> ExportedSymbols => Exports(".data_start", ".data_end");

        private IEnumerable<string> Exports(string begin, string end)
        {
            bool inside = false;
            foreach (string raw in Uasm.Split('\n'))
            {
                string line = raw.Trim();
                if (line == begin) inside = true;
                else if (line == end) inside = false;
                else if (inside && line.StartsWith(".export ", StringComparison.Ordinal))
                    yield return line.Substring(".export ".Length).Trim();
            }
        }
    }

    internal sealed class CompileResult
    {
        public readonly List<ProgramResult> Programs = new List<ProgramResult>();

        /// <summary>U# とRoslyn の診断（"Error: path(line,col): message" 形式、並びは安定化済み）</summary>
        public readonly List<string> Diagnostics = new List<string>();

        /// <summary>本パッケージが出したログ（"Warning: [UdonSharpPlus] ..." 形式）</summary>
        public readonly List<string> Logs = new List<string>();

        public bool HasErrors => Diagnostics.Any(d => d.StartsWith("Error", StringComparison.Ordinal));

        public ProgramResult this[string typeName] =>
            Programs.FirstOrDefault(p => p.TypeName == typeName || p.TypeName.EndsWith("." + typeName, StringComparison.Ordinal))
            ?? throw new KeyNotFoundException($"program '{typeName}' not found. programs: {string.Join(", ", Programs.Select(p => p.TypeName))}");
    }

    /// <summary>
    /// U# のソースをメモリ上でコンパイルし、UdonAssembly・通信用メタデータ・診断を返す（Redmine #42 の手順）。
    ///
    /// UdonSharpCompilerV1.Compile と同じ流れをリフレクションでなぞり、次の 2 か所だけ置き換える。
    ///   - ファイル読み込み（LoadSyntaxTreesAndCreateModules）の代わりに、ソース文字列から ModuleBinding を作る。
    ///     本パッケージの Postfix は通らないので、InterfaceLowering.Process を直接呼ぶ
    ///   - EmitAllPrograms（CurrentJob と programAsset に依存）の代わりに、Emit と UdonAssembly の生成だけ行う
    /// U# はユーザー定義型を Unity のコンパイル済みアセンブリから探すので、Roslyn で作ったアセンブリを読み込み、
    /// CompilerUdonInterface._udonSharpAssemblies に一時的に追加する。
    ///
    /// U# の内部 API に依存しているので、SDK 更新で名前が変わるとここが例外を出す（それ自体が更新の検知になる）。
    /// </summary>
    internal static class UdonSharpTestCompiler
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private const string SourceDir = "Assets/UdonSharpPlusTests/";

        // UdonSharp.Lib.Internal.CompilerConstants と同じ値
        private const string UsbTypeIDHeapKey = "__refl_typeid";
        private const string UsbTypeNameHeapKey = "__refl_typename";
        private const string UsbTypeIDArrayHeapKey = "__refl_typeids";

        // 書き換え（InterfaceLowering.Process）と同じロック。コンパイル全体をこの中で行い、裏で走る U# のコンパイル（CI では
        // プロジェクトを読み込んだときに走る）の書き換えと重ならないようにする。重なると、static の位置の印（SourceMap）や、
        // テストが差し替える言語・注意の設定が混ざる（#164 の CI で発覚）
        private static object CompileLock => InterfaceLowering.ProcessLock;
        private static int _assemblyCounter;

        private static Assembly _editorAssembly;
        private static Assembly _runtimeAssembly;

        private static Assembly EditorAssembly => _editorAssembly ?? (_editorAssembly = FindAssembly("UdonSharp.Editor"));
        private static Assembly RuntimeAssembly => _runtimeAssembly ?? (_runtimeAssembly = FindAssembly("UdonSharp.Runtime"));

        private static Assembly FindAssembly(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name)
            ?? throw new InvalidOperationException($"assembly '{name}' not found");

        private static Type EditorType(string fullName) =>
            EditorAssembly.GetType(fullName) ?? throw new MissingMemberException($"type '{fullName}' not found. UdonSharp internals may have changed.");

        /// <summary>parameters を省略すると名前だけで探す（オーバーロードがあるときは型を渡す。引数なしは Type.EmptyTypes）</summary>
        private static MethodInfo Method(Type type, string name, Type[] parameters = null)
        {
            MethodInfo m = parameters == null ? type.GetMethod(name, All) : type.GetMethod(name, All, null, parameters, null);
            return m ?? throw new MissingMemberException(type.FullName, name);
        }

        private static MethodInfo Method(Type type, string name, Type parameter, params Type[] more) =>
            Method(type, name, new[] { parameter }.Concat(more).ToArray());

        private static PropertyInfo Property(Type type, string name) =>
            type.GetProperty(name, All) ?? throw new MissingMemberException(type.FullName, name);

        private static FieldInfo Field(Type type, string name) =>
            type.GetField(name, All) ?? throw new MissingMemberException(type.FullName, name);

        /// <summary>
        /// U# 自身のライブラリ（UdonSharp.Lib.Internal.GetComponentShim など）のソース。
        /// 本物の U# は、ユーザーのスクリプトと一緒にこれもコンパイル対象に入れ、GetComponent&lt;ユーザーの UdonSharpBehaviour&gt;() などで名前で探して呼ぶ。
        /// 入れないと、その書き方が U# の内部の例外になり、本パッケージがライブラリを書き換えてしまう不具合（#78）も見つからない
        /// </summary>
        private static IEnumerable<(string Path, string Text)> LibrarySources()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(RuntimeAssembly)
                          ?? throw new InvalidOperationException("package of UdonSharp.Runtime not found");
            string root = Path.Combine(package.resolvedPath, "Integrations", "UdonSharp", "Runtime", "Libraries");
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"UdonSharp libraries not found: {root}. UdonSharp internals may have changed.");
            return Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => (package.assetPath + "/" + p.Substring(package.resolvedPath.Length + 1).Replace('\\', '/'), File.ReadAllText(p)));
        }

        /// <summary>
        /// エディタでのコンパイル（プレイモード・ClientSim）と同じく定義するシンボル。
        /// 本物の U# は、Unity のアセンブリのシンボルから UdonSharpUtils.GetProjectDefines で作る（アップロード用のビルドでは UNITY_EDITOR で始まるものを外し、
        /// どちらでも COMPILER_UDONSHARP を足す）。テストは環境で結果が変わらないよう、#if でよく使うものだけにする（#91）
        /// </summary>
        public static readonly string[] EditorDefines = { "UNITY_EDITOR", "COMPILER_UDONSHARP" };

        /// <summary>生成（Emit）を、U# と同じくプログラムごとに並列で行う（既定は順番。結果の比べやすさのため）</summary>
        public static bool ParallelEmit;

        /// <summary>プログラムの指紋（ProgramResult.Fingerprint。#234）を出す（既定は出さない。時間がかかるため）</summary>
        public static bool ComputeFingerprints;

        /// <summary>U# のコンパイルの設定のビルドの対象（null なら今の対象。U# の入口によって NoTarget のこともある。#234）</summary>
        public static BuildTarget? BuildTargetOverride;

        public static CompileResult Compile(params TestSource[] sources) => Compile(EditorDefines, sources);

        /// <summary>テストのソースを置くパス（TestSource.FileName の説明を参照）</summary>
        private static string PathOf(string fileName) =>
            fileName.StartsWith("Assets/", StringComparison.Ordinal) || fileName.StartsWith("Packages/", StringComparison.Ordinal) ? fileName : SourceDir + fileName;

        public static CompileResult Compile(string[] defines, params TestSource[] sources) => Compile(defines, null, sources);

        /// <summary>
        /// dumpDir を渡すと、書き換え後のソースをそこに出す（本物の Library/UdonSharpPlus/ は汚さない。#100）。
        /// null なら出さない
        /// </summary>
        public static CompileResult Compile(string[] defines, string dumpDir, params TestSource[] sources)
        {
            lock (CompileLock)
            {
                bool dump = InterfaceLowering.DumpEnabled;
                string dir = InterfaceLowering.DumpDir;
                // コンパイル時の注意（#118）は、注意のテスト（UdonSharpPlusSettings.NoticeOverride を決めるもの）のほかでは出さない
                var notices = UdonSharpPlusSettings.NoticeOverride;
                if (notices == null)
                    UdonSharpPlusSettings.NoticeOverride = _ => false;
                // 文言は日本語に固定する（期待値・ゴールデンが日本語のため。#67）。英語のテストは JapaneseOverride = false にしてから呼ぶ
                bool? japanese = UdonSharpPlusSettings.JapaneseOverride;
                if (japanese == null)
                    UdonSharpPlusSettings.JapaneseOverride = true;
                InterfaceLowering.DumpEnabled = dumpDir != null;
                if (dumpDir != null)
                    InterfaceLowering.DumpDir = dumpDir;
                // 変更分だけの書き換え（#204）は、そのテスト（EnabledOverride を決めるもの）のほかでは使わない（手元の設定で、本物のキャッシュを使わないように）。
                // 書き換えの様子のログも出さない（ゴールデンの出力に入るため）
                bool? incremental = IncrementalLowering.EnabledOverride;
                if (incremental == null)
                    IncrementalLowering.EnabledOverride = false;
                bool log = IncrementalLowering.LogEnabled;
                IncrementalLowering.LogEnabled = false;
                try
                {
                    return CompileInternal(defines, sources);
                }
                finally
                {
                    IncrementalLowering.EnabledOverride = incremental;
                    IncrementalLowering.LogEnabled = log;
                    InterfaceLowering.DumpDir = dir;
                    InterfaceLowering.DumpEnabled = dump;
                    UdonSharpPlusSettings.NoticeOverride = notices;
                    UdonSharpPlusSettings.JapaneseOverride = japanese;
                }
            }
        }

        private static CompileResult CompileInternal(string[] defines, TestSource[] sources)
        {
            var result = new CompileResult();

            Type contextType = EditorType("UdonSharp.Compiler.CompilationContext");
            Type bindingType = EditorType("UdonSharp.Compiler.ModuleBinding");
            Type compilerType = EditorType("UdonSharp.Compiler.UdonSharpCompilerV1");
            Type udonInterfaceType = EditorType("UdonSharp.Compiler.Udon.CompilerUdonInterface");
            Type optionsType = EditorType("UdonSharp.Compiler.UdonSharpCompileOptions");
            Type assemblyModuleType = EditorType("UdonSharp.Compiler.Assembly.AssemblyModule");
            Type emitContextType = EditorType("UdonSharp.Compiler.Emit.EmitContext");
            Type typeSymbolType = EditorType("UdonSharp.Compiler.Symbols.TypeSymbol");
            Type phaseType = contextType.GetNestedType("CompilePhase", All) ?? throw new MissingMemberException(contextType.FullName, "CompilePhase");

            FieldInfo treeField = Field(bindingType, "tree");
            FieldInfo sourceTextField = Field(bindingType, "sourceText");
            FieldInfo filePathField = Field(bindingType, "filePath");
            FieldInfo semanticModelField = Field(bindingType, "semanticModel");
            FieldInfo assemblyModuleField = Field(bindingType, "assemblyModule");
            PropertyInfo phaseProperty = Property(contextType, "CurrentPhase");

            // ---- Setup ---------------------------------------------------------
            object options = Activator.CreateInstance(optionsType);
            Property(optionsType, "CurrentBuildTarget").SetValue(options, BuildTargetOverride ?? EditorUserBuildSettings.activeBuildTarget);
            object context = Activator.CreateInstance(contextType, All, null, new[] { options }, null);

            Method(udonInterfaceType, "AssemblyCacheInit").Invoke(null, null);
            Method(udonInterfaceType, "CacheInit").Invoke(null, null);
            phaseProperty.SetValue(context, Enum.Parse(phaseType, "Setup"));

            // LoadSyntaxTreesAndCreateModules と同じ解析オプション
            CSharpParseOptions parseOptions = CSharpParseOptions.Default
                .WithDocumentationMode(DocumentationMode.None)
                .WithPreprocessorSymbols(defines)
                .WithLanguageVersion(LanguageVersion.CSharp9);

            // テストのソースのあとに、U# 自身のライブラリのソースを足す（本物の U# と同じ。#78）
            var files = sources.Select(s => (Path: PathOf(s.FileName), s.Text, s.Defines))
                .Concat(LibrarySources().Select(l => (l.Path, l.Text, Defines: (string[])null))).ToArray();
            Array bindings = Array.CreateInstance(bindingType, files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                object binding = Activator.CreateInstance(bindingType);
                // U# と同じくパスなしでパースする（ファイル名は binding.filePath にだけ持つ）。シンボルはアセンブリごと（#272）
                CSharpParseOptions fileOptions = files[i].Defines == null ? parseOptions
                    : parseOptions.WithPreprocessorSymbols(defines.Concat(files[i].Defines).Distinct());
                treeField.SetValue(binding, CSharpSyntaxTree.ParseText(files[i].Text, fileOptions));
                filePathField.SetValue(binding, files[i].Path);
                sourceTextField.SetValue(binding, files[i].Text);
                bindings.SetValue(binding, i);
            }

            Property(contextType, "ModuleBindings").SetValue(context, bindings);

            // 書き換える前のソース（指紋の材料。本物は ProgramSkip.CaptureOriginals で控える。#234）
            var originals = files.ToDictionary(f => f.Path, f => ProgramSkip.Hash(f.Text), StringComparer.Ordinal);

            // 本パッケージの書き換え（通常は LoadSyntaxTreesAndCreateModules の Postfix で行われる）
            // コンパイル時の注意（#118）は、コンソールに出さずに Logs に入れる（テストの仮のファイルなので、コンソールのリンクは開けない）
            Notices.Output = text => result.Logs.Add("Log: " + text);
            try
            {
                CaptureLogs(result.Logs, () => InterfaceLowering.Process(bindings, treeField, sourceTextField, context));
            }
            finally
            {
                Notices.Output = null;
            }

            // U# と同じく、ここでエラーがあれば止める（UdonSharpCompilerV1.Compile）
            if ((int)Property(contextType, "ErrorCount").GetValue(context) > 0)
                return Finish(result, context, contextType);

            var trees = bindings.Cast<object>().Select(b => (SyntaxTree)treeField.GetValue(b)).ToList();

            // ---- Roslyn compile --------------------------------------------------
            phaseProperty.SetValue(context, Enum.Parse(phaseType, "RoslynCompile"));
            var compilation = CSharpCompilation.Create(
                $"UdonSharpPlusTestAssembly{_assemblyCounter++}_{Guid.NewGuid():N}",
                trees,
                (IEnumerable<MetadataReference>)Method(contextType, "GetMetadataReferences").Invoke(null, null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            byte[] image;
            using (var stream = new MemoryStream())
            {
                var emit = compilation.Emit(stream);
                if (!emit.Success)
                {
                    result.Diagnostics.AddRange(emit.Diagnostics
                        .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                        .Select(d => Format("Error", d.Location, $"error {d.Id}: {d.GetMessage()}", context, contextType)));
                    return Finish(result, context, contextType);
                }
                image = stream.ToArray();
            }

            Assembly built = Assembly.Load(image);

            FieldInfo assembliesField = Field(udonInterfaceType, "_udonSharpAssemblies");
            var savedAssemblies = (ImmutableArray<Assembly>)assembliesField.GetValue(null);
            assembliesField.SetValue(null, savedAssemblies.Add(built));
            try
            {
                Property(contextType, "RoslynCompilation").SetValue(context, compilation);
                foreach (object binding in bindings)
                    semanticModelField.SetValue(binding, compilation.GetSemanticModel((SyntaxTree)treeField.GetValue(binding)));

                // ---- ルートの UdonSharpBehaviour（ファイル名と同じ名前の具象クラス）----------
                Type tupleType = typeof(ValueTuple<,>).MakeGenericType(typeof(INamedTypeSymbol), bindingType);
                var roots = new List<(INamedTypeSymbol Type, object Binding)>();
                foreach (object binding in bindings)
                {
                    var tree = (SyntaxTree)treeField.GetValue(binding);
                    SemanticModel model = compilation.GetSemanticModel(tree);
                    string expectedName = Path.GetFileNameWithoutExtension((string)filePathField.GetValue(binding));

                    INamedTypeSymbol root = tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                        .Select(c => model.GetDeclaredSymbol(c))
                        .FirstOrDefault(s => s != null && !s.IsAbstract && !s.IsGenericType && s.Name == expectedName && InterfaceLowering.IsUdonSharpBehaviour(s));
                    if (root != null)
                        roots.Add((root, binding));
                }

                Array rootArray = Array.CreateInstance(tupleType, roots.Count);
                for (int i = 0; i < roots.Count; i++)
                    rootArray.SetValue(Activator.CreateInstance(tupleType, roots[i].Type, roots[i].Binding), i);

                Method(contextType, "BuildUdonBehaviourInheritanceLookup").Invoke(context, new object[] { roots.Select(r => r.Type).ToList() });

                // ---- Bind -------------------------------------------------------------
                phaseProperty.SetValue(context, Enum.Parse(phaseType, "Bind"));
                Method(compilerType, "BindAllPrograms").Invoke(null, new object[] { rootArray, context });

                if ((int)Property(contextType, "ErrorCount").GetValue(context) == 0)
                {
                    // 本物の U# でも、Emit の前（EmitAllPrograms の前置き）に出す
                    var fingerprints = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
                    if (ComputeFingerprints)
                    {
                        string[] fingerprintList = ProgramSkip.Fingerprints(context, roots.Select(r => r.Type).ToList(), originals);
                        for (int i = 0; i < roots.Count; i++)
                            fingerprints[roots[i].Type] = fingerprintList[i];
                    }

                    // ---- Emit ---------------------------------------------------------
                    phaseProperty.SetValue(context, Enum.Parse(phaseType, "Emit"));
                    if (ParallelEmit)
                    {
                        // U# の EmitAllPrograms と同じく、プログラムごとに並列で生成する（#113）
                        var emitted = new System.Collections.Concurrent.ConcurrentBag<ProgramResult>();
                        System.Threading.Tasks.Parallel.ForEach(roots, root =>
                        {
                            ProgramResult program = EmitProgram(context, contextType, compilerType, assemblyModuleType, emitContextType, typeSymbolType,
                                root.Type, root.Binding, assemblyModuleField);
                            if (program != null)
                            {
                                program.Fingerprint = fingerprints.TryGetValue(root.Type, out string fp) ? fp : null;
                                emitted.Add(program);
                            }
                        });
                        result.Programs.AddRange(emitted.OrderBy(p => p.TypeName, StringComparer.Ordinal));
                    }
                    else
                    {
                        foreach (var (rootType, binding) in roots)
                        {
                            ProgramResult program = EmitProgram(context, contextType, compilerType, assemblyModuleType, emitContextType, typeSymbolType,
                                rootType, binding, assemblyModuleField);
                            if (program != null)
                            {
                                program.Fingerprint = fingerprints.TryGetValue(rootType, out string fp) ? fp : null;
                                result.Programs.Add(program);
                            }
                        }
                    }

                    foreach (ProgramResult program in result.Programs)
                        RunFieldInitializers(built, program);
                }
            }
            finally
            {
                assembliesField.SetValue(null, savedAssemblies);
            }

            return Finish(result, context, contextType);
        }

        /// <summary>U# の診断を結果に加えて、並べ替える</summary>
        private static CompileResult Finish(CompileResult result, object context, Type contextType)
        {
            var diagnostics = (System.Collections.IEnumerable)Property(contextType, "Diagnostics").GetValue(context);
            foreach (object diagnostic in diagnostics)
            {
                Type t = diagnostic.GetType();
                result.Diagnostics.Add(Format(
                    t.GetProperty("Severity").GetValue(diagnostic).ToString(),
                    (Location)t.GetProperty("Location").GetValue(diagnostic),
                    (string)t.GetProperty("Message").GetValue(diagnostic),
                    context, contextType));
            }
            result.Diagnostics.Sort(StringComparer.Ordinal);

            return result;
        }

        /// <summary>EmitAllPrograms のうち、Udon プログラムの生成に関わる部分だけをなぞる</summary>
        private static ProgramResult EmitProgram(object context, Type contextType, Type compilerType, Type assemblyModuleType, Type emitContextType, Type typeSymbolType,
            INamedTypeSymbol rootType, object binding, FieldInfo assemblyModuleField)
        {
            object assemblyModule = Activator.CreateInstance(assemblyModuleType, All, null, new[] { context }, null);
            assemblyModuleField.SetValue(binding, assemblyModule);
            object emitContext = Activator.CreateInstance(emitContextType, All, null, new object[] { assemblyModule, rootType }, null);

            MethodInfo getSpecialType = Method(emitContextType, "GetTypeSymbol", typeof(SpecialType));
            MethodInfo getSystemType = Method(emitContextType, "GetTypeSymbol", typeof(Type));
            object rootTable = Property(emitContextType, "RootTable").GetValue(emitContext);
            MethodInfo createReflectionValue = Method(rootTable.GetType(), "CreateReflectionValue", typeof(string), typeSymbolType, typeof(object));
            MethodInfo getFullTypeName = Method(typeSymbolType, "GetFullTypeName", typeof(ITypeSymbol));
            MethodInfo getTypeId = Method(RuntimeAssembly.GetType("UdonSharp.Internal.UdonSharpInternalUtility", true), "GetTypeID", typeof(string));
            PropertyInfo baseTypeProperty = Property(typeSymbolType, "BaseType");
            PropertyInfo roslynSymbolProperty = typeSymbolType.GetProperty("RoslynSymbol", All | BindingFlags.DeclaredOnly)
                                                ?? Property(typeSymbolType.BaseType, "RoslynSymbol");

            string typeName = (string)getFullTypeName.Invoke(null, new object[] { rootType });
            long typeId = (long)getTypeId.Invoke(null, new object[] { typeName });

            createReflectionValue.Invoke(rootTable, new[] { UsbTypeIDHeapKey, getSpecialType.Invoke(emitContext, new object[] { SpecialType.System_Int64 }), typeId });
            createReflectionValue.Invoke(rootTable, new[] { UsbTypeNameHeapKey, getSpecialType.Invoke(emitContext, new object[] { SpecialType.System_String }), typeName });

            Type usbSystemType = RuntimeAssembly.GetType("UdonSharp.UdonSharpBehaviour", true);
            object usbType = getSystemType.Invoke(emitContext, new object[] { usbSystemType });
            object emitType = Property(emitContextType, "EmitType").GetValue(emitContext);
            bool hasInherited = (bool)Method(contextType, "HasInheritedUdonSharpBehaviours").Invoke(context, new[] { emitType });

            if (!ReferenceEquals(baseTypeProperty.GetValue(emitType), usbType) || hasInherited)
            {
                var baseTypeIds = new List<long>();
                for (object current = emitType; !ReferenceEquals(current, usbType); current = baseTypeProperty.GetValue(current))
                {
                    var symbol = (ITypeSymbol)roslynSymbolProperty.GetValue(current);
                    baseTypeIds.Add((long)getTypeId.Invoke(null, new object[] { (string)getFullTypeName.Invoke(null, new object[] { symbol }) }));
                }
                createReflectionValue.Invoke(rootTable, new[] { UsbTypeIDArrayHeapKey, getSystemType.Invoke(emitContext, new object[] { typeof(long[]) }), baseTypeIds.ToArray() });
            }

            try
            {
                Method(emitContextType, "Emit", Type.EmptyTypes).Invoke(emitContext, null);
            }
            catch (TargetInvocationException e)
            {
                // EmitAllPrograms と同様に診断として記録する（CompilerException も他の例外も）
                Exception inner = e.InnerException ?? e;
                object node = Property(emitContextType, "CurrentNode").GetValue(emitContext);
                Method(contextType, "AddDiagnostic", EditorType("UdonSharp.Compiler.DiagnosticSeverity"), typeof(Location), typeof(string))
                    .Invoke(context, new object[]
                    {
                        Enum.Parse(EditorType("UdonSharp.Compiler.DiagnosticSeverity"), "Error"),
                        (inner.GetType().GetProperty("Location")?.GetValue(inner) as Location) ?? (node as SyntaxNode)?.GetLocation(),
                        inner.Message,
                    });
                return null;
            }

            var program = new ProgramResult
            {
                TypeName = typeName,
                Uasm = (string)Method(assemblyModuleType, "BuildUasmStr").Invoke(assemblyModule, null),
            };

            // 本物の U# と同じく UASM を組み立てる（AssembleProgram の AssembleCsProgram → CompilerUdonInterface.Assemble）。
            // Udon にない型が残っていると、ここで TypeResolverException になる（#285）
            try
            {
                uint heapSize = (uint)Method(assemblyModuleType, "GetHeapSize").Invoke(assemblyModule, null);
                Method(EditorType("UdonSharp.Compiler.Udon.CompilerUdonInterface"), "Assemble", new[] { typeof(string), typeof(uint) })
                    .Invoke(null, new object[] { program.Uasm, heapSize });
            }
            catch (TargetInvocationException e)
            {
                // EmitAllPrograms と同じく、今の位置の診断にする
                Exception inner = e.InnerException ?? e;
                object node = Property(emitContextType, "CurrentNode").GetValue(emitContext);
                Method(contextType, "AddDiagnostic", EditorType("UdonSharp.Compiler.DiagnosticSeverity"), typeof(Location), typeof(string))
                    .Invoke(context, new object[]
                    {
                        Enum.Parse(EditorType("UdonSharp.Compiler.DiagnosticSeverity"), "Error"),
                        (node as SyntaxNode)?.GetLocation(),
                        $"{inner.GetType().FullName}: {inner.Message}",
                    });
                return null;
            }

            // デバッグ情報（実行時例外の位置を引くためのもの）
            object debugInfo = Property(emitContextType, "DebugInfo").GetValue(emitContext);
            if (debugInfo?.GetType().GetField("_methodDebugInfos", All)?.GetValue(debugInfo) is System.Collections.IEnumerable methods)
            {
                foreach (object method in methods)
                {
                    Type mt = method.GetType();
                    var info = new DebugMethodInfo
                    {
                        MethodName = (string)mt.GetField("methodName").GetValue(method),
                        FilePath = (string)mt.GetField("containingFilePath").GetValue(method),
                    };
                    if (mt.GetField("debugMarkers").GetValue(method) is System.Collections.IEnumerable markers)
                        foreach (object marker in markers)
                        {
                            Type kt = marker.GetType();
                            info.Positions.Add(((int)kt.GetField("startLine").GetValue(marker), (int)kt.GetField("startChar").GetValue(marker)));
                        }
                    program.DebugMethods.Add(info);
                }
            }

            // ヒープの初期値（AssembleProgram で heap に設定される値）
            object moduleRootTable = Property(assemblyModuleType, "RootTable").GetValue(assemblyModule);
            foreach (object value in (System.Collections.IEnumerable)Method(moduleRootTable.GetType(), "GetAllUniqueChildValues").Invoke(moduleRootTable, null))
            {
                Type valueType = value.GetType();
                object defaultValue = valueType.GetProperty("DefaultValue", All)?.GetValue(value);
                if (defaultValue != null)
                    program.HeapDefaults[(string)valueType.GetProperty("UniqueID", All).GetValue(value)] = FormatValue(defaultValue);
            }

            // 通信用メタデータ
            var metadata = (Array)Method(compilerType, "CollectNetworkMetadataFromAttributes").Invoke(null, new[] { context, emitContext });
            foreach (object entry in metadata)
            {
                var info = new NetworkEventInfo { Name = (string)entry.GetType().GetProperty("Name").GetValue(entry) };
                foreach (object parameter in (Array)entry.GetType().GetProperty("Parameters").GetValue(entry))
                {
                    Type pt = parameter.GetType();
                    info.Parameters.Add(((string)pt.GetProperty("Name").GetValue(parameter), pt.GetProperty("Type").GetValue(parameter).ToString()));
                }
                program.NetworkEvents.Add(info);
            }

            return program;
        }

        /// <summary>
        /// U# の AssembleProgram の後半と同じく、書き換え後の C# のクラスを作り（フィールドの初期化子が C# として走る）、フィールドの値を読む。
        /// ユーザー定義の型・ジャグ配列の値は、U# と同じく Serializer で写す（#277）
        /// </summary>
        private static void RunFieldInitializers(Assembly built, ProgramResult program)
        {
            Type type = built.GetType(program.TypeName);
            if (type == null)
                return;

            PropertyInfo warningsDisabled = Property(EditorType("UdonSharpEditor.UdonSharpEditorManager"), "ConstructorWarningsDisabled");
            Type utils = EditorType("UdonSharp.UdonSharpUtils");
            Type serializerType = EditorType("UdonSharp.Serialization.Serializer");
            MethodInfo createPooled = Method(serializerType, "CreatePooled", new[] { typeof(Type) });
            Type storageDefinition = EditorType("UdonSharp.Serialization.SimpleValueStorage`1");
            Type usb = RuntimeAssembly.GetType("UdonSharp.UdonSharpBehaviour");

            object component;
            lock (CompileLock)
            {
                warningsDisabled.SetValue(null, true);
                try
                {
                    component = Activator.CreateInstance(type);
                }
                catch (Exception e)
                {
                    program.FieldInitializerException = ((e as TargetInvocationException)?.InnerException ?? e).ToString();
                    return;
                }
                finally
                {
                    warningsDisabled.SetValue(null, false);
                }
            }

            try
            {
                for (Type t = type; t != null && t != usb; t = t.BaseType)
                {
                    foreach (FieldInfo field in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    {
                        object value = field.GetValue(component);
                        if (t == type)
                            program.FieldValues[field.Name] = value == null ? "null"
                                : value.GetType().Name + ": " + (!(value is Array) && value.GetType().GetProperty("Count") is PropertyInfo count
                                    ? "Count=" + count.GetValue(value)   // DataList・DataDictionary
                                    : FormatValue(value));
                        if (value == null)
                            continue;

                        bool jagged = (bool)Method(utils, "IsUserJaggedArray").Invoke(null, new object[] { value.GetType() });
                        bool userDefined = !jagged && (bool)Method(utils, "IsUserDefinedType").Invoke(null, new object[] { value.GetType() });
                        if (!jagged && !userDefined)
                            continue;

                        object serializer = createPooled.Invoke(null, new object[] { value.GetType() });
                        Type storageType = jagged ? typeof(object[]) : (Type)Method(serializerType, "GetUdonStorageType").Invoke(serializer, null);
                        object storage = Activator.CreateInstance(storageDefinition.MakeGenericType(storageType));
                        Method(serializerType, "WriteWeak").Invoke(serializer, new[] { storage, value });
                    }
                }
            }
            catch (Exception e)
            {
                program.FieldInitializerException = ((e as TargetInvocationException)?.InnerException ?? e).ToString();
            }
        }

        private static string FormatValue(object value)
        {
            if (value is string s)
                return "\"" + s + "\"";
            if (value is Array array)
                return "[" + string.Join(", ", array.Cast<object>().Select(v => v == null ? "null" : FormatValue(v))) + "]";
            return value.ToString();
        }

        /// <summary>
        /// U# のログと同じ書式。ファイル名は U# と同じく TranslateLocationToFileName（binding.tree との照合）で引く
        /// （tree はパスを持たないので、照合できない位置は "Unknown File" になる）
        /// </summary>
        private static string Format(string severity, Location location, string message, object context, Type contextType)
        {
            if (location == null || location == Location.None)
                return $"{severity}: {message}";
            var path = (string)Method(contextType, "TranslateLocationToFileName", typeof(Location)).Invoke(context, new object[] { location });
            var span = location.GetLineSpan();
            return $"{severity}: {path ?? "Unknown File"}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {message}";
        }

        private static void CaptureLogs(List<string> logs, Action action)
        {
            void OnLog(string message, string stackTrace, LogType type)
            {
                if (message.Contains("[UdonSharpPlus]"))
                    logs.Add($"{type}: {message}");
            }

            Application.logMessageReceived += OnLog;
            try
            {
                action();
            }
            finally
            {
                Application.logMessageReceived -= OnLog;
            }
        }
    }
}
