using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UdonSharpPlus
{
    /// <summary>
    /// U# と関係のない型の中身を空にして、U# に渡す（Redmine #267）。
    ///
    /// 対象は、UdonSharpBehaviour でも「U# から使う普通のクラス」でもない型：MonoBehaviour・ScriptableObject・エディタ用クラスなど
    /// （ソースの外のクラスを継承したクラス）、struct、record（#274）、U# から使わない普通のクラス（static クラスも）。
    /// これらは Udon にならず、U# は宣言（型・メンバー）を型を調べるのに使うだけ。U# が C# として実際に走らせるのは
    /// UdonSharpBehaviour のフィールドの初期化子だけで（AssembleProgram）、そこから届く普通のクラスは「U# から使う」側に入り、
    /// MonoBehaviour・ScriptableObject・struct は UdonSharpBehaviour の中で使えない（エラー）ので、中身を空にしても変わらない。
    ///
    /// 中身を残すと、Plus の書き換えの段・検査がそこにも掛かり、U# でも使う型（インタフェース・普通のクラス・List・タプル）が
    /// U# 向けの形に書き換わることで、C# として正しいコードが通らなくなる（#249・#264〜#266）。
    ///
    /// 空にするもの：メソッド・コンストラクタ・デストラクタ・演算子・アクセサーの本体（throw null にする）、
    /// const 以外のフィールド・自動実装プロパティ・イベントの初期化子。宣言（名前・型・引数・基底の一覧・属性）は残す。
    /// 行数は変えない（書き換えの段と位置の対応は、行で行うため）
    ///
    /// U# から使う普通のクラスも、汎用クラスの段で UdonSharpBehaviour の中に写したあと、元の宣言の中身を空にする（#268。StubUsedPlainClasses）
    /// </summary>
    internal static class NonUdonStubs
    {
        /// <summary>中身を空にした型の、tree ごとの行の範囲。この中で出た Plus のエラー・警告は出さない</summary>
        internal sealed class Ranges
        {
            private readonly Dictionary<int, List<(int Start, int End)>> _byTree = new Dictionary<int, List<(int Start, int End)>>();
            private readonly Dictionary<string, int> _treeOfPath = new Dictionary<string, int>(System.StringComparer.Ordinal);

            /// <summary>空にした型の宣言（tree の番号・名前・宣言の最初の行）。最後に、元のソースの宣言を空にしたものに置き換える</summary>
            internal readonly List<(int Tree, string Name, int Line)> Declarations = new List<(int Tree, string Name, int Line)>();

            public void Add(int tree, TypeDeclarationSyntax node)
            {
                FileLinePositionSpan span = node.SyntaxTree.GetLineSpan(node.Span);
                if (!_byTree.TryGetValue(tree, out var list))
                    _byTree[tree] = list = new List<(int Start, int End)>();
                list.Add((span.StartLinePosition.Line, span.EndLinePosition.Line));
                if (!string.IsNullOrEmpty(node.SyntaxTree.FilePath))
                    _treeOfPath[node.SyntaxTree.FilePath] = tree;
                if (!Declarations.Contains((tree, node.Identifier.ValueText, span.StartLinePosition.Line)))
                    Declarations.Add((tree, node.Identifier.ValueText, span.StartLinePosition.Line));
            }

            /// <summary>位置が、中身を空にした型の中か（書き換えでは行数を変えないので、tree の番号と行で比べる）</summary>
            public bool Contains(Location location)
            {
                if (location == null || !location.IsInSource || _byTree.Count == 0)
                    return false;
                // 印（段が生成したコードに置く、元の位置の記録）があれば、元の位置で比べる（Report と同じ）
                int tree, line;
                SourceMap.Entry entry = SourceMap.Find(location);
                if (entry != null)
                {
                    tree = entry.TreeIndex;
                    line = entry.Line;
                }
                else
                {
                    // 段の中で作り直した tree（登録していないもの）の位置は、ファイルのパスで引く
                    tree = SourceMap.TreeIndex(location.SourceTree);
                    if (tree < 0 && !_treeOfPath.TryGetValue(location.SourceTree.FilePath ?? "", out tree))
                        return false;
                    line = location.GetLineSpan().StartLinePosition.Line;
                }
                return _byTree.TryGetValue(tree, out var list) && list.Any(r => r.Start <= line && line <= r.End);
            }
        }

        /// <summary>
        /// 最初の段の前に、MonoBehaviour などと struct の中身を空にする。これらは書き換えの段にも検査にも入らない
        /// （宣言は残るので、段が宣言に出したエラーは、呼んだ側が ranges で落とす）
        /// </summary>
        /// <param name="reachable">UdonSharpBehaviour から届く普通のクラスの型タグ（ClassLowering.ReachableTags）。ここにない普通のクラスも空にする</param>
        public static List<SyntaxTree> StubOtherTypes(List<SyntaxTree> trees, IEnumerable<MetadataReference> references, HashSet<string> reachable, Ranges ranges)
        {
            if (!trees.Any(MayHaveOtherTypes))
                return trees;

            CSharpCompilation compilation = Compilations.For(trees, references);
            var result = new List<SyntaxTree>(trees);
            for (int i = 0; i < trees.Count; i++)
            {
                SyntaxTree tree = trees[i];
                if (!MayHaveOtherTypes(tree))
                    continue;
                SemanticModel model = compilation.Model(tree);
                var others = new HashSet<TypeDeclarationSyntax>(TypeDeclarations.Of<TypeDeclarationSyntax>(tree.GetRoot()).Where(d => IsOtherType(d, model, reachable)));
                // 入れ子の型は、外の型と一緒に空にする
                var targets = others.Where(d => !d.Ancestors().OfType<TypeDeclarationSyntax>().Any(others.Contains)).ToList();
                result[i] = Replace(tree, targets, i, ranges);
            }
            return result;
        }

        /// <summary>
        /// 汎用クラスの段のあとに、U# から使わない普通のクラスの中身を空にする。
        /// declarations は汎用クラスの段が見た普通のクラスの宣言（tree の番号・宣言の最初の行・名前・型タグ）。tree の行数は段の間で変わらない
        /// </summary>
        public static List<SyntaxTree> StubUnusedPlainClasses(List<SyntaxTree> trees, IReadOnlyList<SyntaxTree> original,
            IEnumerable<(int Tree, int Line, string Name, string Tag)> declarations, HashSet<string> usedClasses, Ranges ranges) =>
            StubPlainClasses(trees, original, declarations.Where(d => !usedClasses.Contains(d.Tag)), ranges);

        /// <summary>
        /// 汎用クラスの段のあとに、U# から使う普通のクラスの元の宣言の中身を空にする（#268）。
        /// 中身は、使う UdonSharpBehaviour の中に写したもの（__cls_… のメソッド）が Udon になり、元の宣言の中身はどこからも呼ばれない。
        /// 残すと、ほかの段が途中まで書き換えた形（タプルのクラスなど）のまま C# としてコンパイルされ、U# の側の形
        /// （UdonSharpBehaviour の List は DataList、タプルの戻り値は object[]）と合わずに通らない。
        /// 宣言は今の（書き換えた）宣言のまま残す。検査のエラーは写しと元の宣言で出ているので、範囲には入れない（エラーは落とさない）
        /// </summary>
        public static List<SyntaxTree> StubUsedPlainClasses(List<SyntaxTree> trees, IReadOnlyList<SyntaxTree> original,
            IEnumerable<(int Tree, int Line, string Name, string Tag)> declarations, HashSet<string> usedClasses) =>
            StubPlainClasses(trees, original, declarations.Where(d => usedClasses.Contains(d.Tag)), null);

        private static List<SyntaxTree> StubPlainClasses(List<SyntaxTree> trees, IReadOnlyList<SyntaxTree> original,
            IEnumerable<(int Tree, int Line, string Name, string Tag)> declarations, Ranges ranges)
        {
            var result = new List<SyntaxTree>(trees);
            foreach (var group in declarations.Where(d => d.Tree >= 0 && d.Tree < trees.Count && d.Tree < original.Count).GroupBy(d => d.Tree))
            {
                SyntaxTree tree = trees[group.Key];
                var all = TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()).ToList();
                var source = TypeDeclarations.Of<ClassDeclarationSyntax>(original[group.Key].GetRoot()).ToList();
                var found = new HashSet<TypeDeclarationSyntax>();
                foreach (var d in group)
                {
                    // 使わないクラスでは、段が生成したクラス（タプル・デリゲートの呼び出しなど。1 行で、ほかのコードと同じ行に置く）は空にしない。
                    // 範囲に入れると、同じ行のエラーまで落ちるため。元のソースにある宣言だけ。
                    // 使うクラス（ranges が null）では、ジェネリッククラスの写し（中身はユーザーのコード）も空にする（範囲には入れない）。
                    // 段が U# の形で作るクラス（__dlg_…・__Tuple_… など。名前が __ で始まる）は、型がそろっているので残す
                    if (!source.Any(c => !(c.Parent is TypeDeclarationSyntax) && Matches(c, d.Name, d.Line))
                        && (ranges != null || d.Name.StartsWith("__", System.StringComparison.Ordinal)))
                        continue;
                    ClassDeclarationSyntax target = all.FirstOrDefault(c =>
                        c.Identifier.ValueText == d.Name && c.GetLocation().GetLineSpan().StartLinePosition.Line == d.Line);
                    // 入れ子のクラスは、外の型と一緒に扱う（使うクラスの中の入れ子は、外の型の検査でエラーにするので残す）
                    if (target != null && !(target.Parent is TypeDeclarationSyntax))
                        found.Add(target);
                }
                var targets = found.Where(d => !d.Ancestors().OfType<TypeDeclarationSyntax>().Any(found.Contains)).ToList();
                result[group.Key] = Replace(tree, targets, group.Key, ranges);
            }
            return result;
        }

        /// <summary>
        /// 書き換えの段のあと、空にした型の宣言を、元のソースの宣言を空にしたものに置き換える。
        /// 中身は空でも、宣言には段の書き換え（基底の一覧のインタフェースを object にする、ジェネリックメソッドを写しに分ける、
        /// フィールドの型を U# 向けにする、など）が残り、元の C# と合わなくなるため。
        /// 元のソースにない宣言（段が作ったタプルのクラスなど）は、今の宣言のまま
        /// </summary>
        public static List<SyntaxTree> RestoreDeclarations(List<SyntaxTree> trees, IReadOnlyList<SyntaxTree> original, Ranges ranges)
        {
            var result = new List<SyntaxTree>(trees);
            var restored = new List<TypeDeclarationSyntax>();
            foreach (var group in ranges.Declarations.Where(d => d.Tree >= 0 && d.Tree < trees.Count && d.Tree < original.Count).GroupBy(d => d.Tree))
            {
                SyntaxTree tree = trees[group.Key];
                var current = TypeDeclarations.Of<TypeDeclarationSyntax>(tree.GetRoot()).ToList();
                var source = TypeDeclarations.Of<TypeDeclarationSyntax>(original[group.Key].GetRoot()).ToList();
                var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
                foreach (var d in group)
                {
                    TypeDeclarationSyntax target = current.FirstOrDefault(c => Matches(c, d.Name, d.Line));
                    TypeDeclarationSyntax from = source.FirstOrDefault(c => Matches(c, d.Name, d.Line));
                    if (target != null && from != null && target.Kind() == from.Kind())
                        replacements[target] = from;
                }
                // 入れ子の型は、外の型と一緒に置き換わる
                var outer = replacements.Keys.Where(k => !k.Ancestors().Any(replacements.ContainsKey)).ToList();
                if (outer.Count == 0)
                    continue;
                restored.AddRange(outer.Select(o => (TypeDeclarationSyntax)replacements[o]));
                SyntaxNode newRoot = tree.GetRoot().ReplaceNodes(outer, (o, _) => new Stubber().Visit(replacements[o]));
                result[group.Key] = CSharpSyntaxTree.ParseText(newRoot.ToFullString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8);
            }
            return AddRemovedGenericTemplates(result, original, restored);
        }

        /// <summary>
        /// 元に戻した宣言が使うジェネリックの型（Box&lt;int&gt;）のうち、ジェネリクスの段が宣言を消したもの（写しだけが残る）を、
        /// 中身を空にして 1 行で、元の宣言の最後の行の頭に戻す（行数は変えない。写しも同じ行にある）。戻した型の宣言が使うものも、たどって戻す
        /// </summary>
        private static List<SyntaxTree> AddRemovedGenericTemplates(List<SyntaxTree> trees, IReadOnlyList<SyntaxTree> original, List<TypeDeclarationSyntax> restored)
        {
            var names = new HashSet<string>(restored.SelectMany(GenericNamesIn));
            if (names.Count == 0)
                return trees;

            // 元のソースのジェネリックの型の宣言（入れ子でないもの）で、今の tree から消えているもの
            var templates = new List<(int Tree, TypeDeclarationSyntax Decl)>();
            for (int i = 0; i < original.Count && i < trees.Count; i++)
            {
                var present = new HashSet<(string, int)>(TypeDeclarations.Of<TypeDeclarationSyntax>(trees[i].GetRoot())
                    .Where(d => d.TypeParameterList != null).Select(d => (d.Identifier.ValueText, d.TypeParameterList.Parameters.Count)));
                foreach (TypeDeclarationSyntax d in TypeDeclarations.Of<TypeDeclarationSyntax>(original[i].GetRoot()))
                    if (d.TypeParameterList != null && !d.Ancestors().OfType<TypeDeclarationSyntax>().Any()
                        && !present.Contains((d.Identifier.ValueText, d.TypeParameterList.Parameters.Count)))
                        templates.Add((i, d));
            }

            var added = new HashSet<TypeDeclarationSyntax>();
            var pending = new Queue<string>(names);
            while (pending.Count > 0)
            {
                string name = pending.Dequeue();
                foreach (var t in templates.Where(t => t.Decl.Identifier.ValueText == name && added.Add(t.Decl)))
                    foreach (string n in GenericNamesIn(t.Decl))
                        if (names.Add(n))
                            pending.Enqueue(n);
            }
            if (added.Count == 0)
                return trees;

            var result = new List<SyntaxTree>(trees);
            foreach (var group in templates.Where(t => added.Contains(t.Decl)).GroupBy(t => t.Tree))
            {
                SyntaxTree tree = result[group.Key];
                var text = tree.GetText();
                // 同じ行に入れるものは 1 つにまとめ、行の順に並べる（TextChange は重ならず、位置の順でなければならない）
                var changes = group
                    .Select(t => (Line: t.Decl.SyntaxTree.GetLineSpan(t.Decl.Span).EndLinePosition.Line, Text: OneLine(new Stubber().Visit(t.Decl)) + " "))
                    .Where(c => c.Line < text.Lines.Count)
                    .GroupBy(c => c.Line)
                    .OrderBy(g => g.Key)
                    .Select(g => new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(text.Lines[g.Key].Start, 0), string.Concat(g.Select(c => c.Text))));
                result[group.Key] = CSharpSyntaxTree.ParseText(text.WithChanges(changes).ToString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8);
            }
            return result;
        }

        /// <summary>宣言（中身を空にしたもの）が使うジェネリックの型の名前</summary>
        private static IEnumerable<string> GenericNamesIn(TypeDeclarationSyntax decl) =>
            new Stubber().Visit(decl).DescendantNodes().OfType<GenericNameSyntax>().Select(g => g.Identifier.ValueText);

        /// <summary>改行・コメントを含まない 1 行にする（トークンを空白でつなぐ）</summary>
        private static string OneLine(SyntaxNode node) => string.Join(" ", node.DescendantTokens().Select(t => t.Text));

        private static bool Matches(TypeDeclarationSyntax d, string name, int line) =>
            d.Identifier.ValueText == name && d.SyntaxTree.GetLineSpan(d.Span).StartLinePosition.Line == line;

        private static bool MayHaveOtherTypes(SyntaxTree tree) =>
            TypeDeclarations.Of<TypeDeclarationSyntax>(tree.GetRoot()).Any(d => d is StructDeclarationSyntax || d is ClassDeclarationSyntax || d is RecordDeclarationSyntax);

        /// <summary>
        /// struct か、UdonSharpBehaviour でも普通のクラスでもないクラス（ソースの外のクラスを継承したもの。属性は除く）か、
        /// UdonSharpBehaviour から届かない普通のクラス
        /// </summary>
        private static bool IsOtherType(TypeDeclarationSyntax decl, SemanticModel model, HashSet<string> reachable)
        {
            // 入れ子の型は、外の型と一緒に扱う（UdonSharpBehaviour・使うクラスの中の型は、外の型の検査でエラーにするので残す）
            if (decl.Parent is TypeDeclarationSyntax)
                return false;
            // record も Udon にならない（U# でも未対応。#274）。書き換えの段は class の宣言だけを扱うので、中身が残ると段の中で落ちる
            if (decl is StructDeclarationSyntax || decl is RecordDeclarationSyntax)
                return true;
            if (!(decl is ClassDeclarationSyntax))
                return false;
            if (!(model.GetDeclaredSymbol(decl) is INamedTypeSymbol symbol) || symbol.TypeKind != TypeKind.Class
                || InterfaceLowering.IsUdonSharpBehaviour(symbol) || InterfaceLowering.IsUdonSharpLibrary(symbol))
                return false;
            if (ClassLowering.IsPlainClass(symbol))
                return reachable != null && !reachable.Contains(ClassLowering.TagOf(symbol));
            // 属性は、U# がリフレクションで作ることがある（フィールドの属性を読む）ので、中身を残す
            return !IsAttribute(symbol);
        }

        private static bool IsAttribute(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol t = type.BaseType; t != null; t = t.BaseType)
                if (t.ToDisplayString() == "System.Attribute")
                    return true;
            return false;
        }

        private static SyntaxTree Replace(SyntaxTree tree, List<TypeDeclarationSyntax> targets, int treeIndex, Ranges ranges)
        {
            if (targets.Count == 0)
                return tree;
            if (ranges != null)
                foreach (TypeDeclarationSyntax t in targets)
                    ranges.Add(treeIndex, t);
            SyntaxNode newRoot = tree.GetRoot().ReplaceNodes(targets, (original, _) => new Stubber().Visit(original));
            return CSharpSyntaxTree.ParseText(newRoot.ToFullString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8);
        }

        /// <summary>型の宣言の中身を空にする（入れ子の型も）。元のノードを訪ねるので、行数は KeepLineCount で元に合わせる</summary>
        private sealed class Stubber : CSharpSyntaxRewriter
        {
            private static readonly BlockSyntax ThrowBlock = (BlockSyntax)SyntaxFactory.ParseStatement("{ throw null; }");
            private static readonly ExpressionSyntax ThrowExpression = SyntaxFactory.ParseExpression("throw null");

            public override SyntaxNode VisitMethodDeclaration(MethodDeclarationSyntax node) => StubMember(node);
            public override SyntaxNode VisitConstructorDeclaration(ConstructorDeclarationSyntax node) => StubMember(node);
            public override SyntaxNode VisitDestructorDeclaration(DestructorDeclarationSyntax node) => StubMember(node);
            public override SyntaxNode VisitOperatorDeclaration(OperatorDeclarationSyntax node) => StubMember(node);
            public override SyntaxNode VisitConversionOperatorDeclaration(ConversionOperatorDeclarationSyntax node) => StubMember(node);

            public override SyntaxNode VisitAccessorDeclaration(AccessorDeclarationSyntax node)
            {
                var result = node;
                if (node.Body != null)
                    result = result.WithBody(Block(node.Body));
                if (node.ExpressionBody != null)
                    result = result.WithExpressionBody(Arrow(node.ExpressionBody));
                // 足りない行は、プロパティのうしろではなく、このアクセサーのうしろに足す。プロパティのうしろだと、アクセサーより後ろの行
                // （次のアクセサー・プロパティの閉じ括弧）が上にずれ、元の行と書き換えたあとの行の長さが合わなくなる。U# のエラーの列は、
                // 書き換えたあとの行の長さで切られるので、getter の中のエラーが文の頭より前を指していた（#287）
                return ReferenceEquals(result, node) ? node : SourceMap.KeepLineCount(result, node);
            }

            public override SyntaxNode VisitPropertyDeclaration(PropertyDeclarationSyntax node)
            {
                var result = (PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node);
                if (result.ExpressionBody != null)
                    result = result.WithExpressionBody(Arrow(result.ExpressionBody));
                // 「= 値;」を外す。「;」のうしろの改行などは、残る最後のトークン（アクセサーの「}」）に移す
                if (result.Initializer != null)
                    result = result.WithInitializer(null).WithSemicolonToken(default).WithTrailingTrivia(result.SemicolonToken.TrailingTrivia);
                return SourceMap.KeepLineCount(result, node);
            }

            public override SyntaxNode VisitIndexerDeclaration(IndexerDeclarationSyntax node)
            {
                var result = (IndexerDeclarationSyntax)base.VisitIndexerDeclaration(node);
                if (result.ExpressionBody != null)
                    result = result.WithExpressionBody(Arrow(result.ExpressionBody));
                return SourceMap.KeepLineCount(result, node);
            }

            public override SyntaxNode VisitEventDeclaration(EventDeclarationSyntax node) =>
                SourceMap.KeepLineCount((EventDeclarationSyntax)base.VisitEventDeclaration(node), node);

            public override SyntaxNode VisitFieldDeclaration(FieldDeclarationSyntax node)
            {
                if (node.Modifiers.Any(SyntaxKind.ConstKeyword))
                    return node;
                return SourceMap.KeepLineCount(node.WithDeclaration(WithoutInitializers(node.Declaration)), node);
            }

            public override SyntaxNode VisitEventFieldDeclaration(EventFieldDeclarationSyntax node) =>
                SourceMap.KeepLineCount(node.WithDeclaration(WithoutInitializers(node.Declaration)), node);

            private static VariableDeclarationSyntax WithoutInitializers(VariableDeclarationSyntax declaration) =>
                declaration.WithVariables(SyntaxFactory.SeparatedList(
                    declaration.Variables.Select(v => v.WithInitializer(null)), declaration.Variables.GetSeparators()));

            private static SyntaxNode StubMember(BaseMethodDeclarationSyntax node)
            {
                BaseMethodDeclarationSyntax result = node;
                if (node.Body != null)
                    result = result.WithBody(Block(node.Body));
                if (node.ExpressionBody != null)
                    result = result.WithExpressionBody(Arrow(node.ExpressionBody));
                return ReferenceEquals(result, node) ? node : SourceMap.KeepLineCount(result, node);
            }

            private static BlockSyntax Block(BlockSyntax body) =>
                ThrowBlock.WithLeadingTrivia(body.GetLeadingTrivia()).WithTrailingTrivia(KeepWidth(ThrowBlock, body).AddRange(body.GetTrailingTrivia()));

            private static ArrowExpressionClauseSyntax Arrow(ArrowExpressionClauseSyntax arrow) =>
                arrow.WithExpression(ThrowExpression.WithLeadingTrivia(arrow.Expression.GetLeadingTrivia())
                    .WithTrailingTrivia(KeepWidth(ThrowExpression, arrow.Expression).AddRange(arrow.Expression.GetTrailingTrivia())));

            /// <summary>
            /// 空にした本体が、元の本体の最初の行より短ければ、その差の空白（行を元の長さ以上に保つ）。U# のエラーの位置は、元の行・列を
            /// 書き換えたあとの同じ行に当てはめ、列は行の長さで切るので、1 行のメソッドの中のエラーが行の途中を指していた（#287）
            /// </summary>
            private static SyntaxTriviaList KeepWidth(SyntaxNode replacement, SyntaxNode original)
            {
                if (original.SyntaxTree == null)
                    return SyntaxFactory.TriviaList();
                var text = original.SyntaxTree.GetText();
                int firstLineEnd = text.Lines.GetLineFromPosition(original.SpanStart).End;
                int width = System.Math.Min(original.Span.End, firstLineEnd) - original.SpanStart;
                int missing = width - replacement.Span.Length;
                return missing > 0 ? SyntaxFactory.TriviaList(SyntaxFactory.Whitespace(new string(' ', missing))) : SyntaxFactory.TriviaList();
            }
        }
    }
}
