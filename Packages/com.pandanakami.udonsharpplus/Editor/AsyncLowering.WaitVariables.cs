using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace UdonSharpPlus
{
    internal static partial class AsyncLowering
    {
        /// <summary>
        /// UniTask の変数・フィールドに入れた UniTask の待ち（#312）。
        ///   var t = UniTask.Delay(500);  → var t = __uw_Foo_Delay((500) / 1000f);
        ///   _t = UniTask.WaitUntil(() => _ready, cancellationToken: token);  → _t = __uw_Foo_WaitUntilT(() => _ready, token);
        /// 待ちを包む async メソッド（__uw_クラス_種類。partial のクラスは、クラスの名前のあとに、その部分の印）をクラスに足し、その呼び出しに置き換える。以後は async メソッドの呼び出しを入れた変数と同じ
        /// （await t・WhenAll(t, ...)・WhenAny・Forget()・フィールド・async の呼び出しと混ぜて入れる）。入れたときに待ちを始めるので、
        /// WaitUntil・WaitWhile の条件は、await するまでのあいだも毎フレーム見る（本物の UniTask と同じく、1 フレームだけ成り立った条件も見逃さない）。
        /// 条件はラムダのまま Func&lt;bool&gt; で渡すので、ローカル変数・引数を使うラムダも書ける（デリゲートの段が書き換える）。
        /// 書けない形（TimeSpan の書き方・ignoreTimeScale が定数でない）は置き換えず、変数の段の「入れられるもの」のエラーにする
        /// </summary>
        private static List<SyntaxTree> WaitVariables(List<SyntaxTree> trees, CSharpCompilation compilation, out bool changed)
        {
            changed = false;
            var result = new List<SyntaxTree>(trees.Count);
            foreach (SyntaxTree tree in trees)
            {
                SyntaxNode root = tree.GetRoot();
                if (!CoroutineLowering.MayContain(root, Words))
                {
                    result.Add(tree);
                    continue;
                }
                SemanticModel model = null;
                var edits = new List<(int Start, int Length, string Text)>();
                foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(root))
                {
                    if (!CoroutineLowering.MayContain(cls, Words))
                        continue;
                    model = model ?? compilation.Model(tree);
                    if (!(model.GetDeclaredSymbol(cls) is INamedTypeSymbol type) || !InterfaceLowering.IsUdonSharpBehaviour(type))
                        continue;
                    var helpers = new SortedDictionary<string, string>(System.StringComparer.Ordinal);
                    // partial のクラスは、ほかの部分と足すメソッドの名前が重ならないよう、その部分の中身から作った印も付ける
                    // （ファイルの名前・番号は、変更分だけのコンパイルと全体のコンパイルで違うことがあるので使わない。#204）
                    string prefix = type.DeclaringSyntaxReferences.Length > 1
                        ? $"__uw_{cls.Identifier.ValueText}_{PartTag(cls)}_"
                        : $"__uw_{cls.Identifier.ValueText}_";
                    foreach (InvocationExpressionSyntax inv in cls.DescendantNodes(n => !(n is BaseTypeDeclarationSyntax b) || n == cls).OfType<InvocationExpressionSyntax>())
                    {
                        if (!IsStoredWait(inv, model) || !(model.GetSymbolInfo(inv).Symbol is IMethodSymbol method))
                            continue;
                        string call = WrapWait(inv, method, model, prefix, helpers);
                        if (call == null)
                            continue;
                        // 行を変えない（あとの行のエラー・実行時例外の位置を、元のソースに合わせる）
                        int lines = inv.ToString().Count(c => c == '\n') - call.Count(c => c == '\n');
                        if (lines > 0)
                            call = call.Insert(call.Length - 1, new string('\n', lines));
                        edits.Add((inv.SpanStart, inv.Span.Length, call));
                    }
                    if (helpers.Count > 0)
                        edits.Add((cls.CloseBraceToken.SpanStart, 0, " " + string.Concat(helpers.Values) + " "));
                }
                if (edits.Count == 0)
                {
                    result.Add(tree);
                    continue;
                }
                var text = new StringBuilder(root.ToFullString());
                foreach (var e in edits.OrderByDescending(e => e.Start))
                    text.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
                result.Add(CSharpSyntaxTree.ParseText(text.ToString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
                changed = true;
            }
            return result;
        }

        /// <summary>partial のクラスの 1 つの部分の印（宣言の文字の FNV-1a ハッシュを 16 進で。同じファイル・同じ中身なら同じ）</summary>
        private static string PartTag(ClassDeclarationSyntax cls)
        {
            uint hash = 2166136261;
            foreach (char c in cls.ToFullString())
                hash = (hash ^ c) * 16777619;
            return hash.ToString("x8");
        }

        /// <summary>UniTask の変数・フィールドの初期化子か、それへの代入の右辺に書いた、UniTask の待ち（#312）か</summary>
        private static bool IsStoredWait(InvocationExpressionSyntax inv, SemanticModel model)
        {
            if (!(inv.Expression is MemberAccessExpressionSyntax access) || !IsWaitName(access.Name.Identifier.ValueText))
                return false;
            SyntaxNode node = inv;
            while (node.Parent is ParenthesizedExpressionSyntax)
                node = node.Parent;
            ITypeSymbol target;
            if (node.Parent is EqualsValueClauseSyntax eq && eq.Parent is VariableDeclaratorSyntax v)
                target = (model.GetDeclaredSymbol(v) as ILocalSymbol)?.Type ?? (model.GetDeclaredSymbol(v) as IFieldSymbol)?.Type;
            else if (node.Parent is AssignmentExpressionSyntax a && a.IsKind(SyntaxKind.SimpleAssignmentExpression) && a.Right == node)
                target = model.GetTypeInfo(a.Left).Type;
            else
                return false;
            if (target?.OriginalDefinition.ToDisplayString() != UniTaskName)
                return false;
            return model.GetSymbolInfo(inv).Symbol is IMethodSymbol m && IsGroupableWait(m);
        }

        private static bool IsWaitName(string name) =>
            name == "Yield" || name == "NextFrame" || name == "DelayFrame" || name == "Delay" || name == "WaitUntil" || name == "WaitWhile";

        /// <summary>
        /// 待ちを包む async メソッドの呼び出し（書けない形は null）。メソッドは helpers に足す（同じ種類は 1 つ）。
        /// トークンを渡したもの（止まらないトークンは渡さないのと同じ）は、トークンを受け取る別のメソッド（名前の最後に T）にする
        /// </summary>
        private static string WrapWait(InvocationExpressionSyntax inv, IMethodSymbol method, SemanticModel model, string prefix, IDictionary<string, string> helpers)
        {
            var args = new Dictionary<string, ExpressionSyntax>();
            for (int i = 0; i < inv.ArgumentList.Arguments.Count; i++)
            {
                ArgumentSyntax arg = inv.ArgumentList.Arguments[i];
                string parameterName = arg.NameColon?.Name.Identifier.ValueText ?? (i < method.Parameters.Length ? method.Parameters[i].Name : null);
                if (parameterName != null)
                    args[parameterName] = arg.Expression;
            }
            ExpressionSyntax token = args.Values.FirstOrDefault(e => model.GetTypeInfo(e).ConvertedType?.ToDisplayString() == CancellationTokenName);
            if (token != null && IsNeverCancelled(token, model))
                token = null;

            const string unitask = "global::Cysharp.Threading.Tasks.UniTask";
            string kind, parameter = null, wait, value = null;
            switch (method.Name)
            {
                case "Yield":
                case "NextFrame":
                    kind = "NextFrame";
                    wait = $"{unitask}.NextFrame({{0}})";
                    break;
                case "DelayFrame":
                    if (!args.TryGetValue("delayFrameCount", out ExpressionSyntax count))
                        return null;
                    kind = "DelayFrame";
                    parameter = "int n";
                    value = count.ToFullString().Trim();
                    wait = $"{unitask}.DelayFrame(n{{1}})";
                    break;
                case "Delay":
                {
                    string seconds = StoredSeconds(args, model);
                    bool? realtime = StoredRealtime(args, model);
                    if (seconds == null || realtime == null)
                        return null;
                    kind = realtime.Value ? "DelayRealtime" : "Delay";
                    parameter = "float s";
                    value = seconds;
                    wait = $"{unitask}.Delay(global::System.TimeSpan.FromSeconds(s)" + (realtime.Value ? ", ignoreTimeScale: true" : "") + "{1})";
                    break;
                }
                default:
                    if (!args.TryGetValue("predicate", out ExpressionSyntax predicate))
                        return null;
                    kind = method.Name;
                    parameter = "global::System.Func<bool> p";
                    value = predicate.ToFullString().Trim();
                    wait = $"{unitask}.{method.Name}(() => p(){{1}})";
                    break;
            }
            string name = prefix + kind + (token != null ? "T" : "");
            if (!helpers.ContainsKey(name))
            {
                var parameters = new List<string>();
                if (parameter != null)
                    parameters.Add(parameter);
                if (token != null)
                    parameters.Add($"global::{CancellationTokenName} token");
                string body = string.Format(wait, token != null ? "token" : "", token != null ? ", cancellationToken: token" : "");
                helpers[name] = $"private async {unitask} {name}({string.Join(", ", parameters)}) {{ await {body}; }} ";
            }
            var values = new List<string>();
            if (value != null)
                values.Add(value);
            if (token != null)
                values.Add(token.ToFullString().Trim());
            return $"{name}({string.Join(", ", values)})";
        }

        /// <summary>UniTask.Delay の時間を秒の式にする（ミリ秒の int、または TimeSpan.FromSeconds・FromMilliseconds・FromMinutes）。書けない形は null</summary>
        private static string StoredSeconds(Dictionary<string, ExpressionSyntax> args, SemanticModel model)
        {
            if (args.TryGetValue("millisecondsDelay", out ExpressionSyntax ms))
                return $"({ms.ToFullString().Trim()}) / 1000f";
            if (!args.TryGetValue("delayTimeSpan", out ExpressionSyntax span))
                return null;
            if (span is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax access && call.ArgumentList.Arguments.Count == 1
                && model.GetSymbolInfo(call).Symbol is IMethodSymbol m && m.ContainingType.ToDisplayString() == "System.TimeSpan")
            {
                string x = call.ArgumentList.Arguments[0].Expression.ToFullString().Trim();
                switch (access.Name.Identifier.ValueText)
                {
                    case "FromSeconds": return $"(float)({x})";
                    case "FromMilliseconds": return $"({x}) / 1000f";
                    case "FromMinutes": return $"({x}) * 60f";
                }
            }
            return null;
        }

        /// <summary>UniTask.Delay が timeScale に左右されないか（ignoreTimeScale・DelayType）。定数で書いていなければ null</summary>
        private static bool? StoredRealtime(Dictionary<string, ExpressionSyntax> args, SemanticModel model)
        {
            bool realtime = false;
            if (args.TryGetValue("ignoreTimeScale", out ExpressionSyntax ignore))
            {
                Optional<object> value = model.GetConstantValue(ignore);
                if (!value.HasValue || !(value.Value is bool b))
                    return null;
                realtime = b;
            }
            if (args.TryGetValue("delayType", out ExpressionSyntax type))
            {
                string field = (model.GetSymbolInfo(type).Symbol as IFieldSymbol)?.Name;
                if (field == null)
                    return null;
                realtime = field != "DeltaTime";
            }
            return realtime;
        }

        /// <summary>止まらないトークン（default・CancellationToken.None・destroyCancellationToken・GetCancellationTokenOnDestroy()）か</summary>
        private static bool IsNeverCancelled(ExpressionSyntax e, SemanticModel model)
        {
            while (e is ParenthesizedExpressionSyntax p)
                e = p.Expression;
            if (e is DefaultExpressionSyntax || e.IsKind(SyntaxKind.DefaultLiteralExpression))
                return true;
            if (e is InvocationExpressionSyntax call)
                return model.GetSymbolInfo(call).Symbol?.Name == "GetCancellationTokenOnDestroy";
            string name = (e as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText ?? (e as IdentifierNameSyntax)?.Identifier.ValueText;
            return name == "None" && model.GetTypeInfo(e).Type?.ToDisplayString() == CancellationTokenName || name == "destroyCancellationToken";
        }
    }
}
