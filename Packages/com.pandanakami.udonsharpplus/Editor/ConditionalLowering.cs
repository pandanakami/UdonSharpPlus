using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace UdonSharpPlus
{
    /// <summary>
    /// [Conditional("SYMBOL")]（System.Diagnostics.ConditionalAttribute）を付けたメソッドの呼び出しを、C# と同じく、呼ぶ側でどのシンボルも
    /// 定義されていなければ、引数の評価ごと消す（Redmine #307）。UdonSharp は [Conditional] を見ず、呼び出しをそのまま残す。
    ///
    ///   [Conditional("DEBUG_LOG")] void Log(string s) { ... }
    ///   Log("x = " + x);        → {}（DEBUG_LOG がないとき）
    ///
    /// - 自分で書いたメソッドも、Unity・.NET のメソッド（UnityEngine.Debug.Assert の UNITY_ASSERTIONS、System.Diagnostics.Debug.WriteLine の
    ///   DEBUG など）も同じに扱う。override したメソッドは、元のメソッドに付いた [Conditional] を見る（C# と同じ）
    /// - シンボルは、U# がソースを読んだときのもの（tree.Options。エディタではエディタ用、アップロード用のビルドではプレイヤー用のアセンブリの定義に
    ///   COMPILER_UDONSHARP を足したもの）と、ファイルの中の #define / #undef
    /// - 呼び出しの受け手（a.Log() の a）・a?.Log() も一緒に消す。式の文・ラムダの式本体・=> の本体・for の初期化と増分の中の呼び出しを消す
    ///   （[Conditional] のメソッドは void なので、ほかの場所には書けない）
    /// - 行と列は変えない（消したところは {} と空白にする）
    /// - ほかの段より前に置く（あとの段には、消した呼び出しが届かない）
    /// </summary>
    internal static class ConditionalLowering
    {
        private const string AttributeName = "System.Diagnostics.ConditionalAttribute";

        public static List<SyntaxTree> Run(List<SyntaxTree> trees, IEnumerable<MetadataReference> references)
        {
            CSharpCompilation compilation = null;
            var result = new List<SyntaxTree>(trees.Count);
            foreach (SyntaxTree tree in trees)
            {
                SyntaxNode root = tree.GetRoot();
                var invocations = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => RemovalRoot(i) != null).ToList();
                if (invocations.Count == 0)
                {
                    result.Add(tree);
                    continue;
                }
                compilation = compilation ?? Compilations.For(trees, references);
                SemanticModel model = compilation.Model(tree);
                var defines = new Defines(tree);
                var removed = new List<SyntaxNode>();
                foreach (InvocationExpressionSyntax invocation in invocations)
                {
                    SyntaxNode target = RemovalRoot(invocation);
                    // 外側の呼び出しを消すなら、中の呼び出しはそれと一緒に消える
                    if (removed.Any(r => r.Span.Contains(target.Span)))
                        continue;
                    if (!(model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method))
                        continue;
                    List<string> symbols = ConditionalSymbols(method);
                    if (symbols == null || symbols.Any(s => defines.IsDefined(s, invocation.SpanStart)))
                        continue;
                    removed.RemoveAll(r => target.Span.Contains(r.Span));
                    removed.Add(target);
                }
                if (removed.Count == 0)
                {
                    result.Add(tree);
                    continue;
                }
                SourceText text = tree.GetText();
                var changes = removed.Select(r => Change(r, text)).OrderBy(c => c.Span.Start).ToList();
                result.Add(CSharpSyntaxTree.ParseText(text.WithChanges(changes).ToString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
            }
            return result;
        }

        /// <summary>
        /// 呼び出しを消すときに消す範囲（式の文・ラムダの式本体・=> の本体・for の初期化と増分の 1 つ）。消せる場所にない呼び出しは null。
        /// a?.Log() は、?. の式ごと消す
        /// </summary>
        private static SyntaxNode RemovalRoot(InvocationExpressionSyntax invocation)
        {
            SyntaxNode node = invocation;
            while (node.Parent is ConditionalAccessExpressionSyntax access && access.WhenNotNull == node)
                node = access;
            switch (node.Parent)
            {
                case ExpressionStatementSyntax statement:
                    return statement;
                case LambdaExpressionSyntax lambda when lambda.ExpressionBody == node:
                    return node;
                case ArrowExpressionClauseSyntax arrow when arrow.Expression == node:
                    return arrow;
                case ForStatementSyntax f when f.Incrementors.Contains(node) || f.Initializers.Contains(node):
                    return node;
                default:
                    return null;
            }
        }

        /// <summary>消す範囲を、同じ長さの {} と空白にする（改行は残す）</summary>
        private static TextChange Change(SyntaxNode target, SourceText text)
        {
            TextSpan span = target.Span;
            if (target is ArrowExpressionClauseSyntax arrow)
            {
                // void F() => Log(); → void F() {}（末尾の ; まで）
                SyntaxToken semicolon = arrow.Parent switch
                {
                    BaseMethodDeclarationSyntax m => m.SemicolonToken,
                    LocalFunctionStatementSyntax l => l.SemicolonToken,
                    AccessorDeclarationSyntax a => a.SemicolonToken,
                    _ => default,
                };
                if (!semicolon.IsKind(SyntaxKind.None) && !semicolon.IsMissing)
                    span = TextSpan.FromBounds(span.Start, semicolon.Span.End);
                return new TextChange(span, Blank(text.ToString(span), "{}"));
            }
            if (target.Parent is ForStatementSyntax f)
            {
                // for (; ; i++, Log(i)) → for (; ; i++         )。区切りの , も一緒に消す
                SeparatedSyntaxList<ExpressionSyntax> list = f.Incrementors.Contains(target) ? f.Incrementors : f.Initializers;
                int index = list.IndexOf((ExpressionSyntax)target);
                if (index > 0)
                    span = TextSpan.FromBounds(list.GetSeparator(index - 1).SpanStart, span.End);
                else if (list.SeparatorCount > 0)
                    span = TextSpan.FromBounds(span.Start, list.GetSeparator(0).Span.End);
                return new TextChange(span, Blank(text.ToString(span), ""));
            }
            // 式の文は {}、ラムダの式本体も {}（() => Log(x) → () => {}）
            return new TextChange(span, Blank(text.ToString(span), "{}"));
        }

        /// <summary>head のあとを空白で埋め、元と同じ長さにする（改行はそのまま）</summary>
        private static string Blank(string original, string head)
        {
            var sb = new StringBuilder(original.Length);
            sb.Append(head);
            for (int i = head.Length; i < original.Length; i++)
            {
                char c = original[i];
                sb.Append(c == '\n' || c == '\r' ? c : ' ');
            }
            return sb.ToString();
        }

        /// <summary>メソッドに付いた [Conditional] のシンボル（override は元のメソッドのもの）。付いていなければ null</summary>
        internal static List<string> ConditionalSymbols(IMethodSymbol method)
        {
            method = method.ReducedFrom ?? method;
            method = method.OriginalDefinition;
            var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            while (method.IsOverride && method.OverriddenMethod != null && seen.Add(method))
                method = method.OverriddenMethod.OriginalDefinition;
            List<string> symbols = null;
            foreach (AttributeData attribute in method.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != AttributeName)
                    continue;
                if (attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string s)
                    (symbols = symbols ?? new List<string>()).Add(s);
            }
            return symbols;
        }

        /// <summary>ファイルの、ある位置で定義されているシンボル（tree.Options と、その位置より前の、有効な #define / #undef）</summary>
        private sealed class Defines
        {
            private readonly HashSet<string> _options;
            private readonly List<(int Position, string Name, bool Define)> _directives = new List<(int, string, bool)>();

            public Defines(SyntaxTree tree)
            {
                _options = new HashSet<string>(((CSharpParseOptions)tree.Options).PreprocessorSymbolNames);
                foreach (SyntaxTrivia trivia in tree.GetRoot().DescendantTrivia())
                {
                    if (!(trivia.GetStructure() is DirectiveTriviaSyntax d) || !d.IsActive)
                        continue;
                    if (d is DefineDirectiveTriviaSyntax def)
                        _directives.Add((def.SpanStart, def.Name.ValueText, true));
                    else if (d is UndefDirectiveTriviaSyntax undef)
                        _directives.Add((undef.SpanStart, undef.Name.ValueText, false));
                }
            }

            public bool IsDefined(string name, int position)
            {
                bool defined = _options.Contains(name);
                foreach (var d in _directives)
                    if (d.Position < position && d.Name == name)
                        defined = d.Define;
                return defined;
            }
        }
    }
}
