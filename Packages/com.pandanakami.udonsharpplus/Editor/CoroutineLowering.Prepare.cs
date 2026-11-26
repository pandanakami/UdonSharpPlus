using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UdonSharpPlus
{
    internal static partial class CoroutineLowering
    {
        private const string WaitForSecondsRealtimeName = "UnityEngine.WaitForSecondsRealtime";
        private const string WaitUntilName = "UnityEngine.WaitUntil";
        private const string WaitWhileName = "UnityEngine.WaitWhile";

        /// <summary>
        /// コルーチンの下ごしらえ（#107）。ラムダを使う待ち方は、デリゲートの段がラムダを書き換える前に、ふつうの文にしておく。
        ///
        ///   yield return new WaitUntil(() => c);          → if (c) yield return null; else do yield return null; while (!(c));
        ///   yield return new WaitWhile(() => c);          → if (!(c)) yield return null; else do yield return null; while (c);
        ///   yield return new WaitForSecondsRealtime(t);   → { float __rt0 = 今 + (t); if (!(今 &lt; __rt0)) yield return null; else do yield return null; while (今 &lt; __rt0); }
        ///   WaitForSeconds w = new WaitForSeconds(t);     → float w = (float)(t);     yield return w;  → yield return new UnityEngine.WaitForSeconds(w);
        ///
        /// 普通の Unity と同じく、条件は yield のところで 1 回調べ、成り立っていても次のフレームまで待つ。成り立っていなければ、
        /// 次のフレームから毎フレーム調べる（Unity で測った結果。#107）
        /// </summary>
        public static List<SyntaxTree> Prepare(List<SyntaxTree> trees, InterfaceLowering.LoweringDiagnostics diagnostics, IEnumerable<MetadataReference> references)
        {
            CheckUnsupported(trees, diagnostics, references);
            if (!trees.Any(t => MayContain(t.GetRoot(), PrepareWords) && t.GetRoot().DescendantNodes().Any(n => (n is IdentifierNameSyntax id && IsWaitName(id.Identifier.ValueText))
                                                                       || n.IsKind(SyntaxKind.CoalesceExpression) || n.IsKind(SyntaxKind.CoalesceAssignmentExpression))))
                return trees;
            var compilation = Compilations.For(trees, references);
            var result = new List<SyntaxTree>(trees.Count);
            // 待つ型の using の別名（どのファイルのものも）。クラスと型の名前を、文字で選ぶのに使う（#203）
            var waitNames = new HashSet<string>(System.StringComparer.Ordinal) { "WaitUntil", "WaitWhile", "WaitForSecondsRealtime", "WaitForSeconds" };
            foreach (SyntaxTree tree in trees)
                foreach (UsingDirectiveSyntax u in tree.GetRoot().DescendantNodes(n => !(n is TypeDeclarationSyntax)).OfType<UsingDirectiveSyntax>())
                    if (u.Alias != null && u.Name.DescendantTokens().Any(tk => IsWaitName(tk.ValueText)))
                        waitNames.Add(u.Alias.Name.Identifier.ValueText);
            string[] words = waitNames.Concat(new[] { "yield", "??" }).ToArray();
            foreach (SyntaxTree tree in trees)
            {
                int temp = 0;   // 一時変数（メソッドの中のローカル変数）の番号は、ファイルごとに数える（変更分だけのコンパイルで結果が変わらないように。#204）
                SemanticModel model = compilation.Model(tree);
                Edits edits = null;
                foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(cls) is INamedTypeSymbol type) || !InterfaceLowering.IsUdonSharpBehaviour(type))
                        continue;
                    // 書き換えるのは、待つ型の名前・yield・?? のところだけ。どれも含まないクラスは見ない（#203）。
                    // 待つ型の値は、ほかのクラスのメンバーからも来るので、yield を含むクラスは見る
                    if (!MayContain(cls, words))
                        continue;
                    edits = edits ?? new Edits(tree.GetText());
                    new Preparer(model, cls, edits, diagnostics, waitNames).Run(ref temp);
                }
                result.Add(edits != null && edits.Any
                    ? CSharpSyntaxTree.ParseText(edits.Apply(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8)
                    : tree);
            }
            return result;
        }

        private static readonly string[] PrepareWords = { "WaitUntil", "WaitWhile", "WaitForSeconds", "??" };

        private static bool IsWaitType(string name) =>
            name == WaitForSecondsName || name == WaitForSecondsRealtimeName || name == WaitUntilName || name == WaitWhileName;

        private static bool IsWaitName(string name) =>
            name == "WaitUntil" || name == "WaitWhile" || name == "WaitForSecondsRealtime" || name == "WaitForSeconds";

        private sealed class Preparer
        {
            private const string Now = "UnityEngine.Time.realtimeSinceStartup";

            private readonly SemanticModel _model;
            private readonly ClassDeclarationSyntax _cls;
            private readonly Edits _edits;
            private readonly InterfaceLowering.LoweringDiagnostics _diagnostics;

            /// <summary>待つ型の名前と、その using の別名</summary>
            private readonly HashSet<string> _waitNames;

            public Preparer(SemanticModel model, ClassDeclarationSyntax cls, Edits edits, InterfaceLowering.LoweringDiagnostics diagnostics, HashSet<string> waitNames)
            {
                _waitNames = waitNames;
                _model = model;
                _cls = cls;
                _edits = edits;
                _diagnostics = diagnostics;
            }

            private string TypeName(SyntaxNode node) => _model.GetTypeInfo(node).Type?.ToDisplayString();

            public void Run(ref int temp)
            {
                var yields = new HashSet<ExpressionSyntax>();
                foreach (SyntaxNode node in OwnNodes(_cls))
                {
                    // WaitForSeconds・WaitForSecondsRealtime の型 → float（秒）
                    if (node is TypeSyntax type && type is NameSyntax && !(type.Parent is QualifiedNameSyntax) && !(type.Parent is MemberAccessExpressionSyntax)
                        && !(type.Parent is ObjectCreationExpressionSyntax) && (_waitNames.Contains(RightmostName((NameSyntax)type)) || type.IsVar))
                    {
                        string name = (_model.GetSymbolInfo(type).Symbol as INamedTypeSymbol)?.ToDisplayString();
                        if (name == WaitForSecondsName || name == WaitForSecondsRealtimeName)
                            _edits.Add(type.Span, "float");
                        else if (name == WaitUntilName || name == WaitWhileName)
                            Error(type, Loc.T("WaitUntil・WaitWhile を変数に入れて使うのは未対応です。yield return new WaitUntil(() => 条件) の形で書いてください", "Storing WaitUntil / WaitWhile in a variable is not supported. Write yield return new WaitUntil(() => condition)"));
                    }
                }

                // Coroutine・IEnumerator の c ?? d → ((c) != null ? (c) : (d))、c ??= d → c = (...)（あとの段が、番号の int の比べにする）。
                // ほかの段が書き換える前に、C# のまま置き換える（内側のものから）。左は 2 回読むので、呼び出し・代入・++ などを含むものはエラー
                foreach (ExpressionSyntax node in OwnNodes(_cls).OfType<ExpressionSyntax>()
                             .Where(n => (n.IsKind(SyntaxKind.CoalesceExpression) || n.IsKind(SyntaxKind.CoalesceAssignmentExpression)) && IsHandleName(TypeName(CoalesceLeft(n))))
                             .OrderByDescending(n => n.SpanStart).ToList())
                    Coalesce(node);

                // コルーチンのメソッドと、コルーチンのローカル関数（デリゲートの段がメソッドに移す。#174）
                var bodies = _cls.Members.OfType<MethodDeclarationSyntax>().Where(m => IsCoroutine(_model, m)).Select(m => (SyntaxNode)m.Body)
                    .Concat(OwnNodes(_cls).OfType<LocalFunctionStatementSyntax>().Where(l => l.Body != null && Yields(l.Body).Any()
                        && _model.GetDeclaredSymbol(l) is IMethodSymbol fn && fn.ReturnType.ToDisplayString() == EnumeratorName).Select(l => (SyntaxNode)l.Body));
                foreach (SyntaxNode body in bodies)
                    foreach (YieldStatementSyntax y in Yields(body).Where(y => y.IsKind(SyntaxKind.YieldReturnStatement)))
                    {
                        string code = Yield(y.Expression, ref temp);
                        if (code == null)
                            continue;
                        yields.Add(y.Expression);
                        string original = _edits.Take(y);
                        _edits.Add(y.Span, KeepLines(code, original));
                    }

                // yield return の外の new WaitForSeconds(t) → (float)(t)（変数に入れて使い回すもの）
                foreach (ObjectCreationExpressionSyntax create in OwnNodes(_cls).OfType<ObjectCreationExpressionSyntax>())
                {
                    if (!(create.Type is NameSyntax created) || !_waitNames.Contains(RightmostName(created)))
                        continue;
                    string name = TypeName(create);
                    if ((name == WaitForSecondsName || name == WaitForSecondsRealtimeName) && !yields.Contains(create) && create.ArgumentList?.Arguments.Count == 1
                        && !(create.Parent is YieldStatementSyntax))
                        _edits.Add(create.Span, $"(float)({_edits.Take(create.ArgumentList.Arguments[0].Expression)})");
                }
            }

            /// <summary>名前のいちばん右（UnityEngine.WaitForSeconds の WaitForSeconds）。型の問い合わせを、待つ型の名前のものだけにするため（#203）</summary>
            private static string RightmostName(NameSyntax name)
            {
                switch (name)
                {
                    case QualifiedNameSyntax q: return q.Right.Identifier.ValueText;
                    case AliasQualifiedNameSyntax a: return a.Name.Identifier.ValueText;
                    case SimpleNameSyntax s: return s.Identifier.ValueText;
                    default: return null;
                }
            }

            private void Error(SyntaxNode at, string message) => _diagnostics.Error(at.GetLocation(), message);

            private static bool IsHandleName(string name) => name == EnumeratorName || name == CoroutineName;

            private static ExpressionSyntax CoalesceLeft(ExpressionSyntax n) => n is BinaryExpressionSyntax b ? b.Left : ((AssignmentExpressionSyntax)n).Left;

            private void Coalesce(ExpressionSyntax node)
            {
                ExpressionSyntax left = CoalesceLeft(node);
                ExpressionSyntax right = node is BinaryExpressionSyntax b ? b.Right : ((AssignmentExpressionSyntax)node).Right;
                if (left.DescendantNodesAndSelf().Any(n => n is InvocationExpressionSyntax || n is AssignmentExpressionSyntax
                        || n is PrefixUnaryExpressionSyntax || n is PostfixUnaryExpressionSyntax))
                {
                    Error(left, Loc.T("Coroutine・IEnumerator の ?? ・ ??= の左には、変数・フィールド・要素を書いてください（メソッドの呼び出しなどは、変数に入れてから使ってください）",
                        "The left side of ?? / ??= on a Coroutine / IEnumerator must be a variable, field or element (store a method call in a variable first)"));
                    return;
                }
                string l = _edits.Take(left);
                string r = _edits.Take(right);
                string value = $"(({l}) != null ? ({l}) : ({r}))";
                string original = _edits.Take(node);
                _edits.Add(node.Span, KeepLines(node is AssignmentExpressionSyntax ? $"{l} = {value}" : value, original));
            }

            /// <summary>yield return の書き換え（書き換えないものは null）</summary>
            private string Yield(ExpressionSyntax value, ref int temp)
            {
                string type = TypeName(value);
                // yield return c ? A : B（待ち方の型のもの）→ if (c) { yield return A; } else { yield return B; }（A・B はそれぞれ書き換える）
                ExpressionSyntax inner = value;
                while (inner is ParenthesizedExpressionSyntax paren)
                    inner = paren.Expression;
                if (inner is ConditionalExpressionSyntax conditional && IsWaitType(type))
                {
                    string condition = _edits.Take(conditional.Condition);
                    string whenTrue = Yield(conditional.WhenTrue, ref temp) ?? $"yield return {_edits.Take(conditional.WhenTrue)};";
                    string whenFalse = Yield(conditional.WhenFalse, ref temp) ?? $"yield return {_edits.Take(conditional.WhenFalse)};";
                    return $"if ({condition}) {{ {whenTrue} }} else {{ {whenFalse} }}";
                }
                var create = value as ObjectCreationExpressionSyntax;
                if (type == WaitUntilName || type == WaitWhileName)
                {
                    string condition = create?.ArgumentList?.Arguments.Count == 1 ? Condition(create.ArgumentList.Arguments[0].Expression) : null;
                    if (condition == null)
                    {
                        if (create == null)
                            Error(value, Loc.T("WaitUntil・WaitWhile は yield return new WaitUntil(() => 条件) の形で書いてください", "Write WaitUntil / WaitWhile as yield return new WaitUntil(() => condition)"));
                        return null;
                    }
                    return type == WaitUntilName
                        ? $"if ({condition}) yield return null; else do yield return null; while (!({condition}));"
                        : $"if (!({condition})) yield return null; else do yield return null; while ({condition});";
                }
                if (type == WaitForSecondsRealtimeName)
                {
                    string seconds = create != null
                        ? (create.ArgumentList?.Arguments.Count == 1 ? _edits.Take(create.ArgumentList.Arguments[0].Expression) : null)
                        : _edits.Take(value);
                    if (seconds == null)
                        return null;
                    string due = $"__rt{temp++}";
                    return $"{{ float {due} = {Now} + ({seconds}); if (!({Now} < {due})) yield return null; else do yield return null; while ({Now} < {due}); }}";
                }
                if (type == WaitForSecondsName && create == null)
                    return $"yield return new UnityEngine.WaitForSeconds({_edits.Take(value)});";   // 変数に入れた WaitForSeconds（float になる）
                return null;
            }

            /// <summary>WaitUntil・WaitWhile に渡した条件の式（ラムダの式・メソッドの名前）。書けないものはエラーにして null</summary>
            private string Condition(ExpressionSyntax f)
            {
                if (f is ParenthesizedLambdaExpressionSyntax lambda && lambda.ParameterList.Parameters.Count == 0 && lambda.Body is ExpressionSyntax body)
                    return "(" + _edits.Take(body) + ")";
                if ((f is IdentifierNameSyntax || f is MemberAccessExpressionSyntax) && _model.GetSymbolInfo(f).Symbol is IMethodSymbol)
                    return _edits.Take(f) + "()";
                Error(f, Loc.T("WaitUntil・WaitWhile の条件は、() => 条件 の形のラムダか、メソッドの名前で書いてください", "Write the WaitUntil / WaitWhile condition as a lambda like () => condition, or a method name"));
                return null;
            }
        }
    }
}
