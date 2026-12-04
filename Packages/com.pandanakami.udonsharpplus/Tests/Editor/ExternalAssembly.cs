using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// U# Assembly Definition を付けていない asmdef（と Plugins の Assembly-CSharp-firstpass）の代わり（#272）。
    ///
    /// UdonSharp は、Assembly-CSharp と U# の asmdef のソースだけを 1 つのコンパイルにまとめ、ほかのアセンブリは、読み込まれた dll として参照する
    /// （CompilationContext.GetMetadataReferences）。その型の System.Type は、dll のファイル名で読み込まれたアセンブリを引いて探し
    /// （ExternResolverExtensions）、外部のアセンブリの組（CompilerUdonInterface.ExternAssemblySet）で外部の型と見分ける。
    /// ソースを dll にして読み込み、この 3 か所に Dispose まで足す。読み込んだアセンブリは外せないので、名前は毎回変える
    /// </summary>
    internal sealed class ExternalAssembly : IDisposable
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static int _counter;

        private readonly List<MetadataReference> _references;
        private readonly MetadataReference _reference;
        private readonly HashSet<Assembly> _externSet;
        private readonly Dictionary<string, Assembly> _lookup;
        private readonly string _fileName;
        private readonly string _directory;

        public readonly Assembly Assembly;

        public ExternalAssembly(string source)
        {
            Assembly editor = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "UdonSharp.Editor");
            Type context = Type("UdonSharp.Compiler.CompilationContext");
            Type udonInterface = Type("UdonSharp.Compiler.Udon.CompilerUdonInterface");
            Type resolver = Type("UdonSharp.Compiler.Binder.ExternResolverExtensions");

            Type Type(string name) => editor.GetType(name) ?? throw new MissingMemberException($"type '{name}' not found. UdonSharp internals may have changed.");
            MethodInfo Method(Type t, string name) => t.GetMethod(name, All) ?? throw new MissingMemberException(t.FullName, name);

            Method(context, "GetMetadataReferences").Invoke(null, null);
            _references = (List<MetadataReference>)(context.GetField("_metadataReferences", All) ?? throw new MissingMemberException(context.FullName, "_metadataReferences")).GetValue(null);

            string name = $"UdonSharpPlusTestExternal{_counter++}_{Guid.NewGuid():N}";
            string dir = Path.GetFullPath(Path.Combine("Temp", "UdonSharpPlusTests", "External"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name + ".dll");
            CSharpCompilation compilation = CSharpCompilation.Create(name,
                new[] { CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp9)) },
                _references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using (FileStream stream = File.Create(path))
            {
                var emit = compilation.Emit(stream);
                if (!emit.Success)
                    throw new InvalidOperationException("external assembly does not compile:\n" +
                        string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            }
            Assembly = Assembly.LoadFrom(path);
            _fileName = name + ".dll";

            _reference = MetadataReference.CreateFromFile(path);
            _references.Add(_reference);

            Method(udonInterface, "AssemblyCacheInit").Invoke(null, null);
            _externSet = (HashSet<Assembly>)(udonInterface.GetProperty("ExternAssemblySet", All) ?? throw new MissingMemberException(udonInterface.FullName, "ExternAssemblySet")).GetValue(null);
            _externSet.Add(Assembly);

            Method(resolver, "GetAssemblyFromMetadata").Invoke(null, new object[] { null });   // 引く表を作らせる
            _lookup = (Dictionary<string, Assembly>)(resolver.GetField("_assemblyNameLookup", All) ?? throw new MissingMemberException(resolver.FullName, "_assemblyNameLookup")).GetValue(null);
            _lookup[_fileName] = Assembly;

            // 本パッケージの検査（#280）が、UdonSharp がコンパイルしないスクリプトのアセンブリ（Library/ScriptAssemblies）と同じに扱う
            _directory = dir;
            UdonUnsupportedCheck.ScriptAssemblyDirectories.Add(_directory);
        }

        public void Dispose()
        {
            _references.Remove(_reference);
            _externSet.Remove(Assembly);
            _lookup.Remove(_fileName);
            UdonUnsupportedCheck.ScriptAssemblyDirectories.Remove(_directory);
        }
    }
}
