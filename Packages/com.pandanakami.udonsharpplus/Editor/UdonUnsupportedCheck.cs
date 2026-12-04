using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UdonSharpPlus
{
    /// <summary>
    /// UdonSharp が扱えず、UdonSharp の内部の言葉のエラー（例外・node type・TypeResolverException）になって原因が分かりにくい書き方を、
    /// 本パッケージのエラーにする（#280）。UdonSharpBehaviour と、そこから使う普通のクラスの中だけを見る（ほかの型は中身を空にしてあり、
    /// その宣言の中のエラーは NonUdonStubs.Ranges で落とす）。
    ///
    /// - UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・Plugins・パッケージ）の enum・インタフェース・デリゲートで、
    ///   Udon にない型を、変数・フィールド・引数・戻り値の型や、定数でない式に使うこと（定数として使う (int)ExtEnum.B は UdonSharp でも通る）
    /// - IEnumerable&lt;T&gt; を型に書くこと（var で受ける LINQ は、LINQ の段が書き換える）
    /// - is のパターン（is null・is not null・is int i・is &gt; 0 など）と、型だけの is・as。UdonSharp はどれも扱えない
    ///   （本パッケージが書き換える普通のクラス・インタフェースの is・as と、ほかの段がエラーにするタプル・普通のクラスのパターンは除く）
    /// </summary>
    internal static class UdonUnsupportedCheck
    {
        /// <summary>UdonSharp がコンパイルしないスクリプトのアセンブリ（dll）の置き場所。テストは、作った dll の置き場所を足す</summary>
        internal static readonly List<string> ScriptAssemblyDirectories = new List<string> { "Library/ScriptAssemblies" };

        /// <summary>
        /// あとの段のエラーと比べてから出すエラー（Udon にない IEnumerable&lt;T&gt; の型）。
        /// 同じメンバーに、あとの段の詳しいエラー（IEnumerable 型の変数・List を IEnumerable として扱う・列挙の yield など）が出れば、そちらに任せる
        /// </summary>
        internal sealed class Deferred
        {
            internal readonly List<(Location Location, string Message, string Path, int FirstLine, int LastLine)> Entries =
                new List<(Location, string, string, int, int)>();
        }

        /// <returns>あとの段のあとで <see cref="ReportDeferred"/> に渡すもの</returns>
        public static Deferred Run(IReadOnlyList<SyntaxTree> trees, Compilation compilation, InterfaceLowering.LoweringDiagnostics diagnostics)
        {
            var deferred = new Deferred();
            var offending = new Dictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
            HashSet<string> names = CandidateNames(compilation);
            foreach (SyntaxTree tree in trees)
            {
                SyntaxNode root = tree.GetRoot();
                if (!MayHave(root, names))
                    continue;
                SemanticModel model = compilation.GetSemanticModel(tree);
                var reported = new HashSet<(SyntaxNode, string)>();
                foreach (ClassDeclarationSyntax type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    if (type.Parent is ClassDeclarationSyntax)
                        continue;   // 入れ子は外側のクラスで見る
                    new Walker(model, names, offending, diagnostics, reported, deferred).Visit(type);
                }
            }
            return deferred;
        }

        /// <summary>取っておいたエラーを、同じメンバーの行にほかのエラーがなければ出す。書き換えの段は行の数を変えないので、ファイルと行で比べる</summary>
        public static void ReportDeferred(Deferred deferred, InterfaceLowering.LoweringDiagnostics diagnostics)
        {
            if (deferred == null || deferred.Entries.Count == 0)
                return;
            var others = diagnostics.Errors.Where(e => e.Location != null && e.Location.IsInSource).Select(e => e.Location.GetLineSpan()).ToList();
            foreach (var entry in deferred.Entries)
            {
                bool covered = others.Any(at => string.Equals(at.Path, entry.Path, StringComparison.OrdinalIgnoreCase)
                    && at.StartLinePosition.Line >= entry.FirstLine && at.StartLinePosition.Line <= entry.LastLine);
                if (!covered)
                    diagnostics.Error(entry.Location, entry.Message);
            }
        }

        private static bool MayHave(SyntaxNode root, HashSet<string> names)
        {
            foreach (SyntaxNode node in root.DescendantNodes())
            {
                if (node is IsPatternExpressionSyntax)
                    return true;
                if (node is BinaryExpressionSyntax b && (b.IsKind(SyntaxKind.IsExpression) || b.IsKind(SyntaxKind.AsExpression)))
                    return true;
                if (node is SimpleNameSyntax n && (n.Identifier.ValueText == "IEnumerable" || names.Contains(n.Identifier.ValueText)))
                    return true;
            }
            return false;
        }

        private sealed class Walker : CSharpSyntaxWalker
        {
            private readonly SemanticModel _model;
            private readonly HashSet<string> _names;
            private readonly Dictionary<ITypeSymbol, string> _offending;
            private readonly InterfaceLowering.LoweringDiagnostics _diagnostics;
            private readonly HashSet<(SyntaxNode, string)> _reported;
            private readonly Deferred _deferred;

            public Walker(SemanticModel model, HashSet<string> names, Dictionary<ITypeSymbol, string> offending,
                InterfaceLowering.LoweringDiagnostics diagnostics, HashSet<(SyntaxNode, string)> reported, Deferred deferred)
            {
                _model = model;
                _names = names;
                _offending = offending;
                _diagnostics = diagnostics;
                _reported = reported;
                _deferred = deferred;
            }

            // 型の一覧・属性・nameof の中は、UdonSharp が型として扱わない
            public override void VisitBaseList(BaseListSyntax node) { }
            public override void VisitAttributeList(AttributeListSyntax node) { }
            public override void VisitTypeParameterConstraintClause(TypeParameterConstraintClauseSyntax node) { }

            public override void VisitInvocationExpression(InvocationExpressionSyntax node)
            {
                if (node.Expression is IdentifierNameSyntax id && id.Identifier.ValueText == "nameof" && _model.GetSymbolInfo(node).Symbol == null)
                    return;
                base.VisitInvocationExpression(node);
            }

            public override void VisitIdentifierName(IdentifierNameSyntax node)
            {
                if (_names.Contains(node.Identifier.ValueText))
                    CheckName(node);
                base.VisitIdentifierName(node);
            }

            public override void VisitGenericName(GenericNameSyntax node)
            {
                if (node.Identifier.ValueText == "IEnumerable" || _names.Contains(node.Identifier.ValueText))
                    CheckName(node);
                base.VisitGenericName(node);
            }

            private void CheckName(SimpleNameSyntax node)
            {
                if (!(_model.GetSymbolInfo(node).Symbol is INamedTypeSymbol type))
                    return;

                if (IsEnumerable(type))
                {
                    // Udon にある IEnumerable<T>（IEnumerable<string>・IEnumerable<Toggle> など）は通る。
                    // 同じメンバーに、あとの段のエラー（IEnumerable 型の変数・List を IEnumerable として扱う・列挙の yield など）が出れば、そちらに任せる
                    if (IsTypePosition(node) && !IsUdonGenericType(type))
                        Defer(node, Loc.T(
                            $"'{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' : この IEnumerable<T> は Udon にない型なので、変数・フィールド・引数・戻り値の型には使えません。List・配列にするか、LINQ の結果は var で受けてください",
                            $"'{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' : This IEnumerable<T> is not a type in Udon, so it cannot be the type of a variable, field, parameter or return value. Use a List or an array, or receive the result of LINQ with var"));
                    return;
                }

                string kind = OffendingKind(type);
                if (kind == null)
                    return;
                SyntaxNode at;
                if (IsTypePosition(node))
                {
                    // 定数の式の中のキャスト・default（(int)(ExtEnum)1 など）は、UdonSharp が値にするので通る
                    ExpressionSyntax outer = node.Ancestors().OfType<ExpressionSyntax>().FirstOrDefault(e => !(e is TypeSyntax));
                    if (outer != null && (outer is CastExpressionSyntax || outer is DefaultExpressionSyntax) && IsHarmlessConstant(outer))
                        return;
                    if (IsConstDeclaration(node))
                        return;
                    at = node;
                }
                else if (Climb(node).Parent is MemberAccessExpressionSyntax access && access.Expression == Climb(node))
                {
                    // ExtEnum.B：定数のまま int などにするなら通る。enum の値のまま使う・メソッドを呼ぶと、Udon にない型になる
                    if (IsHarmlessConstant(access))
                        return;
                    at = access;
                }
                else
                    return;

                string name = type.Name;
                Report(at, perMember: true, message: kind == "enum"
                    ? Loc.T($"'{name}' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で、Udon にない型なので、UdonSharpBehaviour では値・変数の型に使えません。自分の型なら、U# Assembly Definition を付けた asmdef か Assembly-CSharp に置いてください。値は (int){name}.X のように、定数のまま int にすれば使えます",
                        $"'{name}' is an enum in an assembly UdonSharp does not compile (an asmdef without a U# Assembly Definition, a plugin or a package) and not a type in Udon, so an UdonSharpBehaviour cannot use it as a value or the type of a variable. If it is your type, put it in an asmdef with a U# Assembly Definition or in Assembly-CSharp. Its values can be used as constants turned into int, like (int){name}.X")
                    : Loc.T($"'{name}' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の{kind}で、Udon にない型なので、UdonSharpBehaviour では使えません。自分の型なら、U# Assembly Definition を付けた asmdef か Assembly-CSharp に置いてください",
                        $"'{name}' is {(kind == "インタフェース" ? "an interface" : "a delegate type")} in an assembly UdonSharp does not compile (an asmdef without a U# Assembly Definition, a plugin or a package) and not a type in Udon, so an UdonSharpBehaviour cannot use it. If it is your type, put it in an asmdef with a U# Assembly Definition or in Assembly-CSharp"));
            }

            public override void VisitIsPatternExpression(IsPatternExpressionSyntax node)
            {
                // タプル（TupleLowering）・普通のクラスの型（ClassLowering）のパターンは、ほかの段がエラーにする
                ITypeSymbol subject = _model.GetTypeInfo(node.Expression).Type;
                if (!(node.Expression is TupleExpressionSyntax) && !(subject != null && subject.IsTupleType) && !PatternHasCheckedType(node.Pattern))
                    Report(node, perMember: false, message: Loc.T(
                        "is のパターン（is null・is not null・is int i・is > 0 and < 10 など）は、UdonSharp で未対応です。== null・!= null・比較の式（&&・||）で書いてください",
                        "Patterns with is (is null, is not null, is int i, is > 0 and < 10 and so on) are not supported by UdonSharp. Write them with == null, != null and comparisons (&&, ||)"));
                base.VisitIsPatternExpression(node);
            }

            public override void VisitBinaryExpression(BinaryExpressionSyntax node)
            {
                if ((node.IsKind(SyntaxKind.IsExpression) || node.IsKind(SyntaxKind.AsExpression)) && !IsLoweredType(_model.GetTypeInfo(node.Right).Type))
                {
                    string op = node.IsKind(SyntaxKind.IsExpression) ? "is" : "as";
                    Report(node, perMember: false, message: Loc.T(
                        $"{op} は、普通のクラス・インタフェースの型にだけ使えます（UdonSharp は is・as に未対応です）。UnityEngine の型なら GetComponent・キャスト、値の型なら GetType() で書いてください",
                        $"{op} can only be used with a plain class or an interface type (UdonSharp does not support is / as). For UnityEngine types use GetComponent or a cast, and for other types use GetType()"));
                }
                base.VisitBinaryExpression(node);
            }

            /// <summary>普通のクラス（ClassLowering）・デリゲート（DelegateLowering）の型パターンは、その段がエラーにする</summary>
            private bool PatternHasCheckedType(PatternSyntax pattern) =>
                pattern.DescendantNodesAndSelf().OfType<TypeSyntax>().Any(t =>
                    _model.GetTypeInfo(t).Type is ITypeSymbol type && (type.TypeKind == TypeKind.Error || type.TypeKind != TypeKind.Interface && IsLoweredType(type)));

            /// <summary>本パッケージが書き換える型（ソースの普通のクラス・インタフェース・デリゲート。is・as はそれぞれの段が書き換えるかエラーにする）</summary>
            private static bool IsLoweredType(ITypeSymbol type)
            {
                if (type == null || type.TypeKind == TypeKind.Error)
                    return true;   // 分からないものは、ほかのエラーに任せる
                if (!type.Locations.Any(l => l.IsInSource))
                    return false;
                if (type.TypeKind == TypeKind.Interface || type.TypeKind == TypeKind.Delegate)
                    return true;
                if (type.TypeKind != TypeKind.Class)
                    return false;
                for (ITypeSymbol t = type; t != null; t = t.BaseType)
                    if (t.ToDisplayString() == "UnityEngine.Object")
                        return false;
                return true;
            }

            private bool IsHarmlessConstant(ExpressionSyntax expression)
            {
                if (!_model.GetConstantValue(expression).HasValue)
                    return false;
                // 定数の式のいちばん外（キャスト・括弧・演算でつながる間）
                ExpressionSyntax top = expression;
                while (top.Parent is ExpressionSyntax parent && !(parent is InvocationExpressionSyntax) && !(parent is MemberAccessExpressionSyntax)
                       && _model.GetConstantValue(parent).HasValue)
                    top = parent;
                if (top.Parent is MemberAccessExpressionSyntax receiver && receiver.Expression == top)
                    return false;   // ExtEnum.B.ToString() など、値のメソッド
                if (IsConstantContext(top))
                    return true;
                ITypeSymbol type = _model.GetTypeInfo(top).Type;
                return type == null || OffendingKind(type) == null;
            }

            /// <summary>case のラベル・既定値の引数・const の初期化子など、値が定数として埋め込まれる場所</summary>
            private static bool IsConstantContext(SyntaxNode node) =>
                node.Parent is CaseSwitchLabelSyntax || node.Parent is ConstantPatternSyntax || node.Parent is AttributeArgumentSyntax
                || node.Parent is EqualsValueClauseSyntax eq && (eq.Parent is ParameterSyntax || IsConstDeclaration(eq));

            private static bool IsConstDeclaration(SyntaxNode node)
            {
                foreach (SyntaxNode a in node.Ancestors())
                {
                    if (a is LocalDeclarationStatementSyntax local)
                        return local.IsConst;
                    if (a is FieldDeclarationSyntax field)
                        return field.Modifiers.Any(SyntaxKind.ConstKeyword);
                    if (a is StatementSyntax || a is MemberDeclarationSyntax)
                        return false;
                }
                return false;
            }

            /// <summary>名前が、式（ExtEnum.B の ExtEnum など）ではなく型として書かれているか</summary>
            private static bool IsTypePosition(SimpleNameSyntax node)
            {
                SyntaxNode n = Climb(node);
                return !(n.Parent is MemberAccessExpressionSyntax access && access.Expression == n);
            }

            /// <summary>名前空間・外側の型で修飾した名前（ExtLib.ExtEnum）の全体</summary>
            private static SyntaxNode Climb(SimpleNameSyntax node)
            {
                SyntaxNode n = node;
                while (n.Parent is QualifiedNameSyntax q && q.Right == n || n.Parent is AliasQualifiedNameSyntax aq && aq.Name == n
                       || n.Parent is MemberAccessExpressionSyntax m && m.Name == n)
                    n = n.Parent;
                return n;
            }

            private string OffendingKind(ITypeSymbol type)
            {
                while (type is IArrayTypeSymbol array)
                    type = array.ElementType;
                if (!(type is INamedTypeSymbol named))
                    return null;
                if (named.IsGenericType)
                    foreach (ITypeSymbol argument in named.TypeArguments)
                        if (OffendingKind(argument) != null)
                            return OffendingKind(argument);
                if (!_offending.TryGetValue(named.OriginalDefinition, out string kind))
                    _offending[named.OriginalDefinition] = kind = Classify(named.OriginalDefinition);
                return kind;
            }

            /// <summary>文ごとに 1 つ、あとの段のあとで出すエラーにする（<see cref="ReportDeferred"/>）</summary>
            private void Defer(SyntaxNode node, string message)
            {
                SyntaxNode scope = node.AncestorsAndSelf().FirstOrDefault(a => a is StatementSyntax || a is MemberDeclarationSyntax) ?? node;
                if (!_reported.Add((scope, message)))
                    return;
                SyntaxNode member = node.AncestorsAndSelf().FirstOrDefault(a => a is MemberDeclarationSyntax && !(a is BaseTypeDeclarationSyntax)) ?? scope;
                FileLinePositionSpan span = member.GetLocation().GetLineSpan();
                _deferred.Entries.Add((node.GetLocation(), message, span.Path, span.StartLinePosition.Line, span.EndLinePosition.Line));
            }

            /// <param name="perMember">true なら、同じメンバー（メソッドなど）の同じ文言は 1 つだけ（同じ型の使う所ごとに並べない）。false なら文ごとに 1 つ</param>
            private void Report(SyntaxNode node, bool perMember, string message)
            {
                SyntaxNode scope = perMember
                    ? node.AncestorsAndSelf().FirstOrDefault(a => a is MemberDeclarationSyntax && !(a is BaseTypeDeclarationSyntax)) ?? node
                    : node.AncestorsAndSelf().FirstOrDefault(a => a is StatementSyntax || a is MemberDeclarationSyntax) ?? node;
                if (!_reported.Add((scope, message)))
                    return;
                _diagnostics.Error(node.GetLocation(), message);
            }
        }

        private static bool IsEnumerable(INamedTypeSymbol type) =>
            type.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>";

        /// <summary>UdonSharp がコンパイルしないスクリプトのアセンブリの、Udon にない enum・インタフェース・デリゲートなら、その種類（でなければ null）</summary>
        private static string Classify(INamedTypeSymbol type)
        {
            string kind = type.TypeKind == TypeKind.Enum ? "enum" : type.TypeKind == TypeKind.Interface ? "インタフェース" : type.TypeKind == TypeKind.Delegate ? "デリゲート型" : null;
            if (kind == null || type.Locations.Any(l => l.IsInSource))
                return null;
            string ns = type.ContainingNamespace?.ToDisplayString() ?? "";
            if (ns == "Cysharp" || ns.StartsWith("Cysharp.", StringComparison.Ordinal))
                return null;   // UniTask は async の段が書き換える
            if (!IsScriptAssembly(type.ContainingAssembly))
                return null;
            return IsUdonType(type) ? null : kind;
        }

        // ---- アセンブリ・Udon の型 ----

        private static readonly Dictionary<string, bool> ScriptAssemblyCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static Compilation _currentCompilation;

        private static bool IsScriptAssembly(IAssemblySymbol assembly)
        {
            if (assembly == null || _currentCompilation == null)
                return false;
            var reference = _currentCompilation.GetMetadataReference(assembly) as PortableExecutableReference;
            string path = reference?.FilePath?.Replace('\\', '/');
            if (string.IsNullOrEmpty(path))
                return false;
            lock (ScriptAssemblyCache)
            {
                if (ScriptAssemblyCache.TryGetValue(path, out bool cached))
                    return cached;
                string directory = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                bool result = ScriptAssemblyDirectories.Any(d =>
                {
                    string full = System.IO.Path.GetFullPath(d).Replace('\\', '/').TrimEnd('/');
                    return string.Equals(directory.TrimEnd('/'), full, StringComparison.OrdinalIgnoreCase);
                });
                ScriptAssemblyCache[path] = result;
                return result;
            }
        }

        /// <summary>
        /// 名前で探すための、候補の型の名前（UdonSharp がコンパイルしないスクリプトのアセンブリの enum・インタフェース・デリゲート）。
        /// 名前が候補にないファイル・名前は、意味の解析をしない
        /// </summary>
        private static HashSet<string> CandidateNames(Compilation compilation)
        {
            _currentCompilation = compilation;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (MetadataReference reference in compilation.References)
            {
                if (!(compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly) || !IsScriptAssembly(assembly))
                    continue;
                if (!NamesByAssembly.TryGetValue(((PortableExecutableReference)reference).FilePath, out var cached) || cached.Stamp != Stamp(reference))
                {
                    var found = new HashSet<string>(StringComparer.Ordinal);
                    Collect(assembly.GlobalNamespace, found);
                    NamesByAssembly[((PortableExecutableReference)reference).FilePath] = cached = (Stamp(reference), found);
                }
                names.UnionWith(cached.Names);
            }
            return names;
        }

        private static readonly Dictionary<string, (DateTime Stamp, HashSet<string> Names)> NamesByAssembly =
            new Dictionary<string, (DateTime, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);

        private static DateTime Stamp(MetadataReference reference)
        {
            try
            {
                return System.IO.File.GetLastWriteTimeUtc(((PortableExecutableReference)reference).FilePath);
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        private static void Collect(INamespaceOrTypeSymbol container, HashSet<string> names)
        {
            foreach (ISymbol member in container.GetMembers())
            {
                if (member is INamespaceSymbol ns)
                    Collect(ns, names);
                else if (member is INamedTypeSymbol type && type.DeclaredAccessibility == Accessibility.Public)
                {
                    if (type.TypeKind == TypeKind.Enum || type.TypeKind == TypeKind.Interface || type.TypeKind == TypeKind.Delegate)
                        names.Add(type.Name);
                    Collect(type, names);
                }
            }
        }

        private static MethodInfo _udonTypeName;
        private static Func<string, Type> _resolve;
        private static bool _udonLookupFailed;

        /// <summary>UdonSharp の型名と、Udon の型の解決を、リフレクションで用意する。用意できなければ false</summary>
        private static bool EnsureUdonLookup()
        {
            if (_udonLookupFailed)
                return false;
            if (_resolve != null)
                return true;
            Assembly usEditor = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "UdonSharp.Editor");
            _udonTypeName = usEditor?.GetType("UdonSharp.Compiler.Udon.CompilerUdonInterface")
                ?.GetMethod("GetUdonTypeName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(Type) }, null);
            Assembly udonEditor = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "VRC.Udon.Editor");
            Type manager = udonEditor?.GetType("VRC.Udon.Editor.UdonEditorManager");
            object instance = manager?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            MethodInfo getType = manager?.GetMethod("GetTypeFromTypeString", new[] { typeof(string) });
            if (_udonTypeName == null || instance == null || getType == null)
            {
                _udonLookupFailed = true;
                return false;
            }
            _resolve = name => (Type)getType.Invoke(instance, new object[] { name });
            return true;
        }

        /// <summary>Udon が型を解決できるか（UdonSharp と同じ型名で、Udon に聞く）。調べられなければ true（これまでどおり UdonSharp に任せる）</summary>
        private static bool IsUdonType(INamedTypeSymbol type)
        {
            try
            {
                if (!EnsureUdonLookup())
                    return true;
                Assembly loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == type.ContainingAssembly.Name);
                Type system = loaded?.GetType(MetadataName(type));
                if (system == null)
                    return false;   // 読み込まれていない型は、Udon にもない
                var udonName = (string)_udonTypeName.Invoke(null, new object[] { system });
                return _resolve(udonName) != null;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// 型引数を入れたジェネリックの型（IEnumerable&lt;int&gt; など）が Udon にあるか。
        /// 型引数に自分の型（UdonSharpBehaviour など）があるなど、System.Type にできないものは true（これまでどおり UdonSharp に任せる）
        /// </summary>
        private static bool IsUdonGenericType(INamedTypeSymbol type)
        {
            try
            {
                if (!EnsureUdonLookup())
                    return true;
                Type system = ToSystemType(type);
                if (system == null)
                    return true;
                var udonName = (string)_udonTypeName.Invoke(null, new object[] { system });
                return _resolve(udonName) != null;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static Type ToSystemType(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    Type element = ToSystemType(array.ElementType);
                    return element == null ? null : array.Rank == 1 ? element.MakeArrayType() : element.MakeArrayType(array.Rank);
                case INamedTypeSymbol named:
                    if (named.Locations.Any(l => l.IsInSource))
                        return null;
                    INamedTypeSymbol definition = named.OriginalDefinition;
                    string name = MetadataName(definition);
                    Type open = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == definition.ContainingAssembly?.Name)?.GetType(name);
                    if (open == null)
                    {
                        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                        {
                            open = assembly.GetType(name);
                            if (open != null)
                                break;
                        }
                    }
                    if (open == null || !named.IsGenericType)
                        return open;
                    var arguments = new List<Type>();
                    var chain = new List<INamedTypeSymbol>();
                    for (INamedTypeSymbol t = named; t != null; t = t.ContainingType)
                        chain.Insert(0, t);
                    foreach (INamedTypeSymbol t in chain)
                    {
                        foreach (ITypeSymbol argument in t.TypeArguments)
                        {
                            Type a = ToSystemType(argument);
                            if (a == null)
                                return null;
                            arguments.Add(a);
                        }
                    }
                    return open.MakeGenericType(arguments.ToArray());
                default:
                    return null;
            }
        }

        private static string MetadataName(INamedTypeSymbol type)
        {
            string name = type.MetadataName;
            for (INamedTypeSymbol outer = type.ContainingType; outer != null; outer = outer.ContainingType)
                name = outer.MetadataName + "+" + name;
            string ns = type.ContainingNamespace == null || type.ContainingNamespace.IsGlobalNamespace ? "" : type.ContainingNamespace.ToDisplayString() + ".";
            return ns + name;
        }
    }
}
