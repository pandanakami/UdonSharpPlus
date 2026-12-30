using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UdonSharpPlus
{
    /// <summary>
    /// UdonSharpBehaviour 以外のユーザー定義クラス（汎用クラス）を、UdonSharp が扱える形へ書き換える（Redmine #49）。
    ///
    ///   インスタンス   : object[]。0 番目に型タグ（型の完全名）、1 番目に型番号（int。インタフェースの呼び出しの振り分けに使う。#65）、
    ///                    2 番目以降にフィールド（自動実装プロパティを含む）
    ///   クラスの配列   : Bullet[] → object[][]
    ///   new Bullet(a)  → __cls_Ns_Bullet__ctor__T(a)
    ///   b.Move(d)      → __cls_Ns_Bullet__Move__T(b, d)
    ///   b.damage       → ((int)(b)[3])、 b.damage = v → (b)[3] = (int)(v)
    ///   b is Bullet    → __cls_Ns_Bullet__is((object)(b))
    ///
    /// コンストラクタ・メソッド・プロパティのアクセサーは、使う UdonSharpBehaviour ごとに private static メソッドとして
    /// コピーを生成する（クラス末尾の '}' と同じ行に置き、行番号をずらさない）。
    /// 状態はすべて object[] の中にあり、どのプログラムも同じソースから同じ並びを作るので、
    /// インスタンスを別の Behaviour に渡しても、渡した先のコピーで扱える。
    ///
    /// 検査（継承・static フィールドなどのエラー）は、UdonSharpBehaviour から実際に使われるクラスにだけ行う。
    /// （同じアセンブリにある、Udon と関係のない普通のクラスにエラーを出さないため）
    /// </summary>
    internal static class ClassLowering
    {
        internal const string InstanceType = "object[]";
        internal const string ThisName = "__this";

        /// <summary>インスタンスの 0 番目は型タグ、1 番目は型番号（#65）。フィールドはその後ろから</summary>
        private const int FirstSlot = 2;

        internal sealed class ClassInfo
        {
            public INamedTypeSymbol Symbol;
            public string Key;                 // 生成名に使う（完全名を識別子に使える文字へ）
            public string Tag;                 // 型タグ（完全名）
            public readonly List<ISymbol> SlotOrder = new List<ISymbol>();
            public readonly Dictionary<ISymbol, int> Slots = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
            public bool Validated;
            public bool Valid = true;

            public int Size => SlotOrder.Count + FirstSlot;
            public string IsHelper => $"__cls_{Key}__is";
            public string AsHelper => $"__cls_{Key}__as";
        }

        /// <summary>生成するヘルパーの使用状況（UdonSharpBehaviour ごと）</summary>
        private sealed class Sink
        {
            public readonly HashSet<ClassInfo> IsHelpers = new HashSet<ClassInfo>();
            public readonly HashSet<ClassInfo> AsHelpers = new HashSet<ClassInfo>();
            public bool NotNullHelper;   // 受け側の null の確認（受け側を 2 回評価できないとき。#104）
        }

        /// <summary>汎用クラス 1 つ分のコピー（メンバーのテキストと、その中で使うヘルパー）</summary>
        private sealed class GeneratedCopy
        {
            public List<string> Members;
            public Sink Sink;
            public bool Changed;
        }

        /// <summary>受け側が null なら止めて、そうでなければそのまま返すヘルパー（#104）</summary>
        private const string NotNullHelper = "__cls__notnull";

        /// <summary>
        /// 汎用クラス（とエラーにする構造体・外部のクラスの派生。#54, #55）がありそうか（なければコンパイルを作らずに済ませる）。
        /// 基底が UdonSharpBehaviour と書かれていないクラス（ScriptableObject の派生や、自前の基底 Behaviour の派生など）があれば調べる
        /// </summary>
        public static bool MayHaveClasses(IEnumerable<SyntaxTree> trees) =>
            trees.Any(t => t.GetRoot().DescendantNodes(n => !(n is BlockSyntax))
                .Any(n => n is StructDeclarationSyntax || n is RecordDeclarationSyntax
                          || n is ClassDeclarationSyntax c && (c.BaseList == null || c.Modifiers.Any(SyntaxKind.StaticKeyword)
                                                               || !c.BaseList.Types.Any(b => b.Type.ToString().EndsWith("UdonSharpBehaviour", StringComparison.Ordinal)))));

        /// <summary>型タグ（完全名）。ClassInfo.Tag と同じ表記</summary>
        internal static string TagOf(INamedTypeSymbol symbol) => symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

        /// <summary>書き換えた tree の一覧を返す（変わらない tree はそのまま）</summary>
        /// <param name="usedClasses">UdonSharpBehaviour から使われる汎用クラスの型タグを入れて返す</param>
        /// <param name="declarations">汎用クラスの宣言（tree の番号・宣言の最初の行・名前・型タグ。partial は宣言ごと）を入れて返す。使わないクラスの中身を空にするのに使う（#267）</param>
        public static List<SyntaxTree> Run(List<SyntaxTree> trees, InterfaceLowering.LoweringDiagnostics diagnostics,
            IEnumerable<MetadataReference> references, HashSet<string> usedClasses = null, IReadOnlyDictionary<string, int> classNumbers = null,
            List<(int User, string Tag, int Declarer)> uses = null, List<(int Tree, int Line, string Name, string Tag)> declarations = null)
        {
            var compilation = Compilations.For(trees, references);
            Prebind.Run(compilation, trees);

            var classes = CollectClasses(compilation, trees);
            if (declarations != null)
                foreach (ClassInfo c in classes.Values)
                    foreach (SyntaxReference r in c.Symbol.DeclaringSyntaxReferences)
                        if (r.GetSyntax() is ClassDeclarationSyntax d)
                            declarations.Add((trees.IndexOf(r.SyntaxTree), d.GetLocation().GetLineSpan().StartLinePosition.Line, d.Identifier.ValueText, c.Tag));
            var context = new Context(compilation, classes, diagnostics, classNumbers);

            // UdonSharpBehaviour ごとに、使う汎用クラス（推移的に）を求める
            var hosts = new Dictionary<INamedTypeSymbol, (ClassDeclarationSyntax Host, List<ClassInfo> Used)>(SymbolEqualityComparer.Default);
            // 右下の進捗バー（#256。長い段なので、ファイルの数でも進める）：使うクラスを求める回と、書き換える回の 2 回たどる
            int visited = 0;
            foreach (SyntaxTree tree in trees)
            {
                LoweringProgress.Files(visited++, trees.Count, 0, 2);
                SemanticModel model = compilation.Model(tree);
                foreach (var decl in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(decl) is INamedTypeSymbol usb) || !InterfaceLowering.IsUdonSharpBehaviour(usb))
                        continue;

                    var used = context.Closure(context.Referenced(decl, model));
                    // 変更分だけの書き換え（#243）：どのファイルが、どのファイルで宣言したクラスを使うか（partial は宣言ごと）
                    if (uses != null)
                        foreach (ClassInfo c in used)
                        {
                            SyntaxTree home = c.Symbol.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree;
                            uses.Add((trees.IndexOf(tree), c.Tag, home == null ? -1 : trees.IndexOf(home)));
                        }
                    if (hosts.TryGetValue(usb, out var existing))
                    {
                        foreach (ClassInfo c in used)
                            if (!existing.Used.Contains(c))
                                existing.Used.Add(c);
                    }
                    else
                    {
                        hosts[usb] = (decl, used);
                    }
                }
            }

            foreach (ClassInfo c in hosts.Values.SelectMany(h => h.Used))
                usedClasses?.Add(c.Tag);

            // ユーザー定義の構造体は未対応（U# も対応しておらず、使うと内部の例外になる）。使われるものだけエラーにする（#54）
            foreach (INamedTypeSymbol st in context.Structs.OrderBy(t => TagOf(t), StringComparer.Ordinal))
                diagnostics.ErrorOnUse(st.Locations.FirstOrDefault(l => l.IsInSource), Loc.T($"'{st.Name}' : ユーザー定義の構造体は未対応です", $"'{st.Name}' : User-defined structs are not supported"));

            // record も未対応（U# の内部の例外になる。#274）。普通のクラスにすれば使える
            foreach (INamedTypeSymbol rec in context.Records.OrderBy(t => TagOf(t), StringComparer.Ordinal))
                diagnostics.ErrorOnUse(rec.Locations.FirstOrDefault(l => l.IsInSource),
                    Loc.T($"'{rec.Name}' : record は未対応です。普通のクラス（class）にしてください", $"'{rec.Name}' : Records are not supported. Use a class instead"));

            // 外部のクラス（ScriptableObject・MonoBehaviour・Exception など）を継承したクラスも、U# では内部の例外になるのでエラーにする（#55）。
            // ソース上の普通のクラスを継承したものは、汎用クラスの検査（Validate）でエラーにしている
            foreach (INamedTypeSymbol cls in context.ExternalDerived.OrderBy(t => TagOf(t), StringComparer.Ordinal))
                diagnostics.ErrorOnUse(cls.Locations.FirstOrDefault(l => l.IsInSource),
                    Loc.T($"'{cls.Name}' : {cls.BaseType?.Name} を継承したクラスは、UdonSharpBehaviour の中で使えません", $"'{cls.Name}' : A class derived from {cls.BaseType?.Name} cannot be used in an UdonSharpBehaviour"));

            if (hosts.Values.All(h => h.Used.Count == 0))
                return trees;

            foreach (ClassInfo c in hosts.Values.SelectMany(h => h.Used).Distinct())
                context.Validate(c);

            var result = new List<SyntaxTree>(trees.Count);
            foreach (SyntaxTree tree in trees)
            {
                LoweringProgress.Files(visited++ - trees.Count, trees.Count, 1, 2);
                SemanticModel model = compilation.Model(tree);
                var rewriter = new Rewriter(context, model, null, null, hosts);
                SyntaxNode newRoot = rewriter.Visit(tree.GetRoot());
                result.Add(rewriter.Changed
                    ? CSharpSyntaxTree.ParseText(newRoot.ToFullString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8)
                    : tree);
            }

            return result;
        }

        /// <summary>
        /// 元のソースで、UdonSharpBehaviour から（推移的に）届く汎用クラスの型タグ（#267）。汎用クラスの段と同じ求め方。
        /// ここに入らないクラスは、書き換えの段より前に中身を空にする（段が生成するコード（デリゲートの振り分けなど）で
        /// 「使う」側に入るのを防ぐため）。
        /// インタフェースを実装するクラスも、ここに入るものだけをインタフェースの段の振り分けに入れる（#270）。
        /// インスタンスは new でしか作れず、届かないコードは Udon で動かないので、届かないクラスのインスタンスは Udon にない
        /// </summary>
        /// <param name="perTree">tree ごとの、その tree の UdonSharpBehaviour から届くクラスを入れて返す（変更分だけの書き換えで、ほかのファイルの分に使う）</param>
        internal static HashSet<string> ReachableTags(CSharpCompilation compilation, IReadOnlyList<SyntaxTree> trees, List<HashSet<string>> perTree = null)
        {
            var treeList = trees as List<SyntaxTree> ?? trees.ToList();
            var classes = CollectClasses(compilation, treeList);
            var context = new Context(compilation, classes, new InterfaceLowering.LoweringDiagnostics(), null);
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (SyntaxTree tree in treeList)
            {
                var mine = new HashSet<string>(StringComparer.Ordinal);
                SemanticModel model = compilation.Model(tree);
                foreach (var decl in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                    if (model.GetDeclaredSymbol(decl) is INamedTypeSymbol usb && InterfaceLowering.IsUdonSharpBehaviour(usb))
                        foreach (ClassInfo c in context.Closure(context.Referenced(decl, model)))
                            mine.Add(c.Tag);
                result.UnionWith(mine);
                perTree?.Add(mine);
            }
            return result;
        }

        // ------------------------------------------------------------------

        private static Dictionary<INamedTypeSymbol, ClassInfo> CollectClasses(CSharpCompilation compilation, List<SyntaxTree> trees)
        {
            var result = new Dictionary<INamedTypeSymbol, ClassInfo>(SymbolEqualityComparer.Default);

            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                foreach (var decl in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(decl) is INamedTypeSymbol symbol) || result.ContainsKey(symbol))
                        continue;
                    if (!IsPlainClass(symbol))
                        continue;

                    string fullName = TagOf(symbol);
                    result.Add(symbol, new ClassInfo
                    {
                        Symbol = symbol,
                        Key = InterfaceNaming.Sanitize(fullName),
                        Tag = fullName,
                    });
                }
            }

            return result;
        }

        /// <summary>
        /// 汎用クラスの候補か：基底をたどって、object までソース上の普通のクラスだけが続くもの。
        /// （UdonSharpBehaviour・MonoBehaviour・Attribute などの派生は対象外）
        /// </summary>
        internal static bool IsPlainClass(INamedTypeSymbol symbol) => PlainClassFact.Of(symbol);

        /// <summary>型ごとに 1 回だけ調べる（#165）</summary>
        private static readonly TypeFact PlainClassFact = new TypeFact(t => ComputeIsPlainClass((INamedTypeSymbol)t));

        /// <summary>
        /// record か（#274）。シンボルの上では普通のクラスと同じに見えるが、宣言の構文が違い（RecordDeclarationSyntax）、
        /// 書き換えの段は class の宣言だけを扱うので、普通のクラスには入れない。U# でも未対応（内部の例外になる）
        /// </summary>
        internal static bool IsRecord(INamedTypeSymbol symbol) =>
            symbol.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax);

        private static bool ComputeIsPlainClass(INamedTypeSymbol symbol)
        {
            if (symbol.TypeKind != TypeKind.Class || InterfaceLowering.IsUdonSharpBehaviour(symbol) || InterfaceLowering.IsUdonSharpLibrary(symbol)
                || IsRecord(symbol))
                return false;

            for (INamedTypeSymbol t = symbol.BaseType; t != null; t = t.BaseType)
            {
                if (t.SpecialType == SpecialType.System_Object)
                    return true;
                if (!t.Locations.Any(l => l.IsInSource))
                    return false;
            }
            return true;
        }

        /// <summary>自動実装プロパティか（{ get; set; } など本体のないアクセサーだけのもの）</summary>
        private static bool IsAutoProperty(IPropertySymbol p) =>
            p.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<PropertyDeclarationSyntax>().Any(d =>
                d.ExpressionBody == null && d.AccessorList != null
                && d.AccessorList.Accessors.All(a => a.Body == null && a.ExpressionBody == null));

        // ------------------------------------------------------------------

        /// <summary>書き換え全体で共有する情報</summary>
        private sealed class Context
        {
            public readonly CSharpCompilation Compilation;
            public readonly ReceiverNullCheck NullCheck;
            public readonly Dictionary<INamedTypeSymbol, ClassInfo> Classes;
            public readonly InterfaceLowering.LoweringDiagnostics Diagnostics;

            /// <summary>UdonSharpBehaviour（と、そこから使われる汎用クラス）が使うユーザー定義の構造体（#54）</summary>
            public readonly HashSet<INamedTypeSymbol> Structs = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            /// <summary>同じく、外部のクラスを継承したユーザー定義クラス（#55）</summary>
            public readonly HashSet<INamedTypeSymbol> ExternalDerived = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            /// <summary>同じく、record（#274）</summary>
            public readonly HashSet<INamedTypeSymbol> Records = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            /// <summary>
            /// UdonSharpBehaviour ごとの、置いた is / as / null 確認のヘルパーの名前。partial なら、宣言ごとに使うものを置くので、
            /// ほかの宣言にすでに置いたものは置かない（#130）
            /// </summary>
            public readonly Dictionary<INamedTypeSymbol, HashSet<string>> EmittedHelpers =
                new Dictionary<INamedTypeSymbol, HashSet<string>>(SymbolEqualityComparer.Default);

            /// <summary>型タグ → 型番号（インタフェースの段が振る。#65）</summary>
            private readonly IReadOnlyDictionary<string, int> _numbers;

            public Context(CSharpCompilation compilation, Dictionary<INamedTypeSymbol, ClassInfo> classes, InterfaceLowering.LoweringDiagnostics diagnostics,
                IReadOnlyDictionary<string, int> numbers)
            {
                Compilation = compilation;
                NullCheck = new ReceiverNullCheck(compilation);
                Classes = classes;
                Diagnostics = diagnostics;
                _numbers = numbers;
            }

            /// <summary>汎用クラスごとの、コピーしたメンバー（#163）</summary>
            public readonly Dictionary<ClassInfo, GeneratedCopy> Copies = new Dictionary<ClassInfo, GeneratedCopy>();

            /// <summary>型番号。インタフェースの呼び出しで振り分けないクラスは 0</summary>
            public int NumberOf(ClassInfo c) => _numbers != null && _numbers.TryGetValue(c.Tag, out int n) ? n : 0;

            public ClassInfo Target(ITypeSymbol type) =>
                type is INamedTypeSymbol named && Classes.TryGetValue(named.OriginalDefinition, out var info) ? info : null;

            /// <summary>型が汎用クラス（の配列）を含むか</summary>
            public bool InvolvesTarget(ITypeSymbol type) =>
                type is IArrayTypeSymbol array ? InvolvesTarget(array.ElementType) : Target(type) != null;

            // Referenced の結果。Closure は UdonSharpBehaviour ごとに同じクラスの宣言をたどり直すので、1 回だけ調べる（#163）。
            // 調べるときの記録（Structs・ExternalDerived）は集合への追加だけなので、2 回目を省いても結果は同じ
            private readonly Dictionary<SyntaxNode, HashSet<ClassInfo>> _referenced = new Dictionary<SyntaxNode, HashSet<ClassInfo>>();

            /// <summary>scope の中で参照している汎用クラス（入れ子の型宣言の中は見ない）</summary>
            public HashSet<ClassInfo> Referenced(SyntaxNode scope, SemanticModel model)
            {
                if (!_referenced.TryGetValue(scope, out HashSet<ClassInfo> cached))
                    _referenced[scope] = cached = FindReferenced(scope, model);
                return new HashSet<ClassInfo>(cached);
            }

            private HashSet<ClassInfo> FindReferenced(SyntaxNode scope, SemanticModel model)
            {
                var found = new HashSet<ClassInfo>();
                foreach (SyntaxNode node in scope.DescendantNodes(n => n == scope || !(n is BaseTypeDeclarationSyntax)))
                {
                    if (!(node is ExpressionSyntax || node is TypeSyntax))
                        continue;
                    // リテラルと組込みの型（int・string など）は、ソースのクラス・構造体にならない
                    if (node is LiteralExpressionSyntax || node is PredefinedTypeSyntax)
                        continue;

                    ISymbol named = null;
                    if (NeedsSymbol(node))
                    {
                        SymbolInfo info = model.SymbolInfoOf(node);
                        named = info.Symbol;
                        foreach (ISymbol symbol in info.Symbol != null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray())
                            AddFromSymbol(symbol, found);
                    }

                    // 型・名前空間を指す名前の型は、名前が指すものと同じ（AddFromSymbol で見た）
                    if (node is ExpressionSyntax && !(named is ITypeSymbol || named is INamespaceSymbol))
                        AddFromType(model.GetTypeInfo(node).Type, found);
                }
                return found;
            }

            /// <summary>
            /// GetSymbolInfo を問い合わせる式（#165）。名前・添字（基底のインデクサー）・演算子・キャスト・ラムダ（ラムダのメソッドの、外側の型）だけ。
            /// ほかの式が指すものは、子の名前が指すもの（a.b の b、f(x) の f、new C() の C、(x) の x）か、式の型
            /// （コンストラクタ・デリゲートの Invoke の型）と同じなので、そちらで見る
            /// </summary>
            private static bool NeedsSymbol(SyntaxNode node) =>
                node is SimpleNameSyntax || node is ElementAccessExpressionSyntax || node is ElementBindingExpressionSyntax
                || node is BinaryExpressionSyntax || node is PrefixUnaryExpressionSyntax || node is PostfixUnaryExpressionSyntax
                || node is AssignmentExpressionSyntax || node is CastExpressionSyntax || node is AnonymousFunctionExpressionSyntax;

            private void AddFromSymbol(ISymbol symbol, HashSet<ClassInfo> found)
            {
                switch (symbol)
                {
                    case ITypeSymbol type:
                        AddFromType(type, found);
                        break;
                    case IMethodSymbol method:
                        AddFromType(method.ContainingType, found);
                        if (method.ReducedFrom != null)
                            AddFromType(method.ReducedFrom.ContainingType, found);
                        break;
                    case IFieldSymbol _:
                    case IPropertySymbol _:
                        AddFromType(symbol.ContainingType, found);
                        break;
                }
            }

            private void AddFromType(ITypeSymbol type, HashSet<ClassInfo> found)
            {
                while (type is IArrayTypeSymbol array)
                    type = array.ElementType;
                AddUnsupported(type);
                ClassInfo c = Target(type);
                if (c != null)
                    found.Add(c);
            }

            /// <summary>
            /// 未対応のユーザー定義の型（構造体、外部のクラスを継承したクラス）を記録する（Point? や配列、型引数の中も見る）
            /// </summary>
            /// <summary>AddUnsupported で調べた型。記録は集合に足すだけで、同じ型なら結果も同じなので、2 回目は見ない（#165）</summary>
            private readonly HashSet<ITypeSymbol> _unsupportedSeen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

            private void AddUnsupported(ITypeSymbol type)
            {
                while (type is IArrayTypeSymbol array)
                    type = array.ElementType;
                if (!(type is INamedTypeSymbol named) || !_unsupportedSeen.Add(named))
                    return;
                // タプル（(string, int) など）は ValueTuple だが、位置にソースの中のタプルの書き方を持つので、ユーザー定義の構造体と取り違えない（#78 で発覚）
                if (named.Locations.Any(l => l.IsInSource) && !named.IsTupleType)
                {
                    if (named.TypeKind == TypeKind.Struct)
                        Structs.Add(named.OriginalDefinition);
                    else if (IsRecord(named))
                        Records.Add(named.OriginalDefinition);
                    else if (named.TypeKind == TypeKind.Class && !named.IsStatic && !IsPlainClass(named)
                             && !InterfaceLowering.IsUdonSharpBehaviour(named) && !IsAttribute(named))
                        ExternalDerived.Add(named.OriginalDefinition);
                }
                foreach (ITypeSymbol argument in named.TypeArguments)
                    AddUnsupported(argument);
            }

            /// <summary>属性（System.Attribute の派生）。属性として付けるだけなので対象外</summary>
            private static bool IsAttribute(INamedTypeSymbol type) => AttributeFact.Of(type);

            private static readonly TypeFact AttributeFact = new TypeFact(type =>
            {
                for (INamedTypeSymbol t = type.BaseType; t != null; t = t.BaseType)
                    if (t.ToDisplayString() == "System.Attribute")
                        return true;
                return false;
            });

            /// <summary>使うクラスから推移的にたどった一覧（決まった順）</summary>
            public List<ClassInfo> Closure(IEnumerable<ClassInfo> roots)
            {
                var seen = new HashSet<ClassInfo>();
                var queue = new Queue<ClassInfo>(roots);
                while (queue.Count > 0)
                {
                    ClassInfo c = queue.Dequeue();
                    if (!seen.Add(c))
                        continue;
                    foreach (SyntaxReference reference in c.Symbol.DeclaringSyntaxReferences)
                    {
                        SyntaxNode decl = reference.GetSyntax();
                        foreach (ClassInfo next in Referenced(decl, Compilation.Model(decl.SyntaxTree)))
                            if (!seen.Contains(next))
                                queue.Enqueue(next);
                    }
                }
                return seen.OrderBy(c => c.Tag, StringComparer.Ordinal).ToList();
            }

            // エラーにした入れ子の型（外側と内側の両方を検査しても、1 つの型につきエラーは 1 つにする。#77）
            private readonly HashSet<INamedTypeSymbol> _nestedReported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            private void ReportNested(INamedTypeSymbol nested)
            {
                if (!_nestedReported.Add(nested.OriginalDefinition))
                    return;
                Diagnostics.Error(nested.Locations.FirstOrDefault(), nested.TypeKind == TypeKind.Class
                    ? Loc.T($"'{nested.Name}' : 入れ子のクラスは未対応です。名前空間の直下に宣言してください", $"'{nested.Name}' : Nested classes are not supported. Declare the class directly in a namespace")
                    : Loc.T($"'{nested.ContainingType.Name}.{nested.Name}' : クラスの中の型宣言は未対応です", $"'{nested.ContainingType.Name}.{nested.Name}' : Type declarations inside a class are not supported"));
            }

            /// <summary>未対応の書き方を調べ、フィールドの並びを決める（使われるクラスだけ、1 回だけ）</summary>
            public void Validate(ClassInfo c)
            {
                if (c.Validated)
                    return;
                c.Validated = true;

                INamedTypeSymbol s = c.Symbol;
                Location at = s.Locations.FirstOrDefault();

                void Fail(Location location, string message)
                {
                    Diagnostics.Error(location ?? at, message);
                    c.Valid = false;
                }

                if (s.BaseType != null && s.BaseType.SpecialType != SpecialType.System_Object)
                    Fail(at, Loc.T($"'{s.Name}' : 普通のクラスの継承は未対応です", $"'{s.Name}' : Inheritance between plain classes is not supported"));
                if (s.IsGenericType)
                {
                    // ジェネリッククラスは GenericLowering がコピーにするので、ここに残るのは GenericLowering がエラーにしたもの
                    // （partial など）。そのエラーと重ねて「ジェネリッククラスは未対応」と出すと誤解させるので、出さない（#98）
                    if (s.DeclaringSyntaxReferences.Length > 1)
                        c.Valid = false;
                    else
                        Fail(at, Loc.T($"'{s.Name}' : ジェネリッククラスは未対応です", $"'{s.Name}' : Generic classes are not supported"));
                }
                if (s.ContainingType != null)
                {
                    ReportNested(s);
                    c.Valid = false;
                }
                if (s.IsAbstract && !s.IsStatic)
                    Fail(at, Loc.T($"'{s.Name}' : abstract クラスは未対応です", $"'{s.Name}' : Abstract classes are not supported"));

                foreach (ISymbol member in s.GetMembers())
                {
                    Location loc = member.Locations.FirstOrDefault();
                    switch (member)
                    {
                        case IFieldSymbol f when f.IsImplicitlyDeclared:
                            break;   // 自動実装プロパティのバッキングフィールド（プロパティ側で扱う）
                        case IFieldSymbol f when f.IsConst:
                            break;
                        case IFieldSymbol f when f.IsStatic:
                            Fail(loc, Loc.T($"'{s.Name}.{f.Name}' : static フィールドは非対応です（UdonSharp と同じ）", $"'{s.Name}.{f.Name}' : Static fields are not supported (same as UdonSharp)"));
                            break;
                        case IFieldSymbol f:
                            AddSlot(c, f);
                            break;

                        case IPropertySymbol p when p.IsIndexer:
                            Fail(loc, Loc.T($"'{s.Name}' : インデクサーは未対応です", $"'{s.Name}' : Indexers are not supported"));
                            break;
                        case IPropertySymbol p when p.ExplicitInterfaceImplementations.Length > 0:
                            Fail(loc, Loc.T($"'{s.Name}.{p.ExplicitInterfaceImplementations[0].Name}' : 明示的インタフェース実装は未対応です", $"'{s.Name}.{p.ExplicitInterfaceImplementations[0].Name}' : Explicit interface implementations are not supported"));
                            break;
                        case IPropertySymbol p when IsAutoProperty(p) && p.IsStatic:
                            Fail(loc, Loc.T($"'{s.Name}.{p.Name}' : static の自動実装プロパティは非対応です（static フィールドと同じ）", $"'{s.Name}.{p.Name}' : Static auto-implemented properties are not supported (same as static fields)"));
                            break;
                        case IPropertySymbol p when IsAutoProperty(p):
                            AddSlot(c, p);
                            break;
                        case IPropertySymbol _:
                            break;

                        case IMethodSymbol m when m.IsImplicitlyDeclared:
                            break;
                        case IMethodSymbol m when m.MethodKind == MethodKind.StaticConstructor:
                            Fail(loc, Loc.T($"'{s.Name}' : static コンストラクタは未対応です", $"'{s.Name}' : Static constructors are not supported"));
                            break;
                        case IMethodSymbol m when m.MethodKind == MethodKind.UserDefinedOperator || m.MethodKind == MethodKind.Conversion:
                            Fail(loc, Loc.T($"'{s.Name}' : 演算子のオーバーロードは未対応です", $"'{s.Name}' : Operator overloading is not supported"));
                            break;
                        case IMethodSymbol m when m.MethodKind == MethodKind.Destructor:
                            Fail(loc, Loc.T($"'{s.Name}' : ファイナライザーは未対応です", $"'{s.Name}' : Finalizers are not supported"));
                            break;
                        case IMethodSymbol m when m.MethodKind == MethodKind.ExplicitInterfaceImplementation:
                            Fail(loc, Loc.T($"'{s.Name}.{m.ExplicitInterfaceImplementations.FirstOrDefault()?.Name ?? m.Name}' : 明示的インタフェース実装は未対応です。public メソッドとして実装してください", $"'{s.Name}.{m.ExplicitInterfaceImplementations.FirstOrDefault()?.Name ?? m.Name}' : Explicit interface implementations are not supported. Implement it as a public method"));
                            break;
                        case IMethodSymbol m when m.IsGenericMethod:
                            Fail(loc, Loc.T($"'{s.Name}.{m.Name}' : ジェネリックメソッドは未対応です", $"'{s.Name}.{m.Name}' : Generic methods are not supported"));
                            break;
                        case IMethodSymbol m when IsPartialMethod(m):
                            // 宣言と実装が別のメソッドとしてコピーされて二重になる。宣言だけなら空のメソッドとして通ってしまう（#117）
                            Fail(loc, Loc.T($"'{s.Name}.{m.Name}' : partial メソッドは未対応です（UdonSharp も対応していません）。普通のメソッドにしてください", $"'{s.Name}.{m.Name}' : Partial methods are not supported (UdonSharp does not support them either). Use a normal method"));
                            break;
                        case IMethodSymbol m when m.IsOverride && m.Name != "ToString" && m.Name != "Equals" && m.Name != "GetHashCode":
                            Fail(loc, Loc.T($"'{s.Name}.{m.Name}' : override は未対応です", $"'{s.Name}.{m.Name}' : override is not supported"));
                            break;
                        case IMethodSymbol m when m.IsOverride:
                            Fail(loc, Loc.T($"'{s.Name}.{m.Name}' : {m.Name} の override は未対応です（インスタンスは object[] なので呼ばれません）", $"'{s.Name}.{m.Name}' : Overriding {m.Name} is not supported (instances are object[], so it would never be called)"));
                            break;
                        case IMethodSymbol _:
                            break;

                        case IEventSymbol e:
                            Fail(loc, Loc.T($"'{s.Name}.{e.Name}' : イベントは未対応です", $"'{s.Name}.{e.Name}' : Events are not supported"));
                            break;
                        case INamedTypeSymbol t:
                            ReportNested(t);
                            c.Valid = false;
                            break;
                    }
                }
            }

            /// <summary>partial メソッド（宣言だけのものも、実装のあるものも）</summary>
            private static bool IsPartialMethod(IMethodSymbol m) =>
                m.PartialDefinitionPart != null || m.PartialImplementationPart != null
                || m.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is MethodDeclarationSyntax d && d.Modifiers.Any(SyntaxKind.PartialKeyword));

            private static void AddSlot(ClassInfo c, ISymbol symbol)
            {
                c.Slots[symbol] = c.SlotOrder.Count + FirstSlot;
                c.SlotOrder.Add(symbol);
            }
        }

        // ------------------------------------------------------------------

        private sealed class Rewriter : CSharpSyntaxRewriter
        {
            private readonly Context _context;
            private readonly SemanticModel _model;
            private readonly ClassInfo _self;   // コピーを作っている汎用クラス（UdonSharpBehaviour の中では null）
            private readonly Sink _sink;
            private readonly Dictionary<INamedTypeSymbol, (ClassDeclarationSyntax Host, List<ClassInfo> Used)> _hosts;
            private int _temp;
            private string _member;   // コピー中のメンバー（「メソッド Exists」など。SourceMap に記録し、エラーの補足に使う）

            public bool Changed { get; private set; }

            public Rewriter(Context context, SemanticModel model, ClassInfo self, Sink sink,
                Dictionary<INamedTypeSymbol, (ClassDeclarationSyntax Host, List<ClassInfo> Used)> hosts)
            {
                _context = context;
                _model = model;
                _self = self;
                _sink = sink;
                _hosts = hosts;
            }

            private void Error(SyntaxNode node, string message) => _context.Diagnostics.Error(node.GetLocation(), message);

            /// <summary>
            /// Unity がシリアライズする形（その型・1 次元の配列）の、[Serializable] の普通のクラス（でなければ null）。
            /// public の List・Dictionary のフィールドは、型によらず別のエラーにしている（#286）
            /// </summary>
            private INamedTypeSymbol SerializablePlainClass(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array && array.Rank == 1)
                    type = array.ElementType;
                return type is INamedTypeSymbol named && named.TypeKind == TypeKind.Class && !named.IsAbstract && named.IsSerializable
                       && Target(named) != null ? named : null;
            }

            private ClassInfo Target(ITypeSymbol type) => _context.Target(type);

            /// <summary>
            /// 普通のクラスの中のローカル関数はエラーにする（#87）。UdonSharp も対応しておらず（UdonSharpBehaviour の中なら UdonSharp がエラーにする）、
            /// そのままだと呼び出しがコピーのメソッド名に置き換わって、分かりにくいエラーになるため。
            /// ローカル関数は DelegateLowering がメソッドに移す（#123）ので、ここに来るのは移せなかったものだけ
            /// </summary>
            public override SyntaxNode VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
            {
                if (_self == null)
                    return base.VisitLocalFunctionStatement(node);
                Error(node, Loc.T($"'{node.Identifier.ValueText}' : ローカル関数は未対応です（UdonSharp も対応していません）。メソッドにしてください", $"'{node.Identifier.ValueText}' : Local functions are not supported here (UdonSharp does not support them either). Use a method"));
                return node;
            }

            /// <summary>元の位置の印（#52）</summary>
            private string Marker(SyntaxNode original, string member = null) => SourceMap.Marker(original, _self?.Symbol.Name, member ?? _member);

            /// <summary>コピー中の文には、先頭に元の位置の印のコメントを付ける（#52）</summary>
            public override SyntaxNode Visit(SyntaxNode node)
            {
                SyntaxNode result = base.Visit(node);
                if (_self != null && node is StatementSyntax && !(node is BlockSyntax) && result is StatementSyntax statement)
                    result = statement.WithLeadingTrivia(statement.GetLeadingTrivia().Insert(0, SyntaxFactory.Comment(Marker(node))));
                return result;
            }

            // using エイリアス（using B = Game.Bullet;）の右側は名前しか書けないので、object[] などに置き換えない。
            // エイリアスを使う側（B x）は、名前が指すクラスとして置き換わる（#79）
            public override SyntaxNode VisitUsingDirective(UsingDirectiveSyntax node) => node;

            // ---- 型の表記 --------------------------------------------------------

            /// <summary>汎用クラスを object[] に置き換えた型の表記</summary>
            private string TypeText(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array)
                    return TypeText(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";
                if (Target(type) != null)
                    return InstanceType;
                // List<Bullet> → List<object[]>（型引数の中も置き換える。#56）
                if (type is INamedTypeSymbol named && CollectionLowering.GenericText(named, TypeText) is string generic)
                    return generic;
                return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }

            private static string Text(SyntaxNode node) => node.WithoutTrivia().ToFullString();

            private ExpressionSyntax Parse(string code, SyntaxNode original)
            {
                Changed = true;
                return SourceMap.KeepLineCount(SyntaxFactory.ParseExpression(code).WithTriviaFrom(original), original);
            }

            /// <summary>型の位置に置く object[]（TypeSyntax でないと親ノードに入らない）</summary>
            private TypeSyntax ParseInstanceType(SyntaxNode original)
            {
                Changed = true;
                return SyntaxFactory.ParseTypeName(InstanceType).WithTriviaFrom(original);
            }

            // ---- クラス宣言 ------------------------------------------------------

            public override SyntaxNode VisitClassDeclaration(ClassDeclarationSyntax node)
            {
                if (_self != null)
                    return node;

                if (!(_model.GetDeclaredSymbol(node) is INamedTypeSymbol symbol) || !InterfaceLowering.IsUdonSharpBehaviour(symbol))
                    return node;   // 汎用クラスの宣言や、UdonSharp と関係ないクラスはそのまま

                var sink = new Sink();
                var inner = new Rewriter(_context, _model, null, sink, null);
                var visited = (ClassDeclarationSyntax)inner.VisitUdonSharpBehaviour(node);
                if (inner.Changed)
                    Changed = true;

                var members = new List<string>();
                // 汎用クラスのコピーは、partial の宣言のうち 1 つ（host）にだけ置く
                if (_hosts != null && _hosts.TryGetValue(symbol, out var host) && host.Host == node)
                    foreach (ClassInfo c in host.Used.Where(c => c.Valid))
                        members.AddRange(GenerateMembers(c, sink));

                // is / as / null 確認のヘルパーは、使う宣言に置く（host でない宣言だけが使うこともある。#130）。
                // 同じクラスのほかの宣言にすでに置いたものは置かない（CS0111 にしない）
                if (!_context.EmittedHelpers.TryGetValue(symbol, out var emitted))
                    _context.EmittedHelpers[symbol] = emitted = new HashSet<string>();
                foreach (ClassInfo c in sink.IsHelpers.Concat(sink.AsHelpers).Where(c => c.Valid).Distinct().OrderBy(c => c.Key, StringComparer.Ordinal))
                {
                    if (emitted.Add(c.IsHelper))
                        members.Add(BuildIsHelper(c));
                    if (sink.AsHelpers.Contains(c) && emitted.Add(c.AsHelper))
                        members.Add($"private static {InstanceType} {c.AsHelper}(object __o) {{ return {c.IsHelper}(__o) ? ({InstanceType})__o : null; }}");
                }
                if (sink.NotNullHelper && emitted.Add(NotNullHelper))
                    members.Add($"private static {InstanceType} {NotNullHelper}({InstanceType} __o) {{ if (__o.Length < 0) return null; return __o; }}");

                if (members.Count == 0)
                    return visited;

                Changed = true;
                // 生成メンバーは閉じ括弧 '}' と同じ行に置き、行番号をずらさない
                return GeneratedMembers.AppendOnClosingLine(visited, members);
            }

            private SyntaxNode VisitUdonSharpBehaviour(ClassDeclarationSyntax node) => base.VisitClassDeclaration(node);

            // UdonSharpBehaviour のフィールドに汎用クラス型があれば、シリアライズ・同期の対象から外す
            public override SyntaxNode VisitFieldDeclaration(FieldDeclarationSyntax node)
            {
                ITypeSymbol type = _model.GetTypeInfo(node.Declaration.Type).Type;
                if (_self != null || type == null || !_context.InvolvesTarget(type))
                    return base.VisitFieldDeclaration(node);

                var attributes = node.AttributeLists.SelectMany(l => l.Attributes)
                    .Select(a => _model.SymbolInfoOf(a).Symbol?.ContainingType?.Name).ToList();
                if (attributes.Contains("SerializeField") || attributes.Contains("UdonSyncedAttribute") || attributes.Contains("SerializeReference"))
                {
                    Error(node, Loc.T("普通のクラスの型のフィールドは、シリアライズ・同期できません（[SerializeField] / [UdonSynced] は付けられません）", "Fields of a plain class type cannot be serialized or synced ([SerializeField] / [UdonSynced] cannot be used)"));
                    return base.VisitFieldDeclaration(node);
                }

                // [Serializable] の普通のクラス（とその配列）の public のフィールドは、C# の側では Unity がシリアライズするので、
                // Inspector に出て編集できるが、Udon の側は object[] で、Inspector の値は使われない（#286）。[HideInInspector] なら編集できないので通す
                if (node.Modifiers.Any(SyntaxKind.PublicKeyword)
                    && !node.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.ConstKeyword) || m.IsKind(SyntaxKind.ReadOnlyKeyword))
                    && !attributes.Contains("NonSerializedAttribute") && !attributes.Contains("HideInInspector")
                    && SerializablePlainClass(type) is INamedTypeSymbol serializable)
                {
                    string names = string.Join(", ", node.Declaration.Variables.Select(v => v.Identifier.ValueText));
                    Error(node, Loc.T(
                        $"'{names}' : [Serializable] の普通のクラス {serializable.Name} の型の public フィールドは、Inspector で設定しても Udon では使われません（初期化子の値になります）。[NonSerialized] を付けるか、{serializable.Name} の [Serializable] を外してください",
                        $"'{names}' : A public field of the [Serializable] plain class type {serializable.Name} can be set in the Inspector, but Udon does not use that value (it gets the initializer's value). Add [NonSerialized], or remove [Serializable] from {serializable.Name}"));
                    return base.VisitFieldDeclaration(node);
                }

                // public でも Unity・UdonSharp にシリアライズさせない（[NonSerialized] を足し、自動アップグレードが足した [OdinSerialize] は外す。#127）
                var visited = (FieldDeclarationSyntax)base.VisitFieldDeclaration(node);
                FieldDeclarationSyntax result = SerializationFields.MakeNonSerialized(visited);
                if (!ReferenceEquals(result, visited))
                    Changed = true;
                return result;
            }

            // ---- 型参照の置換 ---------------------------------------------------

            public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
            {
                if (node.Parent is MemberAccessExpressionSyntax parentAccess && parentAccess.Name == node)
                    return base.VisitIdentifierName(node);

                ISymbol symbol = _model.SymbolInfoOf(node).Symbol;

                if (TryConstant(node, symbol, out ExpressionSyntax constant))
                    return constant;

                if (symbol is INamedTypeSymbol type && Target(type) != null)
                    return ParseInstanceType(node);

                if (MethodGroup(node, symbol) is SyntaxNode group)
                    return group;

                if (_self != null)
                {
                    // コピー先のファイルには元のファイルの using がないので、型名は完全修飾にする
                    if (symbol is INamedTypeSymbol other && !node.IsVar)
                        return QualifiedType(other, node);
                    if (TrySlot(node, out ClassInfo c, out int index, out ITypeSymbol slotType, out _))
                        return Parse(SlotRead(ThisName, index, slotType), node);
                    if (TryBodiedProperty(node, out ClassInfo pc, out IPropertySymbol p, out _))
                        return Parse($"{GetterName(pc, p)}({(p.IsStatic ? "" : ThisName)})", node);
                    if (IsStaticImport(node, symbol))
                        return Parse(symbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + node.Identifier.ValueText, node);
                }

                return base.VisitIdentifierName(node);
            }

            /// <summary>
            /// 型を付けずに書いた、ほかの型の static メンバー（using static VRC.SDKBase.VRCPlayerApi; の GetCurrentLanguage() など）か。
            /// コピー先のファイルには元のファイルの using static がないので、型を付ける（#324）。
            /// 汎用クラス（コピーするクラス）のメンバーと、自分のクラス・外側のクラス・その基底のメンバーは除く
            /// </summary>
            private bool IsStaticImport(IdentifierNameSyntax node, ISymbol symbol)
            {
                if (symbol == null || !symbol.IsStatic || symbol.ContainingType == null || Target(symbol.ContainingType) != null)
                    return false;
                if (!(symbol is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary
                      || symbol is IFieldSymbol || symbol is IPropertySymbol || symbol is IEventSymbol))
                    return false;
                INamedTypeSymbol owner = symbol.ContainingType.OriginalDefinition;
                for (INamedTypeSymbol t = _model.GetEnclosingSymbol(node.SpanStart)?.ContainingType; t != null; t = t.ContainingType)
                    for (INamedTypeSymbol b = t; b != null; b = b.BaseType)
                        if (SymbolEqualityComparer.Default.Equals(b.OriginalDefinition, owner))
                            return false;
                return true;
            }

            public override SyntaxNode VisitQualifiedName(QualifiedNameSyntax node)
            {
                if (_model.SymbolInfoOf(node).Symbol is INamedTypeSymbol type)
                {
                    if (Target(type) != null)
                        return ParseInstanceType(node);
                    if (_self != null)
                        return QualifiedType(type, node);
                }
                return base.VisitQualifiedName(node);
            }

            public override SyntaxNode VisitAliasQualifiedName(AliasQualifiedNameSyntax node)
            {
                if (_model.SymbolInfoOf(node).Symbol is INamedTypeSymbol type && Target(type) != null)
                    return ParseInstanceType(node);
                return base.VisitAliasQualifiedName(node);
            }

            // List<int> など：コピーの中では完全修飾にする（型引数の汎用クラスは object[] にする）
            public override SyntaxNode VisitGenericName(GenericNameSyntax node)
            {
                if (_self != null && _model.SymbolInfoOf(node).Symbol is INamedTypeSymbol type)
                    return QualifiedType(type, node);
                return base.VisitGenericName(node);
            }

            private SyntaxNode QualifiedType(INamedTypeSymbol type, SyntaxNode original)
            {
                if (type.IsTupleType || type.IsAnonymousType)
                    return original;
                Changed = true;
                return SyntaxFactory.ParseTypeName(TypeText(type)).WithTriviaFrom(original);
            }

            /// <summary>
            /// 汎用クラスのメソッドを、呼び出さずにメソッド名だけで使う（list.Find(IsOdd) など。#57）。
            /// static ならコピーのメソッド名にする。インスタンスのメソッドは受け側を渡せないのでエラー。対象でなければ null
            /// </summary>
            private SyntaxNode MethodGroup(ExpressionSyntax node, ISymbol symbol)
            {
                if (!(symbol is IMethodSymbol method) || method.MethodKind != MethodKind.Ordinary)
                    return null;
                IMethodSymbol definition = method.OriginalDefinition;
                ClassInfo c = Target(definition.ContainingType);
                if (c == null)
                    return null;
                if (!definition.IsStatic)
                {
                    Error(node, Loc.T($"'{method.Name}' : 普通のクラスのインスタンスのメソッドを、メソッド名だけで渡すのは未対応です（ラムダで書いてください）", $"'{method.Name}' : Passing an instance method of a plain class by its name alone is not supported (write a lambda instead)"));
                    return node;
                }
                return Parse(MethodName(c, definition), node);
            }

            public override SyntaxNode VisitThisExpression(ThisExpressionSyntax node)
            {
                if (_self != null)
                    return Parse(ThisName, node);
                return base.VisitThisExpression(node);
            }

            public override SyntaxNode VisitTypeOfExpression(TypeOfExpressionSyntax node)
            {
                if (_context.InvolvesTarget(_model.GetTypeInfo(node.Type).Type))
                {
                    Error(node, Loc.T("普通のクラスの typeof は未対応です", "typeof of a plain class is not supported"));
                    return node;
                }
                return base.VisitTypeOfExpression(node);
            }

            // new Bullet[n] → new object[n][]
            public override SyntaxNode VisitArrayCreationExpression(ArrayCreationExpressionSyntax node)
            {
                ITypeSymbol element = node.Type.ElementType is TypeSyntax t ? _model.GetTypeInfo(t).Type : null;
                if (element == null || !_context.InvolvesTarget(element))
                    return base.VisitArrayCreationExpression(node);

                var ranks = string.Concat(node.Type.RankSpecifiers.Select(r => Text(Visit(r))));
                string initializer = node.Initializer != null ? " " + Text(Visit(node.Initializer)) : "";
                // 要素型の表記（object[] や object[][]）の [] を、作る配列の次元の後ろに付ける
                string elementText = TypeText(element);
                int bracket = elementText.IndexOf('[');
                string head = elementText.Substring(0, bracket);
                string tail = elementText.Substring(bracket);
                return Parse($"new {head}{ranks}{tail}{initializer}", node);
            }

            // ---- 定数（const・nameof）--------------------------------------------

            private bool TryConstant(ExpressionSyntax node, ISymbol symbol, out ExpressionSyntax literal)
            {
                literal = null;
                bool targetConst = symbol is IFieldSymbol f && f.IsConst && Target(f.ContainingType) != null;
                if (!targetConst)
                    return false;

                Optional<object> value = _model.GetConstantValue(node);
                if (!value.HasValue)
                    return false;

                literal = Parse(ConstantText(value.Value, ((IFieldSymbol)symbol).Type), node);
                return true;
            }

            private string ConstantText(object value, ITypeSymbol type)
            {
                switch (value)
                {
                    case null: return "null";
                    case string s: return SyntaxFactory.Literal(s).ToString();
                    case bool b: return b ? "true" : "false";
                    case char ch: return SyntaxFactory.Literal(ch).ToString();
                    case float fl: return $"(({TypeText(type)}){SyntaxFactory.Literal(fl)})";
                    case double d: return $"(({TypeText(type)}){SyntaxFactory.Literal(d)})";
                    case decimal m: return $"(({TypeText(type)}){SyntaxFactory.Literal(m)})";
                    case ulong ul: return $"(({TypeText(type)}){SyntaxFactory.Literal(ul)})";
                    default: return $"(({TypeText(type)})({Convert.ToInt64(value)}L))";
                }
            }

            private bool ReferencesTarget(SyntaxNode node) =>
                node.DescendantNodesAndSelf().Any(n =>
                {
                    ISymbol s = _model.SymbolInfoOf(n).Symbol;
                    return (s is ITypeSymbol t && _context.InvolvesTarget(t)) || (s != null && !(s is ITypeSymbol) && Target(s.ContainingType) != null);
                });

            // ---- フィールド・プロパティ -----------------------------------------

            /// <summary>汎用クラスのインスタンスのフィールド（自動実装プロパティを含む）を指す式か</summary>
            private bool TrySlot(ExpressionSyntax expr, out ClassInfo c, out int index, out ITypeSymbol type, out ExpressionSyntax receiver)
            {
                c = null;
                index = 0;
                type = null;
                receiver = null;

                if (expr is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                    receiver = access.Expression;
                else if (!(expr is IdentifierNameSyntax) || _self == null)
                    return false;

                ISymbol symbol = _model.SymbolInfoOf(expr).Symbol;
                if (symbol == null || symbol.IsStatic || !(symbol is IFieldSymbol || symbol is IPropertySymbol))
                    return false;

                c = Target(symbol.ContainingType);
                if (c == null || !c.Slots.TryGetValue(symbol.OriginalDefinition, out index))
                    return false;

                // 暗黙の this は、コピー中のクラスのメンバーのときだけ
                if (receiver == null && !SymbolEqualityComparer.Default.Equals(c.Symbol, _self.Symbol))
                    return false;

                type = symbol is IFieldSymbol f ? f.Type : ((IPropertySymbol)symbol).Type;
                return true;
            }

            /// <summary>汎用クラスの本体付きプロパティを指す式か</summary>
            private bool TryBodiedProperty(ExpressionSyntax expr, out ClassInfo c, out IPropertySymbol property, out ExpressionSyntax receiver)
            {
                c = null;
                property = null;
                receiver = null;

                if (expr is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                    receiver = access.Expression;
                else if (!(expr is IdentifierNameSyntax) || _self == null)
                    return false;

                if (!(_model.SymbolInfoOf(expr).Symbol is IPropertySymbol p) || p.IsIndexer)
                    return false;

                c = Target(p.ContainingType);
                if (c == null || c.Slots.ContainsKey(p.OriginalDefinition) || IsAutoProperty(p.OriginalDefinition))
                    return false;

                property = p.OriginalDefinition;
                return true;
            }

            private string ReceiverText(ExpressionSyntax receiver)
            {
                if (receiver == null)
                    return ThisName;
                return Text(Visit(receiver));
            }

            /// <summary>
            /// 受け側 receiver（書き換え後は text）に対して callees を呼ぶとき、null なら呼び出しの位置で止まるようにする（#104）。
            /// 最初に必ず this のフィールドを読むメンバーなら、その中で止まるので何もしない（ReceiverNullCheck）。
            /// 受け側を 2 回評価してよいときはその場で Length を読み、そうでなければヘルパーを通す（位置はクラスの閉じ括弧の行になる）
            /// </summary>
            private string CheckedReceiver(ExpressionSyntax receiver, string text, params IMethodSymbol[] callees)
            {
                ExpressionSyntax inner = receiver;
                while (inner is ParenthesizedExpressionSyntax paren)
                    inner = paren.Expression;
                if (inner == null || inner is ThisExpressionSyntax || inner is BaseObjectCreationExpressionSyntax   // new X().M() は null にならない
                    || IsDispatchReceiver(inner) || !callees.Any(_context.NullCheck.Needs))
                    return text;
                if (IsPureReceiver(receiver))
                    return $"((({text}).Length < 0) ? null : ({text}))";
                if (_sink == null)
                    return text;
                _sink.NotNullHelper = true;
                return $"{NotNullHelper}({text})";
            }

            /// <summary>インタフェースの振り分けの中の ((Circle)__t)（null でないことを確かめたあと）</summary>
            private static bool IsDispatchReceiver(ExpressionSyntax e) =>
                e is CastExpressionSyntax cast && cast.Expression is IdentifierNameSyntax id
                && id.Identifier.ValueText == InterfaceLowering.DispatchReceiver;

            /// <summary>評価しても副作用がなく、何度評価してもよい受け側か（変数・フィールド・配列の要素）</summary>
            private bool IsPureReceiver(ExpressionSyntax e)
            {
                switch (e)
                {
                    case ThisExpressionSyntax _:
                        return true;
                    case ParenthesizedExpressionSyntax p:
                        return IsPureReceiver(p.Expression);
                    case CastExpressionSyntax c:
                        return IsPureReceiver(c.Expression);
                    case ElementAccessExpressionSyntax el:
                        return _model.GetTypeInfo(el.Expression).Type is IArrayTypeSymbol && IsPureReceiver(el.Expression)
                            && el.ArgumentList.Arguments.All(a => a.Expression is LiteralExpressionSyntax || IsPureReceiver(a.Expression));
                    case MemberAccessExpressionSyntax m when m.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                        if (!(_model.SymbolInfoOf(m.Expression).Symbol is ITypeSymbol) && !IsPureReceiver(m.Expression))
                            return false;
                        return IsPureSymbol(_model.SymbolInfoOf(m).Symbol);
                    case IdentifierNameSyntax _:
                        return IsPureSymbol(_model.SymbolInfoOf(e).Symbol);
                    default:
                        return false;
                }
            }

            private bool IsPureSymbol(ISymbol symbol)
            {
                switch (symbol)
                {
                    case ILocalSymbol _:
                    case IParameterSymbol _:
                    case IFieldSymbol _:
                        return true;
                    case IPropertySymbol p:   // 汎用クラスの自動実装プロパティ（object[] の要素）
                        return Target(p.ContainingType) is ClassInfo c && c.Slots.ContainsKey(p.OriginalDefinition);
                    default:
                        return false;
                }
            }

            private string SlotRead(string receiver, int index, ITypeSymbol type) =>
                $"(({TypeText(type)})({receiver})[{index}])";

            public override SyntaxNode VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
            {
                ISymbol symbol = _model.SymbolInfoOf(node).Symbol;

                if (TryConstant(node, symbol, out ExpressionSyntax constant))
                    return constant;

                if (TrySlot(node, out _, out int index, out ITypeSymbol type, out ExpressionSyntax receiver))
                    return Parse(SlotRead(ReceiverText(receiver), index, type), node);

                if (TryBodiedProperty(node, out ClassInfo c, out IPropertySymbol p, out ExpressionSyntax propReceiver))
                    return Parse(p.IsStatic ? $"{GetterName(c, p)}()"
                        : $"{GetterName(c, p)}({CheckedReceiver(propReceiver, ReceiverText(propReceiver), p.GetMethod)})", node);

                if (symbol is INamedTypeSymbol t)
                {
                    if (Target(t) != null)
                        return ParseInstanceType(node);
                    if (_self != null)
                        return QualifiedType(t, node);   // System.Collections.Generic.List など（元のファイルの名前空間からの相対かもしれない）
                }

                if (MethodGroup(node, symbol) is SyntaxNode group)
                    return group;

                return base.VisitMemberAccessExpression(node);
            }

            public override SyntaxNode VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
            {
                if (_context.InvolvesTarget(_model.GetTypeInfo(node.Expression).Type))
                {
                    Error(node, Loc.T("普通のクラスへの ?. は未対応です", "?. on a plain class is not supported"));
                    return node;
                }
                return base.VisitConditionalAccessExpression(node);
            }

            // ---- 代入・インクリメント -------------------------------------------

            private bool IsStatementContext(ExpressionSyntax node) => InterfaceLowering.IsStatementExpression(node, _model);

            /// <summary>何度評価しても結果と副作用が変わらない式か（複合代入で受け側を 2 回書くため）</summary>
            private static bool IsSimple(ExpressionSyntax e)
            {
                switch (e)
                {
                    case null: return true;
                    case IdentifierNameSyntax _:
                    case ThisExpressionSyntax _:
                    case LiteralExpressionSyntax _:
                        return true;
                    case MemberAccessExpressionSyntax m:
                        return m.IsKind(SyntaxKind.SimpleMemberAccessExpression) && IsSimple(m.Expression);
                    case ParenthesizedExpressionSyntax p:
                        return IsSimple(p.Expression);
                    case CastExpressionSyntax c:
                        return IsSimple(c.Expression);
                    case ElementAccessExpressionSyntax el:
                        return IsSimple(el.Expression) && el.ArgumentList.Arguments.All(a => IsSimple(a.Expression));
                    default:
                        return false;
                }
            }

            private static string BinaryOperator(SyntaxKind kind)
            {
                switch (kind)
                {
                    case SyntaxKind.AddAssignmentExpression: return "+";
                    case SyntaxKind.SubtractAssignmentExpression: return "-";
                    case SyntaxKind.MultiplyAssignmentExpression: return "*";
                    case SyntaxKind.DivideAssignmentExpression: return "/";
                    case SyntaxKind.ModuloAssignmentExpression: return "%";
                    case SyntaxKind.AndAssignmentExpression: return "&";
                    case SyntaxKind.OrAssignmentExpression: return "|";
                    case SyntaxKind.ExclusiveOrAssignmentExpression: return "^";
                    case SyntaxKind.LeftShiftAssignmentExpression: return "<<";
                    case SyntaxKind.RightShiftAssignmentExpression: return ">>";
                    case SyntaxKind.CoalesceAssignmentExpression: return "??";
                    case SyntaxKind.PostIncrementExpression:
                    case SyntaxKind.PreIncrementExpression: return "+";
                    case SyntaxKind.PostDecrementExpression:
                    case SyntaxKind.PreDecrementExpression: return "-";
                    default: return null;
                }
            }

            public override SyntaxNode VisitAssignmentExpression(AssignmentExpressionSyntax node)
            {
                bool compound = !node.IsKind(SyntaxKind.SimpleAssignmentExpression);

                if (TrySlot(node.Left, out _, out int index, out ITypeSymbol type, out ExpressionSyntax receiver))
                {
                    if (!CheckWrite(node, receiver, compound))
                        return node;
                    string recv = ReceiverText(receiver);
                    string right = Text(Visit(node.Right));
                    string value = compound
                        ? $"({SlotRead(recv, index, type)} {BinaryOperator(node.Kind())} ({right}))"
                        : $"({right})";
                    return Parse($"({recv})[{index}] = ({TypeText(type)}){value}", node);
                }

                if (TryBodiedProperty(node.Left, out ClassInfo c, out IPropertySymbol p, out ExpressionSyntax propReceiver))
                {
                    if (!CheckWrite(node, propReceiver, compound))
                        return node;
                    if (p.SetMethod == null)
                        return base.VisitAssignmentExpression(node);
                    string recv = p.IsStatic ? null : ReceiverText(propReceiver);
                    string right = Text(Visit(node.Right));
                    string current = recv == null ? $"{GetterName(c, p)}()" : $"{GetterName(c, p)}({recv})";
                    string value = compound ? $"({current} {BinaryOperator(node.Kind())} ({right}))" : $"({right})";
                    // 受け側は、セッターの引数のほうが先に評価される
                    string checkedRecv = recv == null ? null : CheckedReceiver(propReceiver, recv, p.SetMethod, compound ? p.GetMethod : null);
                    string args = recv == null ? $"({TypeText(p.Type)}){value}" : $"{checkedRecv}, ({TypeText(p.Type)}){value}";
                    return Parse($"{SetterName(c, p)}({args})", node);
                }

                return base.VisitAssignmentExpression(node);
            }

            public override SyntaxNode VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node) =>
                RewriteIncrement(node, node.Operand) ?? base.VisitPostfixUnaryExpression(node);

            public override SyntaxNode VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) =>
                RewriteIncrement(node, node.Operand) ?? base.VisitPrefixUnaryExpression(node);

            private SyntaxNode RewriteIncrement(ExpressionSyntax node, ExpressionSyntax operand)
            {
                string op = BinaryOperator(node.Kind());
                if (op == null)
                    return null;

                if (TrySlot(operand, out _, out int index, out ITypeSymbol type, out ExpressionSyntax receiver))
                {
                    if (!CheckWrite(node, receiver, true))
                        return node;
                    string recv = ReceiverText(receiver);
                    return Parse($"({recv})[{index}] = ({TypeText(type)})({SlotRead(recv, index, type)} {op} 1)", node);
                }

                if (TryBodiedProperty(operand, out ClassInfo c, out IPropertySymbol p, out ExpressionSyntax propReceiver))
                {
                    if (!CheckWrite(node, propReceiver, true))
                        return node;
                    string recv = p.IsStatic ? null : ReceiverText(propReceiver);
                    string current = recv == null ? $"{GetterName(c, p)}()" : $"{GetterName(c, p)}({recv})";
                    string value = $"({TypeText(p.Type)})({current} {op} 1)";
                    string checkedRecv = recv == null ? null : CheckedReceiver(propReceiver, recv, p.SetMethod, p.GetMethod);
                    return Parse(recv == null ? $"{SetterName(c, p)}({value})" : $"{SetterName(c, p)}({checkedRecv}, {value})", node);
                }

                return null;
            }

            private bool CheckWrite(ExpressionSyntax node, ExpressionSyntax receiver, bool readsReceiverTwice)
            {
                if (!IsStatementContext(node))
                {
                    Error(node, Loc.T("普通のクラスのフィールド・プロパティへの代入やインクリメントは、文としてだけ使えます（式の値としては使えません）", "Assigning to or incrementing a field or property of a plain class can only be used as a statement (not as the value of an expression)"));
                    return false;
                }
                if (readsReceiverTwice && !IsSimple(receiver))
                {
                    Error(node, Loc.T("普通のクラスのフィールド・プロパティへの複合代入・インクリメントは、受け側が変数やフィールドのときだけ使えます（いったん変数に入れてください）", "Compound assignment or increment of a field or property of a plain class is only supported when the target is a variable or field (store it in a variable first)"));
                    return false;
                }
                return true;
            }

            /// <summary>
            /// 値型のフィールドの一部を書き換える文（b.pos.x = 1; など）は、取り出して書き換えて戻す。
            ///   { T __cls_tmp0 = ((T)(b)[2]); __cls_tmp0.x = 1; (b)[2] = __cls_tmp0; }
            /// </summary>
            public override SyntaxNode VisitExpressionStatement(ExpressionStatementSyntax node)
            {
                ExpressionSyntax target = null;
                switch (node.Expression)
                {
                    case AssignmentExpressionSyntax a: target = a.Left; break;
                    case PostfixUnaryExpressionSyntax post: target = post.Operand; break;
                    case PrefixUnaryExpressionSyntax pre when BinaryOperator(pre.Kind()) != null: target = pre.Operand; break;
                }

                ExpressionSyntax slotExpr = null;
                for (ExpressionSyntax e = target; e is MemberAccessExpressionSyntax m; e = m.Expression)
                {
                    if (TrySlot(m.Expression, out _, out _, out ITypeSymbol t, out _) && t.IsValueType)
                    {
                        slotExpr = m.Expression;
                        break;
                    }
                }
                if (slotExpr == null)
                    return base.VisitExpressionStatement(node);

                TrySlot(slotExpr, out _, out int index, out ITypeSymbol type, out ExpressionSyntax receiver);
                if (!IsSimple(receiver))
                {
                    Error(node, Loc.T("値型のフィールドの一部の書き換えは、受け側が変数やフィールドのときだけ使えます（いったん変数に入れてください）", "Changing part of a value-type field is only supported when the target is a variable or field (store it in a variable first)"));
                    return node;
                }

                string recv = ReceiverText(receiver);
                string temp = $"__cls_tmp{_temp++}";
                // slotExpr より後ろ（.x など）の部分。代入の右辺は書き換えてから付ける
                string suffix = target.ToString().Substring(slotExpr.Span.End - target.SpanStart);
                string statement;
                switch (node.Expression)
                {
                    case AssignmentExpressionSyntax a:
                        statement = $"{temp}{suffix} {a.OperatorToken.Text} {Text(Visit(a.Right))};";
                        break;
                    case PostfixUnaryExpressionSyntax post:
                        statement = $"{temp}{suffix}{post.OperatorToken.Text};";
                        break;
                    default:
                        statement = $"{((PrefixUnaryExpressionSyntax)node.Expression).OperatorToken.Text}{temp}{suffix};";
                        break;
                }

                Changed = true;
                string block = $"{{ {TypeText(type)} {temp} = {SlotRead(recv, index, type)}; {statement} ({recv})[{index}] = {temp}; }}";
                return SyntaxFactory.ParseStatement(block).WithTriviaFrom(node);
            }

            // ---- 生成・呼び出し --------------------------------------------------

            public override SyntaxNode VisitObjectCreationExpression(ObjectCreationExpressionSyntax node) =>
                RewriteCreation(node, node.ArgumentList, node.Initializer) ?? base.VisitObjectCreationExpression(node);

            public override SyntaxNode VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node) =>
                RewriteCreation(node, node.ArgumentList, node.Initializer) ?? base.VisitImplicitObjectCreationExpression(node);

            private SyntaxNode RewriteCreation(ExpressionSyntax node, ArgumentListSyntax arguments, InitializerExpressionSyntax initializer)
            {
                if (!(_model.SymbolInfoOf(node).Symbol is IMethodSymbol ctor) || Target(ctor.ContainingType) == null)
                    return null;

                if (initializer != null)
                {
                    Error(node, Loc.T("普通のクラスのオブジェクト初期化子（new X { a = 1 }）は未対応です", "Object initializers of a plain class (new X { a = 1 }) are not supported"));
                    return node;
                }

                ClassInfo c = Target(ctor.ContainingType);
                if (arguments == null)
                    return Parse($"{CtorName(c, ctor)}()", node);
                // 引数の改行を残す（複数行の new の引数の中のエラー・実行時例外が、その引数の行に出るように。#82 で見つけた）
                var visited = (ArgumentListSyntax)Visit(arguments);
                Changed = true;
                return SyntaxFactory.InvocationExpression(SyntaxFactory.IdentifierName(CtorName(c, ctor)), visited).WithTriviaFrom(node);
            }

            public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
            {
                if (node.Expression is IdentifierNameSyntax id && id.Identifier.ValueText == "nameof"
                    && _model.GetConstantValue(node).Value is string name && ReferencesTarget(node.ArgumentList))
                    return Parse(SyntaxFactory.Literal(name).ToString(), node);

                if (!(_model.SymbolInfoOf(node).Symbol is IMethodSymbol method))
                    return base.VisitInvocationExpression(node);

                if (InterfaceLowering.GetComponentTypeArgument(method) is ITypeSymbol component && _context.Target(component) != null)
                {
                    Error(node, InterfaceLowering.GetComponentError(method, component));
                    return node;
                }

                IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;
                ClassInfo c = Target(definition.ContainingType);
                if (c == null)
                {
                    // コピーの中の、外部の拡張メソッド（LINQ など）：コピー先のファイルには元の using がないので、static の形にする
                    // list.Where(f) → global::System.Linq.Enumerable.Where(list, f)（#58）
                    if (_self != null && method.ReducedFrom != null && node.Expression is MemberAccessExpressionSyntax ext
                        && ext.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                    {
                        string receiver = Text(Visit(ext.Expression));
                        string methodName = Text(Visit(ext.Name));   // 型引数（Cast<int> など）も完全修飾にする
                        var rest = node.ArgumentList.Arguments.Select(a => Text(Visit(a)));
                        string container = definition.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        return Parse($"{container}.{methodName}({string.Join(", ", new[] { receiver }.Concat(rest))})", node);
                    }
                    return base.VisitInvocationExpression(node);
                }

                var args = new List<string>();
                if (method.ReducedFrom != null)
                {
                    // 拡張メソッド：受け側を最初の引数にする
                    if (node.Expression is MemberAccessExpressionSyntax extensionAccess)
                        args.Add(Text(Visit(extensionAccess.Expression)));
                }
                else if (!definition.IsStatic)
                {
                    switch (node.Expression)
                    {
                        case MemberAccessExpressionSyntax access:
                            args.Add(CheckedReceiver(access.Expression, Text(Visit(access.Expression)), definition));
                            break;
                        case IdentifierNameSyntax _ when _self != null:
                            args.Add(ThisName);
                            break;
                        default:
                            Error(node, Loc.T($"'{method.Name}' : この形の普通のクラスのメソッド呼び出しは未対応です（?. など）", $"'{method.Name}' : This form of plain class method call is not supported (?. and so on)"));
                            return node;
                    }
                }

                // 引数の改行を残す（複数行の引数の中のエラー・実行時例外が、その引数の行に出るように。#105 で見つけた。new は #82 で直した）。
                // 受け側（インスタンス・拡張メソッドの this）は先頭の引数にする
                var visited = (ArgumentListSyntax)Visit(node.ArgumentList);
                if (args.Count > 0)
                {
                    var list = new List<SyntaxNodeOrToken> { SyntaxFactory.Argument(SyntaxFactory.ParseExpression(args[0])) };
                    if (visited.Arguments.Count > 0)
                    {
                        list.Add(SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(SyntaxFactory.Space));
                        list.AddRange(visited.Arguments.GetWithSeparators());
                    }
                    visited = visited.WithArguments(SyntaxFactory.SeparatedList<ArgumentSyntax>(list));
                }
                Changed = true;
                return SyntaxFactory.InvocationExpression(SyntaxFactory.IdentifierName(MethodName(c, definition)), visited).WithTriviaFrom(node);
            }

            // ---- is / as -------------------------------------------------------

            public override SyntaxNode VisitBinaryExpression(BinaryExpressionSyntax node)
            {
                if ((node.IsKind(SyntaxKind.IsExpression) || node.IsKind(SyntaxKind.AsExpression))
                    && Target(_model.GetTypeInfo(node.Right).Type) is ClassInfo c)
                {
                    bool isIs = node.IsKind(SyntaxKind.IsExpression);
                    if (_sink != null)
                    {
                        _sink.IsHelpers.Add(c);
                        if (!isIs)
                            _sink.AsHelpers.Add(c);
                    }
                    return Parse($"{(isIs ? c.IsHelper : c.AsHelper)}((object)({Text(Visit(node.Left))}))", node);
                }
                return base.VisitBinaryExpression(node);
            }

            public override SyntaxNode VisitIsPatternExpression(IsPatternExpressionSyntax node)
            {
                if (ReferencesTarget(node.Pattern))
                {
                    Error(node, Loc.T("普通のクラスの型パターン（x is Bullet b など）は未対応です。is と キャストに分けてください", "Type patterns on a plain class (x is Bullet b and so on) are not supported. Split it into is and a cast"));
                    return node;
                }
                return base.VisitIsPatternExpression(node);
            }

            private static string BuildIsHelper(ClassInfo c) =>
                $"private static bool {c.IsHelper}(object __o) {{ if (__o == null || !__o.GetType().Equals(typeof(object[]))) return false; " +
                $"object[] __a = (object[])__o; if (__a.Length == 0 || __a[0] == null || !__a[0].GetType().Equals(typeof(string))) return false; " +
                $"return (string)__a[0] == {SyntaxFactory.Literal(c.Tag)}; }}";

            // ---- 名前 -----------------------------------------------------------

            private static string Signature(IMethodSymbol m)
            {
                if (m.Parameters.Length == 0)
                    return "";
                return "__" + string.Join("__", m.Parameters.Select(p =>
                    (p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + "_") + TypeToken(p.Type)));
            }

            private static string TypeToken(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array)
                    return TypeToken(array.ElementType) + "Array" + (array.Rank > 1 ? array.Rank.ToString() : "");
                return InterfaceNaming.Sanitize(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", ""));
            }

            private static string MethodName(ClassInfo c, IMethodSymbol m) => $"__cls_{c.Key}__{m.Name}{Signature(m)}";
            private static string CtorName(ClassInfo c, IMethodSymbol ctor) => $"__cls_{c.Key}__ctor{Signature(ctor)}";
            private static string InitName(ClassInfo c, IMethodSymbol ctor) => $"__cls_{c.Key}__init{Signature(ctor)}";
            private static string GetterName(ClassInfo c, IPropertySymbol p) => $"__cls_{c.Key}__get_{p.Name}";
            private static string SetterName(ClassInfo c, IPropertySymbol p) => $"__cls_{c.Key}__set_{p.Name}";

            // ---- コピーの生成 ---------------------------------------------------

            /// <summary>汎用クラス c のコンストラクタ・メソッド・アクセサーを、private static メソッドの 1 行テキストとして作る</summary>
            private List<string> GenerateMembers(ClassInfo c, Sink sink)
            {
                // コピーの中身は、置く UdonSharpBehaviour によらず同じなので、クラスごとに 1 回だけ作る（#163）。
                // 使うヘルパー（sink）は、置く UdonSharpBehaviour ごとに足す
                if (!_context.Copies.TryGetValue(c, out GeneratedCopy copy))
                {
                    var own = new Sink();
                    bool changed = Changed;
                    Changed = false;
                    List<string> members = BuildMembers(c, own);
                    copy = new GeneratedCopy { Members = members, Sink = own, Changed = Changed };
                    Changed = changed || Changed;
                    _context.Copies[c] = copy;
                }
                sink.IsHelpers.UnionWith(copy.Sink.IsHelpers);
                sink.AsHelpers.UnionWith(copy.Sink.AsHelpers);
                sink.NotNullHelper |= copy.Sink.NotNullHelper;
                if (copy.Changed)
                    Changed = true;
                return copy.Members;
            }

            private List<string> BuildMembers(ClassInfo c, Sink sink)
            {
                var result = new List<string>();
                INamedTypeSymbol s = c.Symbol;

                foreach (SyntaxReference reference in s.DeclaringSyntaxReferences)
                {
                    var decl = (ClassDeclarationSyntax)reference.GetSyntax();
                    SemanticModel model = _context.Compilation.Model(decl.SyntaxTree);
                    var body = new Rewriter(_context, model, c, sink, null);

                    foreach (MemberDeclarationSyntax member in decl.Members)
                    {
                        switch (member)
                        {
                            case MethodDeclarationSyntax method:
                                result.Add(body.CopyMethod(c, method));
                                break;
                            case ConstructorDeclarationSyntax ctor when !ctor.Modifiers.Any(SyntaxKind.StaticKeyword):
                                result.AddRange(body.CopyConstructor(c, ctor));
                                break;
                            case PropertyDeclarationSyntax property:
                                result.AddRange(body.CopyProperty(c, property));
                                break;
                        }
                    }

                    if (body.Changed)
                        Changed = true;
                }

                // コンストラクタの宣言がなければ既定のもの
                IMethodSymbol implicitCtor = s.InstanceConstructors.FirstOrDefault(m => m.IsImplicitlyDeclared);
                if (implicitCtor != null && !s.IsStatic)
                {
                    var decl = (ClassDeclarationSyntax)s.DeclaringSyntaxReferences.First().GetSyntax();
                    var body = new Rewriter(_context, _context.Compilation.Model(decl.SyntaxTree), c, sink, null) { _member = Loc.T("コンストラクタ", "the constructor") };
                    result.Add(body.BuildInit(c, implicitCtor, "", null, null));
                    result.Add(body.BuildCtor(c, implicitCtor, ""));
                }

                return result;
            }

            private string CopyMethod(ClassInfo c, MethodDeclarationSyntax method)
            {
                IMethodSymbol symbol = _model.GetDeclaredSymbol(method);
                _member = OperatorLowering.MemberLabel(symbol) ?? Loc.T($"メソッド {symbol.Name}", $"method {symbol.Name}");   // 演算子を書き換えたメソッドは「演算子 +」（#105）
                var sb = new StringBuilder();
                if (symbol.GetAttributes().Any(a => a.AttributeClass?.Name == "RecursiveMethodAttribute"))
                    sb.Append("[global::UdonSharp.RecursiveMethod] ");

                sb.Append("private static ").Append(symbol.ReturnsVoid ? "void" : TypeText(symbol.ReturnType)).Append(' ')
                    .Append(MethodName(c, symbol)).Append('(');
                var parameters = new List<string>();
                if (!symbol.IsStatic)
                    parameters.Add($"{InstanceType} {ThisName}");
                parameters.Add(ParameterList(symbol, method.ParameterList, true));
                parameters.RemoveAll(x => x.Length == 0);
                sb.Append(string.Join(", ", parameters)).Append(") ");
                sb.Append(Body(method.Body, method.ExpressionBody, !symbol.ReturnsVoid));
                return sb.ToString();
            }

            /// <summary>引数の並び（型は object[] に置き換え、拡張メソッドの this は外す）</summary>
            private string ParameterList(IMethodSymbol method, ParameterListSyntax syntax, bool withDefaults)
            {
                var list = new List<string>();
                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    IParameterSymbol p = method.Parameters[i];
                    ParameterSyntax ps = syntax != null && i < syntax.Parameters.Count ? syntax.Parameters[i] : null;
                    string text = (p.IsParams ? "params " : "") + RefPrefix(p) + TypeText(p.Type) + " " + ParamName(p);
                    if (withDefaults && ps?.Default != null)
                        text += " = " + Flatten(Visit(ps.Default.Value), ps.Default.Value);
                    list.Add(text);
                }
                return string.Join(", ", list);
            }

            private IEnumerable<string> CopyConstructor(ClassInfo c, ConstructorDeclarationSyntax ctor)
            {
                IMethodSymbol symbol = _model.GetDeclaredSymbol(ctor);
                _member = Loc.T("コンストラクタ", "the constructor");
                string parameters = ParameterList(symbol, ctor.ParameterList, true);
                yield return BuildInit(c, symbol, parameters, ctor.Initializer, ctor.Body != null ? (SyntaxNode)ctor.Body : ctor.ExpressionBody);
                yield return BuildCtor(c, symbol, parameters);
            }

            /// <summary>__init：(this(...) の呼び出し | フィールドの初期化子) + 本体</summary>
            private string BuildInit(ClassInfo c, IMethodSymbol ctor, string parameters, ConstructorInitializerSyntax initializer, SyntaxNode body)
            {
                var sb = new StringBuilder();
                string plain = ParameterList(ctor, null, false);
                sb.Append($"private static void {InitName(c, ctor)}({InstanceType} {ThisName}{(plain.Length > 0 ? ", " + plain : "")}) {{ ");

                if (initializer != null && initializer.IsKind(SyntaxKind.ThisConstructorInitializer)
                    && _model.SymbolInfoOf(initializer).Symbol is IMethodSymbol other)
                {
                    var args = new List<string> { ThisName };
                    args.AddRange(initializer.ArgumentList.Arguments.Select(a => Flatten(Visit(a), a)));
                    sb.Append($"{InitName(c, other)}({string.Join(", ", args)}); ");
                }
                else
                {
                    sb.Append(FieldInitializers(c));
                }

                switch (body)
                {
                    case BlockSyntax block:
                        sb.Append(string.Join(" ", block.Statements.Select(st => Flatten(Visit(st), st))));
                        break;
                    case ArrowExpressionClauseSyntax arrow:
                        sb.Append(Marker(arrow.Expression)).Append(Flatten(Visit(arrow.Expression), arrow.Expression)).Append(';');
                        break;
                }

                sb.Append(" }");
                return sb.ToString();
            }

            /// <summary>
            /// __ctor：配列を作り、型タグ・型番号と既定値を入れて __init を呼ぶ。
            /// 型番号は new したクラスのもの（基底クラスの初期化は __init だけを呼ぶので触らない）
            /// </summary>
            private string BuildCtor(ClassInfo c, IMethodSymbol ctor, string parameters)
            {
                var sb = new StringBuilder();
                sb.Append($"private static {InstanceType} {CtorName(c, ctor)}({parameters}) {{ ");
                sb.Append($"{InstanceType} {ThisName} = new object[{c.Size}]; {ThisName}[0] = {SyntaxFactory.Literal(c.Tag)}; ");
                sb.Append($"{ThisName}[1] = {_context.NumberOf(c)}; ");
                foreach (ISymbol slot in c.SlotOrder)
                {
                    ITypeSymbol type = slot is IFieldSymbol f ? f.Type : ((IPropertySymbol)slot).Type;
                    if (type.IsValueType)
                        sb.Append($"{ThisName}[{c.Slots[slot]}] = default({TypeText(type)}); ");
                }
                var args = new List<string> { ThisName };
                args.AddRange(ctor.Parameters.Select(p => RefPrefix(p) + ParamName(p)));
                sb.Append($"{InitName(c, ctor)}({string.Join(", ", args)}); return {ThisName}; }}");
                return sb.ToString();
            }

            /// <summary>引数の名前（キーワードと同じ名前は @ を付けて書く。シンボルの名前には @ がない）</summary>
            private static string ParamName(IParameterSymbol p) =>
                SyntaxFacts.GetKeywordKind(p.Name) != SyntaxKind.None
                    ? "@" + p.Name : p.Name;

            private static string RefPrefix(IParameterSymbol p) =>
                p.RefKind == RefKind.Ref ? "ref " : p.RefKind == RefKind.Out ? "out " : p.RefKind == RefKind.In ? "in " : "";

            private string FieldInitializers(ClassInfo c)
            {
                var sb = new StringBuilder();
                foreach (ISymbol slot in c.SlotOrder)
                {
                    ExpressionSyntax value = null;
                    foreach (SyntaxReference r in slot.DeclaringSyntaxReferences)
                    {
                        SyntaxNode syntax = r.GetSyntax();
                        if (syntax is VariableDeclaratorSyntax v && v.Initializer != null)
                            value = v.Initializer.Value;
                        else if (syntax is PropertyDeclarationSyntax p && p.Initializer != null)
                            value = p.Initializer.Value;
                    }
                    if (value == null)
                        continue;

                    ITypeSymbol type = slot is IFieldSymbol f ? f.Type : ((IPropertySymbol)slot).Type;
                    var rewriter = value.SyntaxTree == _model.SyntaxTree
                        ? this
                        : new Rewriter(_context, _context.Compilation.Model(value.SyntaxTree), c, _sink, null);
                    string member = Loc.T($"{(slot is IFieldSymbol ? "フィールド" : "プロパティ")} {slot.Name} の初期化子", $"the initializer of {(slot is IFieldSymbol ? "field" : "property")} {slot.Name}");
                    // 配列の初期化子の省略形（int[] a = { 1, 2 };）は、代入の右辺に書けないので new T[] を付ける（#105 で見つけた）
                    string create = value is InitializerExpressionSyntax ? $"new {TypeText(type)} " : "";
                    sb.Append($"{rewriter.Marker(value, member)}{ThisName}[{c.Slots[slot]}] = ({TypeText(type)})({create}{rewriter.Flatten(rewriter.Visit(value), value)}); ");
                }
                return sb.ToString();
            }

            private IEnumerable<string> CopyProperty(ClassInfo c, PropertyDeclarationSyntax property)
            {
                IPropertySymbol symbol = _model.GetDeclaredSymbol(property);
                if (symbol == null || c.Slots.ContainsKey(symbol) || IsAutoProperty(symbol))
                    yield break;
                _member = Loc.T($"プロパティ {symbol.Name}", $"property {symbol.Name}");

                string type = TypeText(symbol.Type);
                string self = symbol.IsStatic ? "" : $"{InstanceType} {ThisName}";

                if (property.ExpressionBody != null)
                {
                    yield return $"private static {type} {GetterName(c, symbol)}({self}) {{ {Marker(property.ExpressionBody.Expression)}return {Flatten(Visit(property.ExpressionBody.Expression), property.ExpressionBody.Expression)}; }}";
                    yield break;
                }

                foreach (AccessorDeclarationSyntax accessor in property.AccessorList.Accessors)
                {
                    if (accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
                        yield return $"private static {type} {GetterName(c, symbol)}({self}) {Body(accessor.Body, accessor.ExpressionBody, true)}";
                    else if (accessor.IsKind(SyntaxKind.SetAccessorDeclaration))
                        yield return $"private static void {SetterName(c, symbol)}({(self.Length > 0 ? self + ", " : "")}{type} value) {Body(accessor.Body, accessor.ExpressionBody, false)}";
                }
            }

            private string Body(BlockSyntax block, ArrowExpressionClauseSyntax arrow, bool returnsValue)
            {
                if (block != null)
                    return Flatten(Visit(block), block);
                if (arrow != null)
                    return returnsValue
                        ? $"{{ {Marker(arrow.Expression)}return {Flatten(Visit(arrow.Expression), arrow.Expression)}; }}"
                        : $"{{ {Marker(arrow.Expression)}{Flatten(Visit(arrow.Expression), arrow.Expression)}; }}";
                return "{ }";
            }

            /// <summary>
            /// 1 行にする（生成メンバーを '}' と同じ行に置くため）。コメントと改行は空白にし、
            /// 改行を含む文字列リテラルはエスケープした表記にする。
            /// </summary>
            /// <param name="original">エラーの位置に使う、書き換える前の節点（node は Visit したあとの木から外れた節点で、位置を持たない。#97）</param>
            private string Flatten(SyntaxNode node, SyntaxNode original)
            {
                // プリプロセッサ指令（#if・#region・#pragma など）と #if の無効な側は trivia なので、下で空白になり、
                // 有効な側のコードだけが残る（ソースは U# と同じシンボルで解析済み。#91）
                SyntaxNode flat = node.ReplaceTokens(
                    node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.StringLiteralToken) && t.Text.Contains("\n")),
                    (o, _) => SyntaxFactory.Literal(o.ValueText).WithTriviaFrom(o));
                flat = flat.ReplaceTrivia(flat.DescendantTrivia(descendIntoTrivia: false),
                    (o, _) => SourceMap.IsMarker(o) ? o : SyntaxFactory.Space);

                string text = flat.ToFullString().Trim();
                if (text.Contains("\n"))
                {
                    Error(original, Loc.T("普通のクラスのメソッドの中の、改行を含む補間文字列は未対応です", "Interpolated strings that contain a line break are not supported inside a plain class method"));
                    return "";
                }
                return text;
            }
        }
    }
}
