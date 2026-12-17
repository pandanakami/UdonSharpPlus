using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Edits = UdonSharpPlus.CoroutineLowering.Edits;

namespace UdonSharpPlus
{
    /// <summary>
    /// UniTask の async / await（Redmine #207）。UdonSharpBehaviour の async メソッドを、コルーチン（#107・#174）にふつうの C# で書き換え、
    /// あとの動き（状態機械・待つ処理・停止・デバッグ情報）はコルーチンの段に任せる。コルーチンの下ごしらえ（Prepare）より前に置く。
    ///
    ///   async UniTask Foo(int n) { A; await UniTask.Delay(500); B; }
    ///     → System.Collections.IEnumerator Foo(int n) { A; yield return new UnityEngine.WaitForSeconds((500) / 1000f); B; yield break; }
    ///   Foo(3); / Foo(3).Forget();        → StartCoroutine(Foo(3));
    ///   await Foo(3);（async の中）         → yield return Foo(3);（子のコルーチンを待つ）
    ///   await UniTask.Yield() / NextFrame() → yield return null;
    ///   await UniTask.DelayFrame(n)         → for (...) yield return null;（n フレーム。0 は Yield と同じで 1 フレーム）
    ///   await UniTask.WaitUntil(f) / WaitWhile(f) → yield return new UnityEngine.WaitUntil(f) / WaitWhile(f)
    ///   async void Start() / override async void Interact() など、Udon がイベント名で呼ぶもの
    ///     → void Start() { StartCoroutine(__async_X_Start()); } private IEnumerator __async_X_Start()
    ///
    /// UniTask を使わないプロジェクトでは、この段は何もしない（UniTask のアセンブリは参照せず、型の名前の文字だけで見分ける）。
    ///   async UniTask&lt;int&gt; Foo(int n) { ...; return n + 1; }
    ///     → IEnumerator Foo(int n, object[] __ar) { ...; { __ar[0] = (object)(n + 1); yield break; } yield break; }
    ///   var x = await Foo(3);   → object[] __ar0 = __co_h(); yield return Foo(3, __ar: __ar0); var x = ((int)__ar0[0]);
    ///   await UniTask.WhenAll(A(), B());  → 子を全部始めて、順に待つ（値を返すものは、値を T[] にする）
    ///   戻り値の置き場は、呼ぶ側が開始ごとに作る（コルーチンの状態は、終わると使い回されるので、状態の中には置かない）
    ///
    /// CancellationToken（#225）：トークンは int[][] に書き換える。[0] は自分の状態 int[2]（[0] がキャンセル済みか、[1] が CancelAfter の期限。#296）、
    /// [1] からは、CreateLinkedTokenSource でつないだ親の状態（親の親まで、つないだときに平らに並べる。#300）。new CancellationTokenSource() → new int[][] { new int[2] }、
    /// Token → そのまま、Cancel() → [0][0] = 1、CancelAfter(時間) → [0][1] = 期限、IsCancellationRequested → 自分か親のどれかがキャンセル済みか期限を過ぎた、
    /// destroyCancellationToken・GetCancellationTokenOnDestroy() → null（止まらない。つなぐときは飛ばす）。
    ///   await X.ToUniTask(token) など（#296）→ 終わったか・止まったかを毎フレーム見る待ち（止まらないトークンは、トークンなしと同じ）
    ///   await UniTask.Delay(ms, token) など → トークンつきの待ち：毎フレーム見て、キャンセルされたら、そのコルーチンを終え、待っている親も終わらせる（__co_tk）
    /// 例外（OperationCanceledException）は出ない。Cancel() の次のフレームに止まる
    /// </summary>
    internal static partial class AsyncLowering
    {
        private const string UniTaskName = "Cysharp.Threading.Tasks.UniTask";
        private const string UniTaskVoidName = "Cysharp.Threading.Tasks.UniTaskVoid";
        private const string CancellationTokenName = "System.Threading.CancellationToken";
        private const string CancellationTokenSourceName = "System.Threading.CancellationTokenSource";

        /// <summary>CancellationToken を使うクラスを見るための言葉（CancellationTokenSource も含む）</summary>
        private static readonly string[] TokenWords = { "CancellationToken", "destroyCancellationToken", "GetCancellationTokenOnDestroy" };

        private static readonly string[] Words = { "async", "UniTask" };

        // ExternalWaits の拡張メソッド（LoadStringAsync など）の名前も。async・UniTask の語がなくても、その使い方を案内つきのエラーにする
        private static readonly string[] WordsAndMethods = Words.Concat(ExternalWaits.Methods).Distinct().ToArray();

        /// <summary>Udon がイベント名で呼ぶ、override ではないもの（Unity のメッセージ）。override のものは、名前によらずイベントとして扱う</summary>
        private static readonly HashSet<string> UnityMessages = new HashSet<string>
        {
            "Start", "Update", "LateUpdate", "FixedUpdate", "OnEnable", "OnDisable", "OnDestroy",
            "OnTriggerEnter", "OnTriggerExit", "OnTriggerStay", "OnCollisionEnter", "OnCollisionExit", "OnCollisionStay",
            "OnParticleCollision", "OnControllerColliderHit", "OnAnimatorIK", "OnAnimatorMove", "OnBecameVisible", "OnBecameInvisible",
            "OnMouseDown", "OnMouseUp", "OnMouseEnter", "OnMouseExit", "OnMouseOver", "OnMouseDrag",
        };

        /// <summary>WhenAll・WhenAny の引数（#311）・UniTask の変数（#312）に書ける、UniTask の待ち</summary>
        private static bool IsGroupableWait(IMethodSymbol m) =>
            m.IsStatic && m.ContainingType.ToDisplayString() == UniTaskName && IsWaitName(m.Name);

        /// <summary>async のキーワード、または UniTask の名前（識別子）があるか。async がなくても、UniTask を返す非 async のメソッドなどを、案内つきのエラーにする（#216）</summary>
        public static bool MayHaveAsync(IEnumerable<SyntaxTree> trees) =>
            trees.Any(t => CoroutineLowering.MayContain(t.GetRoot(), WordsAndMethods)
                && t.GetRoot().DescendantTokens().Any(token => token.IsKind(SyntaxKind.AsyncKeyword)
                    || token.IsKind(SyntaxKind.IdentifierToken) && (token.ValueText == "UniTask" || ExternalWaits.Methods.Contains(token.ValueText)))
                || CoroutineLowering.MayContain(t.GetRoot(), TokenWords));

        private sealed class AsyncMethod
        {
            public MethodDeclarationSyntax Declaration;
            public IMethodSymbol Symbol;
            public INamedTypeSymbol Type;
            /// <summary>書き換えたコルーチンの名前（イベントのものは __async_型_名前）</summary>
            public string CoroutineName;
            /// <summary>Udon がイベント名で呼ぶので、同じ名前の void のメソッドを残し、コルーチンを始めさせる</summary>
            public bool Wrapper;
            /// <summary>値を返す async（UniTask&lt;T&gt;）の T（値を返さないものは null）。戻り値は、呼ぶ側が渡す object[1]（最後の引数 __ar）に入れる</summary>
            public ITypeSymbol ResultType;
        }

        public static List<SyntaxTree> Run(List<SyntaxTree> trees, InterfaceLowering.LoweringDiagnostics diagnostics, IEnumerable<MetadataReference> references)
        {
            var compilation = Compilations.For(trees, references);

            // 0) UniTask の変数・フィールドに入れた UniTask.Delay などの待ち（#312）を、待ちを包む async メソッドの呼び出しにする
            trees = WaitVariables(trees, compilation, out bool wrapped);
            if (wrapped)
            {
                // この段の tree のエラーも、元のソースの位置に出す
                SourceMap.RegisterTrees(trees);
                compilation = Compilations.For(trees, references);
            }

            // 1) async のメソッドを集める（UdonSharpBehaviour のものだけ。そのほかのクラスは触らない）
            var methods = new Dictionary<IMethodSymbol, AsyncMethod>(SymbolEqualityComparer.Default);
            var behaviourNames = new HashSet<string>();
            var reportedInterfaceMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            // CancellationToken・CancellationTokenSource の型のフィールド・プロパティ・メソッドの名前。partial のほかの部分・派生クラスは、
            // 型の名前を書かずに _cts.Cancel() などだけを書くことがあるので、その名前でも書き換えるクラスを選ぶ（#301）
            var tokenMembers = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(cls) is INamedTypeSymbol type))
                        continue;
                    bool behaviour = InterfaceLowering.IsUdonSharpBehaviour(type);
                    if (behaviour)
                    {
                        behaviourNames.Add(type.Name);
                        ReportInterfaceMethods(type, reportedInterfaceMethods, diagnostics);
                        if (CoroutineLowering.MayContain(cls, TokenWords))
                            CollectTokenMembers(cls, tokenMembers);
                    }
                    foreach (MethodDeclarationSyntax m in cls.Members.OfType<MethodDeclarationSyntax>())
                    {
                        bool isAsync = m.Modifiers.Any(SyntaxKind.AsyncKeyword);
                        // async か、戻り値に UniTask と書いたメソッドだけ（シンボルの問い合わせは、そのメソッドだけにする）
                        if (!isAsync && m.ReturnType.ToString().IndexOf("UniTask", System.StringComparison.Ordinal) < 0)
                            continue;
                        if (!(model.GetDeclaredSymbol(m) is IMethodSymbol symbol))
                            continue;
                        string kind = KindOf(symbol.ReturnType);
                        if (!behaviour)
                        {
                            // 普通のクラスの中の UniTask は、UdonSharpBehaviour から使われるときだけエラーにする（コルーチンと同じ。#49）。
                            // MonoBehaviour などのクラスは、普通の Unity の async なので触らない
                            // UniTask・UniTaskVoid を返すか、async void のものだけ（ふつうの void のメソッドは、UniTask と関係ない）
                            bool usesUniTask = kind == "unitask" || kind == "generic" || isAsync && kind == "void";
                            if (usesUniTask && ClassLowering.IsPlainClass(type))
                                diagnostics.Error(m.Identifier.GetLocation(), Loc.T(
                                    "UdonSharpBehaviour でないクラスのメソッドの async（UniTask）は未対応です。async のメソッドは UdonSharpBehaviour に書き、普通のクラスからは呼ばないでください",
                                    "async (UniTask) in a method of a class that is not an UdonSharpBehaviour is not supported. Write async methods in the UdonSharpBehaviour"),
                                    ClassLowering.TagOf(type));
                            continue;
                        }
                        if (!isAsync)
                        {
                            if (kind != null && kind != "other" && kind != "void")
                                diagnostics.Error(m.Identifier.GetLocation(), Loc.T(
                                    $"{symbol.ReturnType.Name} を返す、async でないメソッドは未対応です。async を付けて書いてください",
                                    $"A method returning {symbol.ReturnType.Name} without async is not supported. Add async"));
                            continue;
                        }
                        string problem = ProblemOf(m, symbol, kind);
                        if (problem != null)
                        {
                            diagnostics.Error(m.Identifier.GetLocation(), problem);
                            continue;
                        }
                        bool wrapper = symbol.IsOverride || UnityMessages.Contains(symbol.Name) || IsNameCallable(symbol);
                        methods[symbol.OriginalDefinition] = new AsyncMethod
                        {
                            Declaration = m,
                            Symbol = symbol,
                            Type = type,
                            Wrapper = wrapper,
                            CoroutineName = wrapper ? $"__async_{type.Name}_{symbol.Name}" : symbol.Name,
                            ResultType = kind == "generic" ? ((INamedTypeSymbol)symbol.ReturnType).TypeArguments[0] : null,
                        };
                    }
                }
            }
            // async のメソッドがなくても、CancellationToken・CancellationTokenSource の型は int[][] に書き換える
            // （書き換えないと、Udon にない型のまま UASM に残り、U# の組み立てが TypeResolverException で止まる。#285）
            if (methods.Count == 0 && !trees.Any(t => CoroutineLowering.MayContain(t.GetRoot(), TokenWords)))
            {
                // async のメソッドがなくても、UdonSharpBehaviour の中の UniTask の使い方は、案内つきのエラーにする（#216）
                foreach (SyntaxTree tree in trees)
                    ReportLeftovers(tree, behaviourNames, diagnostics);
                return trees;
            }
            // イベントの override（Interact など）は、同じ名前の void のメソッドが残る。自分で書いた virtual の async を override するものは、
            // 基底と同じ形（コルーチン）にする。基底がイベントの override なら、派生も void のまま（戻り値の型をそろえる）
            foreach (AsyncMethod am in methods.Values)
            {
                am.Wrapper = IsWrapper(am.Symbol, methods);
                am.CoroutineName = am.Wrapper ? $"__async_{am.Type.Name}_{am.Symbol.Name}" : am.Symbol.Name;
            }

            // 2) ファイルごとに書き換える。async・UniTask の文字か、async メソッドの名前（呼ぶだけのクラス）を含むクラスだけを見る
            // ExternalWaits の名前（LoadStringAsync など）は、基底の UniTask のフィールドに代入するだけの派生クラスのため（#301）
            string[] tokenWords = TokenWords.Concat(tokenMembers).Distinct().ToArray();
            string[] words = WordsAndMethods.Concat(tokenWords).Concat(methods.Values.Select(m => m.Symbol.Name)).Distinct().ToArray();
            // UniTask のフィールドに入れるもの（#298）は、組の全部のクラス（partial のほかの部分・派生クラス）の代入から決める（#301）。
            // フィールドの宣言を書き換えるクラスと、代入・await を書くクラスが違うことがあるため
            var fieldWaits = new FieldWaits();
            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                    if (model.GetDeclaredSymbol(cls) is INamedTypeSymbol type && InterfaceLowering.IsUdonSharpBehaviour(type) && CoroutineLowering.MayContain(cls, words))
                        new Rewriter(model, cls, null, diagnostics, methods, tokenWords, null).CollectFieldValues(fieldWaits);
            }
            fieldWaits.Decide(diagnostics);

            var result = new List<SyntaxTree>(trees.Count);
            foreach (SyntaxTree tree in trees)
            {
                // 一時変数の番号は、ファイルごとに数える（メソッドの中のローカル変数なので、ほかのファイルと重なってよい。
                // 全体で数えると、前のファイルで番号が変わり、変更分だけのコンパイルで、前回の結果と合わなくなる。#204）
                int temp = 0;
                SemanticModel model = compilation.Model(tree);
                Edits edits = null;
                foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(cls) is INamedTypeSymbol type) || !InterfaceLowering.IsUdonSharpBehaviour(type))
                        continue;
                    if (!CoroutineLowering.MayContain(cls, words))
                        continue;
                    edits = edits ?? new Edits(tree.GetText());
                    new Rewriter(model, cls, edits, diagnostics, methods, tokenWords, fieldWaits).Run(ref temp);
                }
                SyntaxTree next = edits == null || !edits.Any
                    ? tree
                    : CSharpSyntaxTree.ParseText(edits.Apply(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8);
                ReportLeftovers(next, behaviourNames, diagnostics);
                result.Add(next);
            }
            return result;
        }

        /// <summary>cls が宣言する、CancellationToken・CancellationTokenSource（とその配列など）の型のフィールド・プロパティ・メソッドの名前を names に足す（#301）</summary>
        private static void CollectTokenMembers(ClassDeclarationSyntax cls, HashSet<string> names)
        {
            bool IsToken(TypeSyntax t) => t != null && t.ToString().IndexOf("CancellationToken", System.StringComparison.Ordinal) >= 0;
            foreach (MemberDeclarationSyntax m in cls.Members)
            {
                if (m is FieldDeclarationSyntax f && IsToken(f.Declaration.Type))
                    foreach (VariableDeclaratorSyntax v in f.Declaration.Variables)
                        names.Add(v.Identifier.ValueText);
                else if (m is PropertyDeclarationSyntax p && IsToken(p.Type))
                    names.Add(p.Identifier.ValueText);
                else if (m is MethodDeclarationSyntax md && IsToken(md.ReturnType))
                    names.Add(md.Identifier.ValueText);
            }
        }

        /// <summary>
        /// UdonSharpBehaviour が実装するインターフェース（ソースで宣言したもの）の、UniTask・UniTask&lt;T&gt;・UniTaskVoid を返すメソッドの宣言をエラーにする（#216）。
        /// インターフェース越しの呼び出しは、async メソッドと認識できず、コルーチンを始めないまま通ってしまうため
        /// </summary>
        private static void ReportInterfaceMethods(INamedTypeSymbol behaviour, HashSet<IMethodSymbol> reported, InterfaceLowering.LoweringDiagnostics diagnostics)
        {
            foreach (INamedTypeSymbol iface in behaviour.AllInterfaces)
            {
                INamedTypeSymbol definition = iface.OriginalDefinition;
                if (!definition.Locations.Any(l => l.IsInSource))
                    continue;
                foreach (IMethodSymbol method in definition.GetMembers().OfType<IMethodSymbol>())
                {
                    string kind = method.MethodKind == MethodKind.Ordinary ? KindOf(method.ReturnType) : null;
                    if ((kind == "unitask" || kind == "generic") && reported.Add(method) && method.Locations.Any(l => l.IsInSource))
                        diagnostics.Error(method.Locations.First(l => l.IsInSource), Loc.T(
                            $"インターフェースの async メソッド（{method.Name}）は未対応です。インターフェース越しの呼び出しでは、async のメソッドを始められません。async のメソッドは UdonSharpBehaviour のクラスに書いてください",
                            $"An async method in an interface ({method.Name}) is not supported: a call through the interface cannot start the async method. Write the async method in the UdonSharpBehaviour class"));
                }
            }
        }

        /// <summary>
        /// 名前で呼ばれうる public な async void・UniTaskVoid（UI のボタン・SendCustomEvent・SendCustomNetworkEvent・SendCustomEventDelayedSeconds。#226）。
        /// コルーチンの形のままだと、名前で呼んでもコルーチンが始まらないので、同じ名前の void のメソッドを残して、コルーチンを始めさせる。
        /// async void・UniTaskVoid は await できないので、await で使えなくなる制限（Wrapper）は、影響しない
        /// </summary>
        private static bool IsNameCallable(IMethodSymbol symbol) =>
            symbol.DeclaredAccessibility == Accessibility.Public && !symbol.IsStatic
            && (symbol.ReturnType.SpecialType == SpecialType.System_Void || symbol.ReturnType.OriginalDefinition.ToDisplayString() == UniTaskVoidName);

        /// <summary>Udon がイベント名で呼ぶ（void のメソッドを残す）メソッドか：Unity のイベントの名前・イベントの override・それを override するもの</summary>
        private static bool IsWrapper(IMethodSymbol symbol, Dictionary<IMethodSymbol, AsyncMethod> methods)
        {
            if (UnityMessages.Contains(symbol.Name) || IsNameCallable(symbol))
                return true;
            if (!symbol.IsOverride || symbol.OverriddenMethod == null)
                return false;
            return methods.TryGetValue(symbol.OverriddenMethod.OriginalDefinition, out AsyncMethod baseMethod)
                ? IsWrapper(baseMethod.Symbol, methods)
                : true;
        }

        /// <summary>戻り値の型の種類：UniTask・UniTaskVoid・void・値を返す UniTask&lt;T&gt;（"generic"）・Task など（"other"）</summary>
        private static string KindOf(ITypeSymbol type)
        {
            if (type.SpecialType == SpecialType.System_Void)
                return "void";
            string name = type.OriginalDefinition.ToDisplayString();
            if (name == UniTaskName || name == UniTaskVoidName)
                return "unitask";
            if (name == UniTaskName + "<T>" || name == "Cysharp.Threading.Tasks.UniTask<T>")
                return "generic";
            if (name.StartsWith("Cysharp.Threading.Tasks."))
                return "other";
            if (name.StartsWith("System.Threading.Tasks."))
                return "other";
            return null;
        }

        /// <summary>対応しない async メソッドなら、エラーの文（対応するなら null）</summary>
        private static string ProblemOf(MethodDeclarationSyntax m, IMethodSymbol symbol, string kind)
        {
            if (kind == "generic" && UnityMessages.Contains(symbol.Name))
                return Loc.T("イベントのメソッド（Start・Interact など）は、値を返せません", "An event method (Start, Interact, ...) cannot return a value");
            if (kind == "other" || kind == null)
                return Loc.T("UdonSharpBehaviour の async メソッドは、UniTask・UniTaskVoid・void を返すものだけ書けます",
                    "An async method in an UdonSharpBehaviour must return UniTask, UniTaskVoid or void");
            if (symbol.IsStatic)
                return Loc.T("static の async メソッドは未対応です（コルーチンと同じ）", "A static async method is not supported (same as coroutines)");
            if (m.TypeParameterList != null)
                return Loc.T("ジェネリックの async メソッドは未対応です", "A generic async method is not supported");
            if (m.Body == null)
                return Loc.T("async メソッドは { } の本体で書いてください（=> の式の本体は未対応です）", "Write an async method with a { } body (an expression body => is not supported)");
            if (m.ParameterList.Parameters.Any(p => p.Modifiers.Any(x => x.IsKind(SyntaxKind.RefKeyword) || x.IsKind(SyntaxKind.OutKeyword) || x.IsKind(SyntaxKind.InKeyword))))
                return Loc.T("ref・out・in の引数がある async メソッドは書けません", "An async method cannot have ref, out or in parameters");
            return null;
        }

        /// <summary>書き換えたあとに残った UniTask・UniTaskVoid の名前（変数・フィールド・引数・式の中）を、案内つきのエラーにする</summary>
        private static void ReportLeftovers(SyntaxTree tree, HashSet<string> behaviourNames, InterfaceLowering.LoweringDiagnostics diagnostics)
        {
            if (!CoroutineLowering.MayContain(tree.GetRoot(), WordsAndMethods))
                return;
            foreach (ClassDeclarationSyntax cls in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
            {
                // UdonSharpBehaviour の中だけ（ほかのクラスの UniTask は、普通の Unity のもの）
                if (!behaviourNames.Contains(cls.Identifier.ValueText))
                    continue;
                var reported = new HashSet<int>();
                foreach (SyntaxToken token in cls.DescendantTokens(n => !(n is BaseTypeDeclarationSyntax b) || n == cls))
                {
                    if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ValueText != "UniTask" && token.ValueText != "UniTaskVoid" && !ExternalWaits.Methods.Contains(token.ValueText))
                        continue;
                    // this.LoadStringAsync(url) など（#293）：呼び出しの名前のときだけ（同じ名前の自分のメソッド・変数は見ない）
                    if (token.ValueText != "UniTask" && token.ValueText != "UniTaskVoid" && token.ValueText != "ToUniTask"
                        && !(token.Parent is IdentifierNameSyntax tn && tn.Parent is MemberAccessExpressionSyntax tm && tm.Name == tn && tm.Parent is InvocationExpressionSyntax
                             && !cls.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == token.ValueText)))
                        continue;
                    int line = token.GetLocation().GetLineSpan().StartLinePosition.Line;
                    if (!reported.Add(line))
                        continue;
                    // 書き換えた await X.ToUniTask()・WhenAll・WhenAny の引数・UniTask の変数への代入（#298）は残らないので、残ったものは、それ以外の書き方（引数に渡す・戻す・X.ToUniTask().Forget() など。#295）
                    if (token.ValueText != "ToUniTask" && ExternalWaits.Methods.Contains(token.ValueText))
                    {
                        diagnostics.Error(token.GetLocation(), Loc.T(
                            $"{token.ValueText}() は、async メソッドの中の文の await（var r = await this.{token.ValueText}(...);）、UniTask.WhenAll・WhenAny の引数、UniTask の変数・フィールドへの代入だけで使えます。引数に渡す・戻す・Forget() などは未対応です",
                            $"{token.ValueText}() can only be used in an await statement inside an async method (var r = await this.{token.ValueText}(...);), as an argument of UniTask.WhenAll / WhenAny, and to store in a UniTask variable or field. Passing it as an argument, returning it, Forget() and so on are not supported"));
                        continue;
                    }
                    if (token.ValueText == "ToUniTask")
                    {
                        diagnostics.Error(token.GetLocation(), Loc.T(
                            "ToUniTask() は、async メソッドの中の文の await（await X.ToUniTask(); ・ var r = await X.ToUniTask();）、UniTask.WhenAll・WhenAny の引数、UniTask の変数・フィールドへの代入（var t = X.ToUniTask();）だけで使えます。引数に渡す・戻す・X.ToUniTask().Forget() などは未対応です",
                            "ToUniTask() can only be used in an await statement inside an async method (await X.ToUniTask(); or var r = await X.ToUniTask();), as an argument of UniTask.WhenAll / WhenAny, and to store in a UniTask variable or field (var t = X.ToUniTask();). Passing it as an argument, returning it, X.ToUniTask().Forget() and so on are not supported"));
                        continue;
                    }
                    diagnostics.Error(token.GetLocation(), Loc.T(
                        "UniTask は、async メソッドの戻り値と、await の中（UniTask.Delay など）、async の呼び出しを入れる変数・フィールドだけで使えます。UniTask を引数・戻り値・配列・List に入れる書き方は未対応です",
                        "UniTask can only be used as the return type of an async method, inside await (UniTask.Delay, ...), and as a variable or field that holds a call to an async method. Passing a UniTask as an argument or return value, or keeping it in an array or list, is not supported"));
                }
            }
        }

        /// <summary>
        /// UniTask のフィールドに入れるもの（#298・#301）：組の全部のクラスの代入（フィールド = 値）を集め、X.ToUniTask() だけを入れるフィールドの種類と、
        /// トークンつきのもの（#296）を入れるかを決める
        /// </summary>
        private sealed class FieldWaits
        {
            public readonly Dictionary<ISymbol, List<(SyntaxNode At, ExternalWaits.Kind Kind, bool Token)>> Values =
                new Dictionary<ISymbol, List<(SyntaxNode, ExternalWaits.Kind, bool)>>(SymbolEqualityComparer.Default);
            public readonly Dictionary<ISymbol, ExternalWaits.Kind> Kinds = new Dictionary<ISymbol, ExternalWaits.Kind>(SymbolEqualityComparer.Default);
            public readonly HashSet<ISymbol> Tokens = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

            public void Add(ISymbol field, SyntaxNode at, ExternalWaits.Kind kind, bool token)
            {
                if (!Values.TryGetValue(field, out var list))
                    Values[field] = list = new List<(SyntaxNode, ExternalWaits.Kind, bool)>();
                list.Add((at, kind, token));
            }

            public void Decide(InterfaceLowering.LoweringDiagnostics diagnostics)
            {
                foreach (var pair in Values)
                {
                    ExternalWaits.Kind first = pair.Value.Select(k => k.Kind).FirstOrDefault(k => k != null);
                    if (first == null)
                        continue;
                    var wrong = pair.Value.FirstOrDefault(k => k.Kind != first);
                    if (wrong.At != null)
                    {
                        diagnostics.Error(wrong.At.GetLocation(), MixedKindsMessage);
                        continue;
                    }
                    Kinds[pair.Key] = first;
                    if (pair.Value.Any(k => k.Token))
                        Tokens.Add(pair.Key);
                }
            }
        }

        private static string MixedKindsMessage => Loc.T("1 つの UniTask の変数に入れられるのは、同じ種類の X.ToUniTask() だけです（async メソッドの呼び出しや、別の種類の ToUniTask() と混ぜられません）",
            "A UniTask variable can only hold X.ToUniTask() of one kind (it cannot be mixed with calls to async methods or another kind of ToUniTask())");

        private sealed class Rewriter
        {
            private readonly SemanticModel _model;
            private readonly ClassDeclarationSyntax _cls;
            private readonly Edits _edits;
            private readonly InterfaceLowering.LoweringDiagnostics _diagnostics;
            private readonly Dictionary<IMethodSymbol, AsyncMethod> _methods;
            /// <summary>トークンの書き換えをするクラスを選ぶ語（TokenWords と、トークンの型のメンバーの名前。#301）</summary>
            private readonly string[] _tokenWords;
            /// <summary>UniTask のフィールドに入れるもの（組の全部のクラスから集めたもの。#301）</summary>
            private readonly FieldWaits _fieldWaits;

            public Rewriter(SemanticModel model, ClassDeclarationSyntax cls, Edits edits, InterfaceLowering.LoweringDiagnostics diagnostics,
                Dictionary<IMethodSymbol, AsyncMethod> methods, string[] tokenWords, FieldWaits fieldWaits)
            {
                _fieldWaits = fieldWaits;
                _model = model;
                _cls = cls;
                _edits = edits;
                _diagnostics = diagnostics;
                _methods = methods;
                _tokenWords = tokenWords;
            }

            private void Error(SyntaxNode at, string message) => _diagnostics.Error(at.GetLocation(), message);

            private AsyncMethod AsyncOf(SyntaxNode call) =>
                call is InvocationExpressionSyntax inv && _model.GetSymbolInfo(inv).Symbol is IMethodSymbol symbol
                && _methods.TryGetValue(symbol.OriginalDefinition, out AsyncMethod found) ? found : null;

            /// <summary>node を含む async メソッド</summary>
            private AsyncMethod OwnerOf(SyntaxNode node)
            {
                MethodDeclarationSyntax m = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                return m != null && _model.GetDeclaredSymbol(m) is IMethodSymbol s && _methods.TryGetValue(s.OriginalDefinition, out AsyncMethod found) ? found : null;
            }

            /// <summary>いま書き換えている文の最初の行（0 始まり）。計算で作る待ちの引数を、元の行に合わせて置くのに使う（例外の位置を元の行に出す）</summary>
            private int _anchorLine;

            private static int LineOf(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line;

            /// <summary>引数の式。元の文で、文の最初の行より下にあるときは、その行数の改行を前に足して、生成した文の中でも同じ行に置く</summary>
            private string Arg(ExpressionSyntax e) => new string('\n', System.Math.Max(0, LineOf(e) - _anchorLine)) + _edits.Take(e);

            /// <summary>sb の改行の数を、node の行（文の最初の行からの数）に合わせる（足りないときだけ足す）</summary>
            private void Pad(StringBuilder sb, SyntaxNode node)
            {
                int have = 0;
                for (int i = 0; i < sb.Length; i++)
                    if (sb[i] == '\n')
                        have++;
                int want = LineOf(node) - _anchorLine;
                if (want > have)
                    sb.Append('\n', want - have);
            }

            private static string TypeText(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            public void Run(ref int temp)
            {
                // 0) CancellationToken の書き換え（式の中のものを先に。あとの書き換えが Take で取り込む）
                TokenRewrite();
                var handled = new HashSet<SyntaxNode>();
                var handledAwaits = new HashSet<AwaitExpressionSyntax>();

                // 1) async メソッドの中の await と return。外側の文のほうが先に出ないよう、うしろから（中のものを先に）書き換える
                var asyncBodies = _cls.Members.OfType<MethodDeclarationSyntax>()
                    .Where(m => _model.GetDeclaredSymbol(m) is IMethodSymbol s && _methods.ContainsKey(s.OriginalDefinition)).ToList();
                var candidates = new List<SyntaxNode>();
                foreach (MethodDeclarationSyntax m in asyncBodies)
                {
                    AsyncMethod info = _methods[((IMethodSymbol)_model.GetDeclaredSymbol(m)).OriginalDefinition];
                    foreach (SyntaxNode n in OwnBody(m))
                    {
                        if (n is AwaitExpressionSyntax aw)
                        {
                            SyntaxNode statement = AwaitStatementOf(aw);
                            if (statement != null)
                                candidates.Add(statement);
                        }
                        else if (n is ReturnStatementSyntax r && !(r.Expression is AwaitExpressionSyntax) && (r.Expression == null || info.ResultType != null))
                            candidates.Add(r);
                    }
                }
                // 2) 待たずに呼ぶ（Foo(); ・ Foo().Forget();）。どのメソッドの中でも
                foreach (SyntaxNode n in OwnNodes().OfType<ExpressionStatementSyntax>())
                    if (CallStatementTarget(((ExpressionStatementSyntax)n).Expression) != null)
                        candidates.Add(n);
                // 2b) 変数・フィールドに入れた UniTask（#210）：宣言・代入・Forget。名前は先に集めて、それ以外の式は問い合わせない
                CollectTaskNames();
                if (_taskNames.Count > 0)
                    CollectExternalVars();
                if (_taskNames.Count > 0)
                {
                    foreach (SyntaxNode n in OwnNodes())
                        if (n is LocalDeclarationStatementSyntax ld && IsTaskDeclaration(ld) || n is ExpressionStatementSyntax es2 && IsTaskStatement(es2))
                            candidates.Add(n);
                    foreach (FieldDeclarationSyntax f in _cls.Members.OfType<FieldDeclarationSyntax>())
                        TaskField(f);
                }
                foreach (SyntaxNode node in candidates.Distinct().OrderByDescending(n => n.SpanStart))
                {
                    handled.Add(node);
                    if (node is ReturnStatementSyntax ret && !(ret.Expression is AwaitExpressionSyntax))
                        ReturnStatement(ret);
                    else if (node is ExpressionStatementSyntax call && CallStatementTarget(call.Expression) != null)
                        StartStatement(call);
                    else if (AwaitOf(node) == null)
                        TaskStatement(node);
                    else
                        AwaitStatement(node, handledAwaits, ref temp);
                }
                if (_taskNames.Count > 0)
                    CheckTaskUses();

                // 2c) try { } catch (OperationCanceledException) { }（#305）。中の await を書き換えたあとに（エラーのものは Take で取り込む）
                TryStatements();

                // 3) 書き換えていない await・async メソッドの呼び出し（式の途中・ほかのビヘイビアなど）はエラー
                foreach (MethodDeclarationSyntax m in asyncBodies)
                    foreach (AwaitExpressionSyntax aw in OwnBody(m).OfType<AwaitExpressionSyntax>())
                        if (!handledAwaits.Contains(aw))
                            Error(aw, Loc.T("await は、文（await UniTask.Delay(1000); など）か、await の値を受け取る形（var x = await Foo(); ・ x = await Foo(); ・ return await Foo(); ）で書いてください。式の途中の await は未対応です",
                                "Write await as a statement (await UniTask.Delay(1000);) or take its value as var x = await Foo();, x = await Foo(); or return await Foo();. An await in the middle of an expression is not supported"));
                foreach (InvocationExpressionSyntax call in OwnNodes().OfType<InvocationExpressionSyntax>())
                {
                    AsyncMethod target = AsyncOf(call);
                    if (target == null || IsHandledCall(call, handled))
                        continue;
                    // .Forget(ex => ...)（例外のハンドラー付き）は、一般的なエラーでなく、原因を案内する（#216）
                    if (call.Parent is MemberAccessExpressionSyntax forgetAccess && forgetAccess.Name.Identifier.ValueText == "Forget"
                        && forgetAccess.Parent is InvocationExpressionSyntax forgetCall && forgetCall.ArgumentList.Arguments.Count > 0)
                    {
                        Error(forgetCall, Loc.T("Forget の引数（例外のハンドラー）は未対応です。Forget(); と書いてください（例外が起きると、そのビヘイビアが止まります）",
                            "Arguments of Forget (an exception handler) are not supported. Write Forget(); (an exception halts the behaviour)"));
                        continue;
                    }
                    Error(call, Loc.T(
                        $"async メソッド {target.Symbol.Name} は、Foo(); ・ Foo().Forget(); ・ async メソッドの中の await Foo(); の形だけで呼べます（値として使う書き方は未対応です）",
                        $"The async method {target.Symbol.Name} can only be called as Foo();, Foo().Forget() or await Foo(); inside an async method. Using it as a value is not supported"));
                }

                // 3a) await foreach・await using 宣言（IUniTaskAsyncEnumerable・IAsyncDisposable）。書き換えで async を外すと、C# の生のエラーになるため、先に案内する（#216）
                foreach (MethodDeclarationSyntax m in asyncBodies)
                    foreach (SyntaxNode n in OwnBody(m))
                        if (n is ForEachStatementSyntax fe && fe.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                            || n is LocalDeclarationStatementSyntax ld && ld.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword))
                            Error(n, Loc.T("await foreach・await using は未対応です（IUniTaskAsyncEnumerable・IAsyncDisposable は使えません）。普通の foreach・for に書き換えてください",
                                "await foreach and await using are not supported (IUniTaskAsyncEnumerable and IAsyncDisposable cannot be used). Use a plain foreach or for"));

                // 3b) UniTask のメソッドに async のラムダを渡す書き方（UniTask.Void(async () => ...) など）。デリゲートの段は、ソースのデリゲート型のものだけ見るので、ここで案内する
                foreach (AnonymousFunctionExpressionSyntax lambda in OwnNodes().OfType<AnonymousFunctionExpressionSyntax>())
                    if (lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword) && lambda.Parent is ArgumentSyntax arg && arg.Parent?.Parent is InvocationExpressionSyntax outer
                        && _model.GetSymbolInfo(outer).Symbol is IMethodSymbol passed && passed.ContainingType.ToDisplayString() == UniTaskName)
                        Error(lambda, Loc.T($"UniTask.{passed.Name} に async のラムダを渡す書き方は未対応です。async のメソッドを書いて、Foo(); で呼んでください",
                            $"Passing an async lambda to UniTask.{passed.Name} is not supported. Write an async method and call it as Foo();"));

                // 4) メソッドの宣言
                foreach (MethodDeclarationSyntax m in asyncBodies)
                    Declaration(m, _methods[((IMethodSymbol)_model.GetDeclaredSymbol(m)).OriginalDefinition]);

                // 5) つないだトークンの補助メソッド（#300）
                AddTokenHelpers();
            }

            /// <summary>cls のノード（入れ子の型は含めない）</summary>
            private IEnumerable<SyntaxNode> OwnNodes() => CoroutineLowering.OwnNodes(_cls);

            /// <summary>メソッドの本体のノード（ラムダ・ローカル関数の中は含めない）</summary>
            private static IEnumerable<SyntaxNode> OwnBody(MethodDeclarationSyntax m) =>
                m.Body.DescendantNodes(n => !(n is AnonymousFunctionExpressionSyntax || n is LocalFunctionStatementSyntax));

            /// <summary>
            /// await を含む文（書き換える単位）。await が文の値全体のときだけ：await ...; ・ var x = await ...; ・ x = await ...; ・ return await ...;
            /// （式の途中の await は、前のものの評価の順番が変わるので書き換えない）。ほかは null
            /// </summary>
            private static SyntaxNode AwaitStatementOf(AwaitExpressionSyntax aw)
            {
                SyntaxNode p = aw.Parent;
                if (p is ExpressionStatementSyntax || p is ReturnStatementSyntax)
                    return p;
                if (p is EqualsValueClauseSyntax ev && ev.Parent is VariableDeclaratorSyntax d && d.Parent is VariableDeclarationSyntax v
                    && v.Variables.Count == 1 && v.Parent is LocalDeclarationStatementSyntax ld && ld.Modifiers.Count == 0)
                    return ld;
                if (p is AssignmentExpressionSyntax a && a.IsKind(SyntaxKind.SimpleAssignmentExpression) && a.Right == aw && a.Parent is ExpressionStatementSyntax es)
                    return es;
                return null;
            }

            /// <summary>statement の await</summary>
            private static AwaitExpressionSyntax AwaitOf(SyntaxNode statement)
            {
                switch (statement)
                {
                    case ExpressionStatementSyntax es:
                        return es.Expression as AwaitExpressionSyntax ?? (es.Expression as AssignmentExpressionSyntax)?.Right as AwaitExpressionSyntax;
                    case ReturnStatementSyntax r:
                        return r.Expression as AwaitExpressionSyntax;
                    case LocalDeclarationStatementSyntax ld:
                        return ld.Declaration.Variables[0].Initializer?.Value as AwaitExpressionSyntax;
                }
                return null;
            }

            /// <summary>破棄への代入の左側（_ = Foo(); の _）か。_ という名前の変数・フィールドは、破棄ではない（#212）</summary>
            private bool IsDiscard(ExpressionSyntax left) =>
                left is IdentifierNameSyntax id && id.Identifier.ValueText == "_" && _model.GetSymbolInfo(id).Symbol?.Kind == SymbolKind.Discard;

            /// <summary>式が、待たずに呼ぶ形（Foo() ・ Foo().Forget() ・ _ = Foo()）なら、呼ぶ async メソッド（なければ null）</summary>
            private AsyncMethod CallStatementTarget(ExpressionSyntax expression)
            {
                if (expression is AssignmentExpressionSyntax discard && discard.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && discard.Right is InvocationExpressionSyntax && IsDiscard(discard.Left))
                    return CallStatementTarget(discard.Right);
                if (expression is InvocationExpressionSyntax inv)
                {
                    AsyncMethod direct = AsyncOf(inv);
                    if (direct != null)
                        return direct;
                    if (inv.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "Forget"
                        && inv.ArgumentList.Arguments.Count == 0 && access.Expression is InvocationExpressionSyntax inner)
                        return AsyncOf(inner);
                }
                return null;
            }

            /// <summary>書き換える文の、いちばん外側の式（await の中身。括弧は外す）</summary>
            private static ExpressionSyntax TopExpression(SyntaxNode statement)
            {
                ExpressionSyntax e = null;
                switch (statement)
                {
                    case ExpressionStatementSyntax es:
                        e = es.Expression;
                        if (e is AssignmentExpressionSyntax asg && (asg.Right is AwaitExpressionSyntax || asg.Right is InvocationExpressionSyntax))
                            e = asg.Right;
                        break;
                    case ReturnStatementSyntax r:
                        e = r.Expression;
                        break;
                    case LocalDeclarationStatementSyntax ld:
                        e = ld.Declaration.Variables[0].Initializer?.Value;
                        break;
                }
                if (e is AwaitExpressionSyntax a)
                    e = a.Expression;
                while (e is ParenthesizedExpressionSyntax p)
                    e = p.Expression;
                return e;
            }

            /// <summary>書き換えた文（待たずに呼ぶ・await）の中の呼び出しか</summary>
            private bool IsHandledCall(InvocationExpressionSyntax call, HashSet<SyntaxNode> handled)
            {
                for (SyntaxNode n = call; n != null; n = n.Parent)
                {
                    if (handled.Contains(n))
                    {
                        // 文の「いちばん外側の呼び出し」と、WhenAll の引数の呼び出しだけが書き換えたもの。文の中の別の呼び出し（引数の中など）は、書き換えていない
                        ExpressionSyntax top = TopExpression(n);
                        if (top == call)
                            return true;
                        if (top is InvocationExpressionSyntax outer)
                        {
                            if (outer.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "Forget" && access.Expression == call)
                                return true;
                            if (SuppressedOf(outer) == call)
                                return true;
                            if (call.Parent is ArgumentSyntax arg && arg.Parent?.Parent == outer && (IsUniTaskMethod(outer, "WhenAll") || IsUniTaskMethod(outer, "WhenAny")))
                                return true;
                        }
                        return false;
                    }
                    if (n is MethodDeclarationSyntax)
                        break;
                }
                return false;
            }

            private bool IsUniTaskMethod(InvocationExpressionSyntax inv, string name) =>
                _model.GetSymbolInfo(inv).Symbol is IMethodSymbol m && m.IsStatic && m.Name == name && m.ContainingType.ToDisplayString() == UniTaskName;

            // ---- 文の書き換え ----------------------------------------------------

            /// <summary>return; → yield break; ・ return v;（UniTask&lt;T&gt;）→ { __ar[0] = v; yield break; }</summary>
            private void ReturnStatement(ReturnStatementSyntax ret)
            {
                string original = ret.ToString();
                if (ret.Expression == null)
                    _edits.Add(ret.Span, KeepLines("yield break;", original));
                else
                    _edits.Add(ret.Span, KeepLines($"{{ __ar[0] = (object)({_edits.Take(ret.Expression)}); yield break; }}", original));
            }

            /// <summary>Foo(); ・ Foo().Forget(); → StartCoroutine(Foo());（値を返すものは、使わない置き場を渡す）</summary>
            private void StartStatement(ExpressionStatementSyntax stmt)
            {
                // _ = Foo(); は、右側（Foo()）だけを見る（#212）
                bool assigned = stmt.Expression is AssignmentExpressionSyntax;
                var inv = (InvocationExpressionSyntax)(assigned ? ((AssignmentExpressionSyntax)stmt.Expression).Right : stmt.Expression);
                bool forget = AsyncOf(inv) == null;
                if (forget)
                    inv = (InvocationExpressionSyntax)((MemberAccessExpressionSyntax)inv.Expression).Expression;

                // イベントの override（Interact など）は、void のメソッドが残っている。コードからの呼び出しは、そのメソッドの呼び出しのままにする
                // （コルーチンの名前を直接呼ぶと、派生の override を飛ばして、基底のものが動く）。Forget() だけ外す
                AsyncMethod target = AsyncOf(inv);
                if (target.Wrapper && (inv.Expression is IdentifierNameSyntax
                    || inv.Expression is MemberAccessExpressionSyntax access && (access.Expression is ThisExpressionSyntax || access.Expression is BaseExpressionSyntax) && access.Name is IdentifierNameSyntax))
                {
                    if (forget || assigned)
                        _edits.Add(stmt.Span, KeepLines(_edits.Take(inv) + ";", stmt.ToString()));
                    return;
                }

                string call = CallCode(inv, "__co_h()");
                if (call == null)
                    return;
                string original = stmt.ToString();
                _edits.Add(stmt.Span, KeepLines($"StartCoroutine({call});", original));
            }

            /// <summary>
            /// async メソッドの呼び出しの文字（イベントのものはコルーチンの名前に変える）。値を返すものは、最後の引数に、戻り値の置き場（holder）を足す。
            /// ほかのビヘイビアの呼び出しは null（エラー）
            /// </summary>
            private string CallCode(InvocationExpressionSyntax call, string holder)
            {
                AsyncMethod target = AsyncOf(call);
                SimpleNameSyntax name;
                switch (call.Expression)
                {
                    case SimpleNameSyntax simple:
                        name = simple;
                        break;
                    case MemberAccessExpressionSyntax access when access.Expression is ThisExpressionSyntax || access.Expression is BaseExpressionSyntax:
                        name = access.Name;
                        break;
                    default:
                        Error(call, Loc.T($"ほかのビヘイビアの async メソッド（{call.Expression}）は未対応です。そのビヘイビアに、async を始める public メソッドを作って呼んでください",
                            $"An async method of another behaviour ({call.Expression}) is not supported. Add a public method that starts it to that behaviour and call it"));
                        return null;
                }
                if (name is GenericNameSyntax)
                {
                    Error(call, Loc.T("ジェネリックの async メソッドは未対応です", "A generic async method is not supported"));
                    return null;
                }
                // イベントの名前のメソッド（void のラッパーが残るもの）は、await・変数・WhenAll / WhenAny では使えない。
                // コルーチンの名前を直接呼ぶと、派生の override に振り分けられないため（待たずに呼ぶ Foo(); は、メソッドの呼び出しのまま）
                if (target.Wrapper)
                {
                    Error(call, Loc.T($"イベントの名前（{target.Symbol.Name}）の async メソッドは、await・変数・WhenAll / WhenAny では使えません（派生クラスの override に振り分けられません）。別の名前のメソッドにしてください",
                        $"An async method named like an event ({target.Symbol.Name}) cannot be used with await, in a variable, or in WhenAll / WhenAny (it would not dispatch to an override in a derived class). Give it another name"));
                    return null;
                }
                if (target.ResultType != null)
                    _edits.Add(new TextSpan(call.ArgumentList.CloseParenToken.SpanStart, 0),
                        (call.ArgumentList.Arguments.Count > 0 ? ", " : "") + "__ar: " + holder);
                return _edits.Take(call);
            }

            /// <summary>await ...; ・ var x = await ...; ・ x = await ...; ・ return await ...; → yield return ...;（値は holder から読む）</summary>
            private void AwaitStatement(SyntaxNode statement, HashSet<AwaitExpressionSyntax> handledAwaits, ref int temp)
            {
                AwaitExpressionSyntax aw = AwaitOf(statement);
                if (aw == null)
                    return;
                handledAwaits.Add(aw);
                _anchorLine = LineOf(statement);

                // コルーチンの状態機械が書けない文の中の await は、コルーチンの段のエラーより先に、await の言葉で案内する。
                // try は、キャンセルを受け止めるもの（#305）だけ書ける。ほかの try は TryStatements で案内する
                for (SyntaxNode n = statement.Parent; n != null && !(n is MethodDeclarationSyntax); n = n.Parent)
                    if (n is UsingStatementSyntax || n is LockStatementSyntax)
                    {
                        Error(aw, Loc.T("using・lock の中の await は未対応です（コルーチンと同じ）",
                            "await inside using or lock is not supported (same as coroutines)"));
                        return;
                    }
                    else if (n is TryStatementSyntax tryStatement && !IsCatchingTry(tryStatement))
                        return;

                _inTry = CatchingTryOf(statement) != null;
                try
                {
                    AwaitStatementCore(statement, aw, ref temp);
                }
                finally
                {
                    _inTry = false;
                }
            }

            private void AwaitStatementCore(SyntaxNode statement, AwaitExpressionSyntax aw, ref int temp)
            {
                ExpressionSyntax operand = aw.Expression;
                while (operand is ParenthesizedExpressionSyntax p)
                    operand = p.Expression;
                string code = null, value = null;
                bool block = false;
                ExpressionSyntax suppressed = operand is InvocationExpressionSyntax outerCall ? SuppressedOf(outerCall) : null;
                TaskVar held = suppressed == null ? VarAt(operand) : null;
                if (_inTry && suppressed == null && (held != null || operand is InvocationExpressionSyntax groupCall && IsGroupWait(groupCall)))
                {
                    Error(operand, Loc.T("catch (OperationCanceledException) の try の中で、UniTask の変数・WhenAll・WhenAny を await するのは未対応です",
                        "Awaiting a UniTask variable, WhenAll or WhenAny inside a try with catch (OperationCanceledException) is not supported"));
                    return;
                }
                if (suppressed != null)
                    code = SuppressCode(suppressed, ref temp, out value, out block);
                else if (held != null && held.External != null)
                {
                    // ToUniTask の変数（#298）：中身は待つもの X。文の await X.ToUniTask() と同じ待ち
                    Use(operand);
                    string pending = string.Format(held.External.Pending, held.Handle);
                    // トークンつきのもの（#296）を入れることがある変数は、トークン（名前 + __ct。なければ null）を見ながら毎フレーム待つ。
                    // もう終わったものは、あとでトークンが止まっても続く（UniTask と同じく、完了が先。止まったかは、終わっていないときだけ見る。#301）
                    code = held.Token != null
                        ? $"if ({pending}) {Stop(held.Token, held.External.CancelOf(held.Handle))}{PollWait(pending, held.Token, held.External.CancelOf(held.Handle))}"
                        : $"if ({pending}) yield return __co_wx({held.Handle}, \"{held.External.Key}\");";
                    value = held.Result == null ? null : held.External.ValueOf(held.Handle);
                    block = true;
                }
                else if (held != null)
                {
                    Use(operand);
                    code = $"yield return {held.Handle};";
                    value = held.Result == null ? null : $"(({TypeText(held.Result)}){held.Holder}[0])";
                }
                else if (operand is InvocationExpressionSyntax inv)
                {
                    code = AwaitCode(inv, ref temp, out value, out block);
                    // catch (OperationCanceledException) の try の中の async メソッドの子（#305）：#304 と同じく印を付けて待ち、
                    // 子がキャンセルで終わったら、再開したところで catch へ飛ぶ（コルーチンの段が throw を catch の位置へのジャンプにする）
                    if (code != null && _inTry && AsyncOf(inv) != null)
                    {
                        code = $"__co_sx(__s); {code} if (__co_cx(__s)) {ThrowCanceled}";
                        block = true;
                    }
                }
                if (code == null)
                {
                    // ToUniTask() を入れた変数（var t = req.ToUniTask();）は、ToUniTask の残りのエラーで案内するので、ここでは出さない（#298）
                    if (suppressed == null && !(operand is InvocationExpressionSyntax) && !HoldsToUniTask(operand))
                        Error(operand, Loc.T("この await は未対応です。UniTask.Yield()・NextFrame()・Delay(...)・DelayFrame(n)・WaitUntil(...)・WaitWhile(...)・WhenAll(...)・WhenAny(...)、async メソッドの呼び出し、または UniTask の変数を await してください",
                            "This await is not supported. Await UniTask.Yield(), NextFrame(), Delay(...), DelayFrame(n), WaitUntil(...), WaitWhile(...), WhenAll(...), WhenAny(...), a call to an async method or a UniTask variable"));
                    return;
                }

                string original = statement.ToString();
                switch (statement)
                {
                    // _ = await Foo(); は、値を捨てて待つ（#212）
                    case ExpressionStatementSyntax discarded when discarded.Expression is AssignmentExpressionSyntax toDiscard && IsDiscard(toDiscard.Left):
                        _edits.Add(discarded.Span, KeepLines(block ? $"{{ {code} }}" : code, original));
                        break;
                    case ExpressionStatementSyntax es when es.Expression is AssignmentExpressionSyntax asg:
                    {
                        if (value == null || asg.Left.DescendantNodesAndSelf().Any(x => x is InvocationExpressionSyntax || x is AwaitExpressionSyntax))
                        {
                            Error(asg, value == null
                                ? Loc.T("値を返さない await の結果は、代入できません", "The result of an await that returns no value cannot be assigned")
                                : Loc.T("await の値を代入する左側には、変数・フィールド・要素を書いてください（メソッドの呼び出しは、評価の順番が変わるため未対応です）",
                                    "Write a variable, field or element on the left side of an assignment of an await (a method call is not supported because the evaluation order would change)"));
                            return;
                        }
                        // var (a, b) = await ...; は、宣言した変数があとで使えるよう、{ } で囲まない
                        string assignment = $"{code} {_edits.Take(asg.Left)} = {value};";
                        _edits.Add(es.Span, KeepLines(asg.Left is DeclarationExpressionSyntax ? assignment : "{ " + assignment + " }", original));
                        break;
                    }
                    case ExpressionStatementSyntax es:
                        _edits.Add(es.Span, KeepLines(block ? $"{{ {code} }}" : code, original));
                        break;
                    case LocalDeclarationStatementSyntax ld:
                    {
                        if (value == null)
                        {
                            Error(aw, Loc.T("値を返さない await の結果は、変数に入れられません", "The result of an await that returns no value cannot be stored in a variable"));
                            return;
                        }
                        _edits.Add(ld.Span, KeepLines($"{code} {ld.Declaration.Type} {ld.Declaration.Variables[0].Identifier.ValueText} = {value};", original));
                        break;
                    }
                    case ReturnStatementSyntax r:
                    {
                        AsyncMethod owner = OwnerOf(r);
                        if (value == null || owner?.ResultType == null)
                        {
                            Error(aw, Loc.T("return await は、値を返す async メソッド（UniTask<T>）の中で、値を返す async メソッドを await する形だけで書けます",
                                "return await can only be used in an async method returning a value (UniTask<T>) to await an async method that returns a value"));
                            return;
                        }
                        _edits.Add(r.Span, KeepLines($"{{ {code} __ar[0] = (object)(({TypeText(owner.ResultType)}){value}); yield break; }}", original));
                        break;
                    }
                }
            }

            /// <summary>X.SuppressCancellationThrow()（UniTask・UniTask&lt;T&gt; のもの。#304）なら X（括弧は外す）。ほかは null</summary>
            private ExpressionSyntax SuppressedOf(InvocationExpressionSyntax inv)
            {
                if (!(inv.Expression is MemberAccessExpressionSyntax access) || access.Name.Identifier.ValueText != "SuppressCancellationThrow" || inv.ArgumentList.Arguments.Count != 0)
                    return null;
                if (!(_model.GetSymbolInfo(inv).Symbol is IMethodSymbol m) || m.ContainingNamespace?.ToDisplayString() != "Cysharp.Threading.Tasks")
                    return null;
                ExpressionSyntax x = access.Expression;
                while (x is ParenthesizedExpressionSyntax p)
                    x = p.Expression;
                return x;
            }

            /// <summary>
            /// await X.SuppressCancellationThrow()（#304）：キャンセルされても止まらず、値は、X が値を返さないものなら bool（キャンセルされたか）、
            /// 値を返すものなら (IsCanceled, Result)（キャンセルされたら Result は既定の値）。
            /// X が async メソッドの呼び出しなら、待つ前に __co_sx で印を付け、子がキャンセルで終わっても親を終わらせずに再開させ、__co_cx で読む。
            /// ほかの待ち（UniTask.Delay など・ToUniTask・LoadStringAsync・RequestSerializationAsync）は、待ちを do { } while (false) で囲み、
            /// キャンセルの確かめ（Stop）で、終えるかわりに印を立てて抜ける
            /// </summary>
            private string SuppressCode(ExpressionSyntax x, ref int temp, out string value, out bool block)
            {
                value = null;
                block = true;
                if (!(x is InvocationExpressionSyntax inv) || VarAt(x) != null
                    || _model.GetSymbolInfo(inv).Symbol is IMethodSymbol whenMethod && whenMethod.IsStatic && whenMethod.ContainingType.ToDisplayString() == UniTaskName
                       && (whenMethod.Name == "WhenAll" || whenMethod.Name == "WhenAny"))
                {
                    Error(x, Loc.T("SuppressCancellationThrow() は、async メソッドの呼び出しと、UniTask.Delay などの待ち・ToUniTask()・LoadStringAsync()・RequestSerializationAsync() にだけ付けられます（UniTask の変数・WhenAll・WhenAny は未対応です）",
                        "SuppressCancellationThrow() can only be used on a call to an async method, a wait such as UniTask.Delay, ToUniTask(), LoadStringAsync() or RequestSerializationAsync() (a UniTask variable, WhenAll and WhenAny are not supported)"));
                    return null;
                }
                string flag = $"__cx{temp++}";
                ITypeSymbol result = (_model.GetTypeInfo(inv).Type as INamedTypeSymbol)?.TypeArguments.FirstOrDefault();
                AsyncMethod target = AsyncOf(inv);
                string inner, innerValue;
                bool innerBlock;
                if (target != null)
                {
                    inner = AwaitCode(inv, ref temp, out innerValue, out innerBlock);
                    if (inner == null)
                        return null;
                    if (innerValue != null)
                        innerValue = $"({flag} ? default({TypeText(result)}) : {innerValue})";
                    value = innerValue == null ? flag : $"(IsCanceled: {flag}, Result: {innerValue})";
                    return $"__co_sx(__s); {inner} bool {flag} = __co_cx(__s);";
                }
                _suppress = flag;
                try
                {
                    inner = AwaitCode(inv, ref temp, out innerValue, out innerBlock);
                }
                finally
                {
                    _suppress = null;
                }
                if (inner == null)
                    return null;
                if (innerValue == null)
                {
                    value = flag;
                    return $"bool {flag} = false; do {{ {inner} }} while (false);";
                }
                string r = $"__cr{temp++}";
                string type = TypeText(result);
                value = $"(IsCanceled: {flag}, Result: {r})";
                return $"bool {flag} = false; {type} {r} = default({type}); do {{ {inner} if (!{flag}) {r} = {innerValue}; }} while (false);";
            }

            /// <summary>
            /// await の式の、書き換え先の文（書けないものはエラーにして null）。値を返すもの（UniTask&lt;T&gt;・WhenAll）は、value に読み出す式を返し、
            /// block は、文が複数（置き場の宣言を含む）で、単独の文として置くときは { } で囲むもの
            /// </summary>
            private string AwaitCode(InvocationExpressionSyntax inv, ref int temp, out string value, out bool block)
            {
                value = null;
                block = false;
                AsyncMethod target = AsyncOf(inv);
                if (target != null)
                {
                    if (target.ResultType == null)
                    {
                        string call = CallCode(inv, null);
                        return call == null ? null : $"yield return {call};";
                    }
                    string holder = $"__ar{temp++}";
                    string valueCall = CallCode(inv, holder);
                    if (valueCall == null)
                        return null;
                    value = $"(({TypeText(target.ResultType)}){holder}[0])";
                    block = true;
                    return $"object[] {holder} = __co_h(); yield return {valueCall};";
                }
                ExternalWaits.Kind external = ExternalWaits.Of(_model.GetSymbolInfo(inv).Symbol as IMethodSymbol);
                if (external != null)
                    return ToUniTaskCode(inv, external, ref temp, out value, out block);
                if (!(_model.GetSymbolInfo(inv).Symbol is IMethodSymbol method) || !method.IsStatic || method.ContainingType.ToDisplayString() != UniTaskName)
                {
                    Error(inv, Loc.T("この await は未対応です。UniTask.Yield()・NextFrame()・Delay(...)・DelayFrame(n)・WaitUntil(...)・WaitWhile(...)・WhenAll(...)・WhenAny(...)、async メソッドの呼び出し、または UniTask の変数を await してください",
                        "This await is not supported. Await UniTask.Yield(), NextFrame(), Delay(...), DelayFrame(n), WaitUntil(...), WaitWhile(...), WhenAll(...), WhenAny(...), a call to an async method or a UniTask variable"));
                    return null;
                }

                Dictionary<string, ExpressionSyntax> args = ArgumentsOf(inv, method);
                // CancellationToken の引数（#225）。default・None・destroyCancellationToken は、止まらないトークンなので、ふつうの待ちにする。
                // 書き換えたトークンの式は、Take で取り込む（文の書き換えと重ならないように）
                string token = null, ct = null;
                foreach (KeyValuePair<string, ExpressionSyntax> arg in args)
                    if (_model.GetTypeInfo(arg.Value).ConvertedType?.ToDisplayString() == CancellationTokenName)
                    {
                        string text = _edits.Take(arg.Value);
                        if (!IsNoToken(arg.Value))
                        {
                            token = text;
                            ct = $"__ct{temp++}";
                        }
                    }
                if (ct != null && method.Name != "Yield" && method.Name != "NextFrame" && method.Name != "DelayFrame" && method.Name != "Delay"
                    && method.Name != "WaitUntil" && method.Name != "WaitWhile")
                {
                    Error(inv, Loc.T($"UniTask.{method.Name} の CancellationToken は未対応です", $"A CancellationToken of UniTask.{method.Name} is not supported"));
                    return null;
                }

                switch (method.Name)
                {
                    case "Yield":
                    case "NextFrame":
                        return ct == null ? "yield return null;" : $"{{ {TokenTypeText} {ct} = {token}; {Stop(ct)}yield return null; {Stop(ct)}}}";
                    case "DelayFrame":
                    {
                        if (!args.TryGetValue("delayFrameCount", out ExpressionSyntax count))
                            return null;
                        // UniTask の DelayFrame(n) は n フレーム、DelayFrame(0) は Yield と同じ（1 フレーム）
                        string i = $"__af{temp++}";
                        string loop = $"for (int {i} = UnityEngine.Mathf.Max(({Arg(count)}), 1); {i} > 0; {i}--) " + (ct == null ? "yield return null;" : $"{{ yield return null; {Stop(ct)}}}");
                        return ct == null ? loop : $"{{ {TokenTypeText} {ct} = {token}; {Stop(ct)}{loop} }}";
                    }
                    case "Delay":
                        return DelayCode(inv, args, ct, token);
                    case "WaitUntil":
                    case "WaitWhile":
                    {
                        if (!args.TryGetValue("predicate", out ExpressionSyntax predicate))
                            return null;
                        if (ct == null)
                            return $"yield return new UnityEngine.{method.Name}({Arg(predicate)});";
                        string condition = PredicateBody(predicate);
                        if (condition == null)
                            return null;
                        string wait = method.Name == "WaitUntil"
                            ? $"new UnityEngine.WaitUntil(() => !{Live(ct)} || ({condition}))"
                            : $"new UnityEngine.WaitWhile(() => {Live(ct)} && ({condition}))";
                        return $"{{ {TokenTypeText} {ct} = {token}; {Stop(ct)}yield return {wait}; {Stop(ct)}}}";
                    }
                    case "WhenAll":
                        return WhenAllCode(inv, method, ref temp, out value, out block);
                    case "WhenAny":
                        return WhenAnyCode(inv, method, ref temp, out value, out block);
                }
                Error(inv, Loc.T($"UniTask.{method.Name} は未対応です。Yield()・NextFrame()・Delay(...)・DelayFrame(n)・WaitUntil(...)・WaitWhile(...)・WhenAll(...)・WhenAny(...) が使えます",
                    $"UniTask.{method.Name} is not supported. Yield(), NextFrame(), Delay(...), DelayFrame(n), WaitUntil(...), WaitWhile(...), WhenAll(...) and WhenAny(...) can be used"));
                return null;
            }

            /// <summary>
            /// await X.ToUniTask()（#295）→ T __xw0 = X; if (まだ終わっていない) yield return __co_wx(__xw0, "種類");（値は __xw0 そのもの）。
            /// コルーチンの段が、__co_wx を「止めて、完了のイベントで再開する」形にする（ExternalWaits）
            /// </summary>
            private string ToUniTaskCode(InvocationExpressionSyntax inv, ExternalWaits.Kind kind, ref int temp, out string value, out bool block)
            {
                value = null;
                block = true;
                string token = TokenOf(inv);
                string handle = HandleOf(inv, kind);
                if (handle == null)
                    return null;
                string x = $"__xw{temp++}";
                value = kind.HasValue ? kind.ValueOf(x) : null;
                if (token == null)
                    return $"{kind.HandleTypeText} {x} = {handle}; if ({string.Format(kind.Pending, x)}) yield return __co_wx({x}, \"{kind.Key}\");";
                // トークンつき（#296）：止まっていたら始めない（LoadStringAsync などは頼まない）。待つあいだは、終わったか・止まったかを毎フレーム見る
                string ct = $"__ct{temp++}";
                // 待っているものを止める文（#306。VRCTween は Kill、#308。画像の読み込みは Dispose）は、ハンドルを作ったあとの確かめにだけ付ける
                string kill = kind.CreateFormat != null ? null : kind.CancelOf(x);
                string check = $"{TokenTypeText} {ct} = {token}; {Stop(ct, kill)}";
                string made = $"{kind.HandleTypeText} {x} = {handle}; ";
                return (kind.CreateFormat != null ? check + made : made + check) + PollWait(string.Format(kind.Pending, x), ct, kind.CancelOf(x));
            }

            /// <summary>
            /// トークンつきの待ち（#296）：まだ終わっていないあいだ、1 フレームずつ待ち、止まったら（終わっていなければ）そのコルーチンを終える。
            /// onCancel は、止まったときに先にする文（#306。VRCTween の Kill、#308。画像の読み込みの Dispose）
            /// </summary>
            private string PollWait(string pending, string ct, string onCancel = null) => $"while ({pending}) {{ yield return null; if ({pending}) {Stop(ct, onCancel)}}}";

            /// <summary>
            /// ToUniTask・LoadStringAsync・RequestSerializationAsync の CancellationToken の引数（#296）を書き換えた式。
            /// ない・止まらないトークン（destroyCancellationToken など）なら null（トークンなしと同じ、完了のイベントで再開する待ち）
            /// </summary>
            private string TokenOf(InvocationExpressionSyntax call)
            {
                var method = (IMethodSymbol)_model.GetSymbolInfo(call).Symbol;
                if (!ArgumentsOf(call, method).TryGetValue(ExternalWaits.TokenParameter, out ExpressionSyntax e))
                    return null;
                string text = _edits.Take(e);
                return IsNoToken(e) || IsNullText(text) ? null : text;
            }

            /// <summary>変数・フィールドの初期化子が X.ToUniTask() か（var t = req.ToUniTask();）</summary>
            private bool HoldsToUniTask(ExpressionSyntax operand)
            {
                ISymbol symbol = _model.GetSymbolInfo(operand).Symbol;
                if (!(symbol is ILocalSymbol) && !(symbol is IFieldSymbol))
                    return false;
                return symbol.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<VariableDeclaratorSyntax>()
                    .Any(d => d.Initializer?.Value is InvocationExpressionSyntax init && d.SyntaxTree == _model.SyntaxTree
                        && ExternalWaits.Of(_model.GetSymbolInfo(init).Symbol as IMethodSymbol) != null);
            }

            /// <summary>X.ToUniTask() の X（拡張メソッドの書き方と、静的メソッドの書き方 ToUniTask(X) の両方）</summary>
            private ExpressionSyntax ReceiverOf(InvocationExpressionSyntax inv)
            {
                var method = (IMethodSymbol)_model.GetSymbolInfo(inv).Symbol;
                return method.ReducedFrom != null && inv.Expression is MemberAccessExpressionSyntax access
                    ? access.Expression
                    : inv.ArgumentList.Arguments.FirstOrDefault()?.Expression;
            }

            /// <summary>
            /// X.ToUniTask()・this.LoadStringAsync(url) の、待つもの（ハンドル）を作る式（X そのもの、または __co_sl(url) など）。書けなければエラーにして null
            /// </summary>
            private string HandleOf(InvocationExpressionSyntax call, ExternalWaits.Kind kind)
            {
                ExpressionSyntax receiver = ReceiverOf(call);
                if (receiver == null)
                    return null;
                if (kind.CreateFormat == null)
                    return NotifiesThis(receiver, kind) ? Arg(receiver) : null;
                // this.LoadStringAsync(url)（#293）：完了の知らせは this に届くので、this（base）に付けた形だけ
                ExpressionSyntax self = receiver;
                while (self is ParenthesizedExpressionSyntax || self is CastExpressionSyntax)
                    self = self is ParenthesizedExpressionSyntax sp ? sp.Expression : ((CastExpressionSyntax)self).Expression;
                if (!(self is ThisExpressionSyntax || self is BaseExpressionSyntax))
                {
                    Error(receiver, Loc.T($"{kind.Method} は、this.{kind.Method}(...) の形で書いてください（完了の知らせは、await を書いたビヘイビアに届きます）",
                        $"Write {kind.Method} as this.{kind.Method}(...) (the completion is reported to the behaviour that awaits)"));
                    return null;
                }
                // this.RequestSerializationAsync()（#294）：同期の方式が Manual のクラスだけ（Continuous は勝手に同期し、None は同期しない）
                if (kind.ManualSyncOnly && !IsManualSync(_model.GetDeclaredSymbol(_cls) as INamedTypeSymbol))
                {
                    Error(receiver, Loc.T($"{kind.Method}() は、[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] のクラスだけで使えます（同期の方式が Manual のときだけ、RequestSerialization で同期します）",
                        $"{kind.Method}() can only be used in a class with [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] (RequestSerialization only syncs in Manual sync mode)"));
                    return null;
                }
                if (kind.CreateArgument == null)
                    return kind.CreateFormat;
                var method = (IMethodSymbol)_model.GetSymbolInfo(call).Symbol;
                if (!ArgumentsOf(call, method).TryGetValue(kind.CreateArgument, out ExpressionSyntax argument))
                    return null;
                return string.Format(kind.CreateFormat, Arg(argument));
            }

            /// <summary>クラス（なければ基底）に [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] が付いているか（いちばん近いものを見る）</summary>
            private static bool IsManualSync(INamedTypeSymbol type)
            {
                for (INamedTypeSymbol t = type; t != null; t = t.BaseType)
                    foreach (AttributeData a in t.GetAttributes())
                    {
                        if (a.AttributeClass?.ToDisplayString() != "UdonSharp.UdonBehaviourSyncModeAttribute" || a.ConstructorArguments.Length == 0)
                            continue;
                        TypedConstant mode = a.ConstructorArguments[0];
                        return mode.Type is INamedTypeSymbol e
                               && e.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && Equals(f.ConstantValue, mode.Value) && f.Name == "Manual");
                    }
                return false;
            }

            /// <summary>
            /// 作る関数（VRCAsyncGPUReadback.Request など）をその場で呼んで ToUniTask() するときは、完了の知らせを受けるビヘイビアに this を渡しているか。
            /// ほかのビヘイビアを渡すと、完了のイベントがそちらに届き、ここの await は再開しないので、エラーにする（変数に入れたものは、確かめられない）
            /// </summary>
            private bool NotifiesThis(ExpressionSyntax receiver, ExternalWaits.Kind kind)
            {
                ExpressionSyntax e = receiver;
                while (e is ParenthesizedExpressionSyntax p)
                    e = p.Expression;
                if (!(e is InvocationExpressionSyntax factory) || !(_model.GetSymbolInfo(factory).Symbol is IMethodSymbol f)
                    || f.Name != kind.FactoryMethod || f.ContainingType?.ToDisplayString() != kind.FactoryType)
                    return true;
                if (!ArgumentsOf(factory, f).TryGetValue(kind.ReceiverParameter, out ExpressionSyntax target))
                    return true;
                ExpressionSyntax t = target;
                while (t is ParenthesizedExpressionSyntax || t is CastExpressionSyntax)
                    t = t is ParenthesizedExpressionSyntax tp ? tp.Expression : ((CastExpressionSyntax)t).Expression;
                if (t is ThisExpressionSyntax)
                    return true;
                Error(target, Loc.T($"await で待つときは、{kind.FactoryMethod} の完了の知らせを受けるビヘイビア（{kind.ReceiverParameter}）に this を渡してください。ほかのビヘイビアに知らせると、この await は再開しません",
                    $"When awaiting, pass this as the behaviour that receives the completion of {kind.FactoryMethod} ({kind.ReceiverParameter}). If another behaviour is notified, this await never resumes"));
                return false;
            }

            /// <summary>
            /// await UniTask.WhenAll(A(), B()) → 子を全部始めて、順に待つ。値を返すもの（同じ型 T）は、値を T[] にして返す（var r = await ...; ）。
            /// 先に終わったものを待つ動きは、コルーチンの「終わったものを待つ」と同じ（#174）。
            /// X.ToUniTask() の子（#298）は、文の await と同じく、まだ終わっていなければ完了のイベントで再開する待ち（値は X そのもの）
            /// </summary>
            private string WhenAllCode(InvocationExpressionSyntax inv, IMethodSymbol method, ref int temp, out string value, out bool block)
            {
                value = null;
                block = true;
                var starts = new StringBuilder();
                List<TaskElement> elements = ElementsOf(inv, "WhenAll", starts, ref temp);
                if (elements == null)
                    return null;
                // 値を返すかは、WhenAll の戻り値の型で決める。UniTask<T> は UniTask に暗黙に変換できるので、値を返さない WhenAll には、
                // 値を返すもの（async・ToUniTask）も混ぜて並べられる（#298。値は捨てる）
                ITypeSymbol resultArgument = method.ReturnType is INamedTypeSymbol rt && rt.TypeArguments.Length == 1 ? rt.TypeArguments[0] : null;
                bool generic = resultArgument != null;
                string elementType = generic && elements[0].Result != null ? TypeText(elements[0].Result) : null;
                if (generic && elements.Any(t => t.Result == null))
                {
                    Error(inv, Loc.T("UniTask.WhenAll に並べる async メソッド・変数は、すべて値を返さないか、すべて値を返してください",
                        "The async methods and variables in UniTask.WhenAll must all return no value, or all return a value"));
                    return null;
                }
                // 値を返す WhenAll は、引数が 2〜15 個なら、本物の UniTask ではタプル（T1, T2, ...）を返す。params の形（1 個）は配列を返す
                bool asArray = resultArgument is IArrayTypeSymbol;
                bool asTuple = resultArgument is INamedTypeSymbol nt && nt.IsTupleType;
                if (generic && !asArray && !asTuple)
                {
                    Error(inv, Loc.T("この UniTask.WhenAll の値の受け取り方は未対応です", "This way of taking the value of UniTask.WhenAll is not supported"));
                    return null;
                }

                var waits = new StringBuilder();
                var reads = new List<string>();
                // トークンつきの ToUniTask の子があるとき（#296）は、全部が終わるまで 1 フレームずつ見て、まだ終わっていない子のトークンが止まったら終える
                // （本物の WhenAll も、子のどれかがキャンセルされたら、ほかを待たずにキャンセルになる）。async の子は、そのあとで順に待つ（キャンセルを親に伝えるため）
                // UniTask の待ちの子（#311）があるときも、同じく 1 フレームずつ見る（待ちの子はコルーチンでないので、見ていないと終わりが分からない）
                bool poll = elements.Any(e => e.Token != null || e.Poll != null);
                if (poll)
                {
                    string updates = Updates(elements);
                    waits.Append($"{updates}while ({string.Join(" || ", elements.Select(e => $"({e.Pending})"))}) {{ {CancelChecks(elements)}yield return null; {updates}}} ");
                }
                foreach (TaskElement e in elements)
                {
                    if (e.Poll != null)
                        continue;
                    if (e.External == null)
                        waits.Append($"yield return {e.Handle}; ");
                    else if (!poll)
                        waits.Append($"if ({e.Pending}) yield return __co_wx({e.Handle}, \"{e.External.Key}\"); ");
                    if (generic)
                        reads.Add($"({TypeText(e.Result)}){e.Value}");
                }
                if (generic)
                    value = asTuple ? $"({string.Join(", ", reads)})" : $"new {elementType}[] {{ {string.Join(", ", reads)} }}";
                return (starts.ToString() + waits.ToString()).TrimEnd();
            }

            /// <summary>WhenAll・WhenAny に並べた 1 つ（async の呼び出し、UniTask の変数、または X.ToUniTask()）</summary>
            private sealed class TaskElement
            {
                /// <summary>async の子：始めたコルーチン（Coroutine）。ToUniTask の子：待つもの X を入れた一時変数</summary>
                public string Handle;
                public string Holder;
                public ITypeSymbol Result;
                /// <summary>ToUniTask の子（#298）の種類。async の子は null</summary>
                public ExternalWaits.Kind External;
                /// <summary>ToUniTask の子に渡したトークン（#296。int[][] の変数）。なければ null</summary>
                public string Token;

                /// <summary>値の取り出し方（型は object か Result）。async の子は値の置き場、ToUniTask の子は待つものそのもの</summary>
                public string Value => External != null ? External.ValueOf(Handle) : Holder + "[0]";

                /// <summary>UniTask.Delay・DelayFrame・Yield・NextFrame・WaitUntil・WaitWhile の子（#311）の、まだ終わっていない条件。ほかの子は null</summary>
                public string Poll;
                /// <summary>WaitUntil・WaitWhile の子（#311）の、条件が成り立ったら印を立てる文。待ち始めと毎フレームの再開のあとに置く。ほかは null</summary>
                public string Update;

                /// <summary>まだ終わっていない条件</summary>
                public string Pending => Poll ?? (External != null ? string.Format(External.Pending, Handle) : $"__co_alive({Handle})");
            }

            /// <summary>
            /// WhenAll・WhenAny の引数の UniTask の待ち（#311）。コルーチンは始めず、WhenAll・WhenAny が毎フレーム見る「まだ終わっていない条件」にする。
            /// 文の await と同じく、どれも少なくとも 1 フレーム待つ（start は、待ち始めたフレームの変数）。
            ///   Yield()・NextFrame() → 待ち始めの次のフレーム。DelayFrame(n) → n フレーム後（0 以下は 1）。Delay(...) → 期限を過ぎたフレーム（Time.time、timeScale に左右されないものは realtimeSinceStartup）。
            ///   WaitUntil(f)・WaitWhile(f) → 待ち始めと毎フレーム条件を見て、成り立ったら（外れたら）印を立て、印があり待ち始めのフレームを過ぎたら終わり（文の await と同じく、待ち始めに成り立っていても次のフレーム）。
            /// 引数（フレーム数・時間）は、並べた順に、待ち始めに 1 回だけ計算する。CancellationToken は、文の await と同じく、待ち始めに止まっていたら始めず、まだ終わっていないうちに止まったら終える
            /// </summary>
            private TaskElement WaitElement(InvocationExpressionSyntax call, IMethodSymbol method, string start, StringBuilder starts, ref int temp)
            {
                Dictionary<string, ExpressionSyntax> args = ArgumentsOf(call, method);
                string token = null, ct = null;
                foreach (KeyValuePair<string, ExpressionSyntax> arg in args)
                    if (_model.GetTypeInfo(arg.Value).ConvertedType?.ToDisplayString() == CancellationTokenName)
                    {
                        string text = _edits.Take(arg.Value);
                        if (!IsNoToken(arg.Value) && !IsNullText(text))
                        {
                            token = text;
                            ct = $"__ct{temp++}";
                        }
                    }
                const string frame = "UnityEngine.Time.frameCount";
                string first = $"{frame} <= {start}";
                string v = $"__wv{temp++}";
                string declare = "", poll, update = null;
                switch (method.Name)
                {
                    case "Yield":
                    case "NextFrame":
                        poll = first;
                        break;
                    case "DelayFrame":
                    {
                        if (!args.TryGetValue("delayFrameCount", out ExpressionSyntax count))
                            return null;
                        declare = $"int {v} = {start} + UnityEngine.Mathf.Max(({_edits.Take(count)}), 1); ";
                        poll = $"{frame} < {v}";
                        break;
                    }
                    case "Delay":
                    {
                        if (!DelayParts(args, false, out string seconds, out bool realtime))
                            return null;
                        string now = realtime ? "UnityEngine.Time.realtimeSinceStartup" : "UnityEngine.Time.time";
                        declare = $"float {v} = {now} + ({seconds}); ";
                        poll = $"({first} || {now} < {v})";
                        break;
                    }
                    default:
                    {
                        if (!args.TryGetValue("predicate", out ExpressionSyntax predicate))
                            return null;
                        string condition = PredicateBody(predicate, true);
                        if (condition == null)
                            return null;
                        declare = $"bool {v} = false; ";
                        update = method.Name == "WaitUntil" ? $"if (!{v} && ({condition})) {v} = true; " : $"if (!{v} && !({condition})) {v} = true; ";
                        poll = $"({first} || !{v})";
                        break;
                    }
                }
                Pad(starts, call);
                if (ct != null)
                    starts.Append($"{TokenTypeText} {ct} = {token}; {Stop(ct)}");
                starts.Append(declare);
                return new TaskElement { Poll = poll, Update = update, Token = ct };
            }

            /// <summary>WaitUntil・WaitWhile の子（#311）の、条件を見る文（待ち始めと、毎フレームの再開のあと）</summary>
            private static string Updates(IEnumerable<TaskElement> elements) => string.Concat(elements.Select(e => e.Update));

            /// <summary>
            /// トークンつきの ToUniTask の子（#296）の、まだ終わっていないうちにトークンが止まったら終える文。
            /// 終える前に、トークンが止まった VRCTween の子を、まだ動いていれば全部 Kill し、画像の読み込みの子を、まだ読み込み中なら全部 Dispose する（#306・#308。本物も、子ごとにトークンで止める）
            /// </summary>
            private string CancelChecks(IList<TaskElement> elements)
            {
                string kills = string.Concat(elements.Where(f => f.Token != null && f.External?.CancelFormat != null)
                    .Select(f => $"if (!{Live(f.Token)}) {{ {f.External.CancelOf(f.Handle)} }}"));
                return string.Concat(elements.Where(e => e.Token != null).Select(e => $"if ({e.Pending}) {Stop(e.Token, kills)}"));
            }

            /// <summary>
            /// WhenAll・WhenAny の引数を、1 つずつ見る。async の呼び出しは、starts に、置き場の宣言と開始の文を足す（変数に入れたものは、もう始まっている）。
            /// 書けない引数は、エラーにして null
            /// </summary>
            private List<TaskElement> ElementsOf(InvocationExpressionSyntax inv, string name, StringBuilder starts, ref int temp)
            {
                var list = new List<TaskElement>();
                // UniTask の待ちの子（#311）の、待ち始めたフレームの変数（待ちの子がなければ null）
                string start = null;
                foreach (ArgumentSyntax a in inv.ArgumentList.Arguments)
                {
                    ExpressionSyntax e = a.Expression;
                    TaskVar v = VarAt(e);
                    if (v != null)
                    {
                        Use(e);
                        list.Add(new TaskElement { Handle = v.Handle, Holder = v.Holder, Result = v.Result, External = v.External, Token = v.Token });
                        continue;
                    }
                    InvocationExpressionSyntax call = e as InvocationExpressionSyntax;
                    if (call != null && _model.GetSymbolInfo(call).Symbol is IMethodSymbol tu && ExternalWaits.Of(tu) is ExternalWaits.Kind kind)
                    {
                        // X.ToUniTask()（#298）：X を並べた順に一時変数に入れる（作る関数を呼ぶのもこのとき）
                        string token = TokenOf(call);
                        string made = HandleOf(call, kind);
                        if (made == null)
                            return null;
                        string x = $"__xw{temp++}";
                        Pad(starts, call);
                        // トークンつき（#296）：止まっていたら始めない（並べた順に、文の await と同じ順で）
                        string ct = token == null ? null : $"__ct{temp++}";
                        string check = ct == null ? "" : $"{TokenTypeText} {ct} = {token}; {Stop(ct, kind.CreateFormat != null ? null : kind.CancelOf(x))}";
                        string declare = $"{kind.HandleTypeText} {x} = {made}; ";
                        starts.Append(kind.CreateFormat != null ? check + declare : declare + check);
                        list.Add(new TaskElement { Handle = x, Result = kind.HasValue ? ((INamedTypeSymbol)tu.ReturnType).TypeArguments[0] : null, External = kind, Token = ct });
                        continue;
                    }
                    if (call != null && _model.GetSymbolInfo(call).Symbol is IMethodSymbol wait && IsGroupableWait(wait))
                    {
                        // UniTask.Delay・DelayFrame・Yield・NextFrame・WaitUntil・WaitWhile（#311）：待ち始めたフレームは、最初の待ちの前に 1 回だけ取る
                        if (start == null)
                        {
                            start = $"__ws{temp++}";
                            Pad(starts, call);
                            starts.Append($"int {start} = UnityEngine.Time.frameCount; ");
                        }
                        TaskElement w = WaitElement(call, wait, start, starts, ref temp);
                        if (w == null)
                            return null;
                        list.Add(w);
                        continue;
                    }
                    AsyncMethod target = call == null ? null : AsyncOf(call);
                    if (target == null)
                    {
                        Error(inv, Loc.T($"UniTask.{name} は、async メソッドの呼び出し・async の呼び出しを入れた UniTask の変数・X.ToUniTask()・UniTask.Delay などの待ちを並べる形（{name}(A(), t, req.ToUniTask(), UniTask.DelayFrame(1))）だけで書けます（配列・List・引数に入れた UniTask は未対応です）",
                            $"UniTask.{name} can only list calls to async methods, UniTask variables that hold such a call, X.ToUniTask() and waits such as UniTask.Delay ({name}(A(), t, req.ToUniTask(), UniTask.DelayFrame(1))). A UniTask in an array, list or parameter is not supported"));
                        return null;
                    }
                    string handle = $"__w{temp++}";
                    string holder = null;
                    Pad(starts, call);
                    if (target.ResultType != null)
                    {
                        holder = $"__ar{temp++}";
                        starts.Append($"object[] {holder} = __co_h(); ");
                    }
                    string code = CallCode(call, holder);
                    if (code == null)
                        return null;
                    starts.Append($"UnityEngine.Coroutine {handle} = StartCoroutine({code}); ");
                    list.Add(new TaskElement { Handle = handle, Holder = holder, Result = target.ResultType });
                }
                if (list.Count == 0)
                {
                    Error(inv, Loc.T($"UniTask.{name} には、async メソッドの呼び出しを 1 つ以上並べてください", $"List one or more calls to async methods in UniTask.{name}"));
                    return null;
                }
                return list;
            }

            /// <summary>
            /// await UniTask.WhenAny(A(), B()) → 子を全部始めて、どれかが終わるまで 1 フレームごとに見る（残りは動き続ける）。
            /// X.ToUniTask() の子（#298）は、種類の「待つ条件」（done など）を見る（完了のイベントでは起きない）。
            /// 値は、終わったものの番号（UniTask&lt;int&gt;）、値を返すものは (winArgumentIndex, result)
            /// </summary>
            private string WhenAnyCode(InvocationExpressionSyntax inv, IMethodSymbol method, ref int temp, out string value, out bool block)
            {
                value = null;
                block = true;
                var starts = new StringBuilder();
                List<TaskElement> elements = ElementsOf(inv, "WhenAny", starts, ref temp);
                if (elements == null)
                    return null;
                // 戻り値の形（本物の UniTask のオーバーロード）：UniTask<int>（値なし）・(int winArgumentIndex, T result)（params）・
                // (int winArgumentIndex, T1 result1, T2 result2, ...)（2〜15 個）・(bool hasResultLeft, T result)（UniTask<T> と UniTask の 2 個）
                var tuple = (method.ReturnType as INamedTypeSymbol)?.TypeArguments[0] as INamedTypeSymbol;
                bool generic = tuple != null && tuple.IsTupleType;
                bool left = generic && tuple.TupleElements[0].Type.SpecialType == SpecialType.System_Boolean;
                if (left ? elements.Count != 2 || elements[0].Result == null || elements[1].Result != null
                         : generic && elements.Any(t => t.Result == null))
                {
                    Error(inv, Loc.T("UniTask.WhenAny に並べる async メソッド・変数は、すべて値を返さないか、すべて値を返してください",
                        "The async methods and variables in UniTask.WhenAny must all return no value, or all return a value"));
                    return null;
                }
                string index = $"__wi{temp++}";
                string pick = "-1";
                for (int i = elements.Count - 1; i >= 0; i--)
                    pick = $"!({elements[i].Pending}) ? {i} : {pick}";
                // トークンつきの ToUniTask の子（#296）は、まだ終わっていないうちにトークンが止まったら終える（本物の WhenAny も、キャンセルになる）
                // WaitUntil・WaitWhile の子（#311）は、待ち始めと毎フレームの再開のあとに条件を見る
                string updates = Updates(elements);
                string wait = $"{updates}while ({string.Join(" && ", elements.Select(e => $"({e.Pending})"))}) {{ {CancelChecks(elements)}yield return null; {updates}}} int {index} = {pick};";
                if (!generic)
                    value = index;
                else if (left)
                    value = $"(hasResultLeft: {index} == 0, result: {index} == 0 ? ({TypeText(elements[0].Result)}){elements[0].Value} : default({TypeText(elements[0].Result)}))";
                else if (tuple.TupleElements.Length == 2)
                {
                    // params の形：終わったものの値
                    string chain = "null";
                    for (int i = elements.Count - 1; i >= 0; i--)
                        chain = $"{index} == {i} ? (object){elements[i].Value} : {chain}";
                    value = $"(winArgumentIndex: {index}, result: ({TypeText(elements[0].Result)})({chain}))";
                }
                else
                {
                    // 2〜15 個の形：それぞれの値（終わったもの以外は、既定の値）
                    var parts = new List<string> { $"winArgumentIndex: {index}" };
                    for (int i = 0; i < elements.Count; i++)
                    {
                        string type = TypeText(elements[i].Result);
                        parts.Add($"result{i + 1}: {index} == {i} ? ({type}){elements[i].Value} : default({type})");
                    }
                    value = $"({string.Join(", ", parts)})";
                }
                return (starts.ToString() + wait).TrimEnd();
            }

            // ---- UniTask を入れる変数・フィールド（#210） --------------------------------------
            // UniTask の変数は Coroutine（開始したコルーチンの番号）にする。UniTask<T> は、戻り値の置き場の object[] を、変数の名前 + __ar の変数に持つ

            private sealed class TaskVar
            {
                /// <summary>書いてある形（x ・ this.x）</summary>
                public string Handle;
                public string Holder;
                public ITypeSymbol Result;
                /// <summary>ToUniTask の変数（#298）の種類。中身は待つもの X（Coroutine ではない）。async の変数は null</summary>
                public ExternalWaits.Kind External;
                /// <summary>ToUniTask の変数に、トークンつきのもの（#296）を入れることがあるなら、そのトークンを持つ変数（名前 + __ct）。なければ null</summary>
                public string Token;
            }

            private readonly HashSet<string> _taskNames = new HashSet<string>();

            /// <summary>ToUniTask の変数（#298）：X.ToUniTask() だけを入れる UniTask の変数・フィールドと、その種類</summary>
            private readonly Dictionary<ISymbol, ExternalWaits.Kind> _externalVars = new Dictionary<ISymbol, ExternalWaits.Kind>(SymbolEqualityComparer.Default);

            /// <summary>ToUniTask の変数のうち、トークンつきのもの（#296）を入れることがあるもの。トークンを、名前 + __ct の変数に持つ</summary>
            private readonly HashSet<ISymbol> _tokenVars = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

            /// <summary>X.ToUniTask(token) などに、止まるかもしれないトークン（止まらないトークン以外）を渡しているか（#296）</summary>
            private bool HasToken(InvocationExpressionSyntax call)
            {
                var method = _model.GetSymbolInfo(call).Symbol as IMethodSymbol;
                return method != null && ArgumentsOf(call, method).TryGetValue(ExternalWaits.TokenParameter, out ExpressionSyntax e) && !IsNoToken(e);
            }

            /// <summary>e が X.ToUniTask() なら、その種類（かっこは外す）</summary>
            private ExternalWaits.Kind ToUniTaskOf(ExpressionSyntax e, out InvocationExpressionSyntax call)
            {
                while (e is ParenthesizedExpressionSyntax p)
                    e = p.Expression;
                call = e as InvocationExpressionSyntax;
                return call == null ? null : ExternalWaits.Of(_model.GetSymbolInfo(call).Symbol as IMethodSymbol);
            }

            /// <summary>
            /// UniTask の変数・フィールドに入れるもの（初期化子・代入）を見て、X.ToUniTask() を入れるものを ToUniTask の変数にする（#298）。
            /// 1 つの変数に入れられるのは、同じ種類の ToUniTask だけ（async の呼び出しや、別の種類と混ぜるのはエラー）
            /// </summary>
            private void CollectExternalVars()
            {
                var kinds = new Dictionary<ISymbol, List<(SyntaxNode At, ExternalWaits.Kind Kind)>>(SymbolEqualityComparer.Default);
                void Add(ISymbol symbol, SyntaxNode at, ExpressionSyntax value)
                {
                    // フィールドは、組の全部のクラスから集めたもの（_fieldWaits）で決める（#301）
                    if (symbol == null || value == null || !_taskNames.Contains(symbol.Name) || symbol is IFieldSymbol)
                        return;
                    if (!kinds.TryGetValue(symbol, out var list))
                        kinds[symbol] = list = new List<(SyntaxNode, ExternalWaits.Kind)>();
                    list.Add((at, ToUniTaskOf(value, out _)));
                }
                foreach (SyntaxNode n in OwnNodes())
                {
                    if (n is VariableDeclaratorSyntax v && v.Initializer != null)
                        Add(_model.GetDeclaredSymbol(v), v, v.Initializer.Value);
                    else if (n is AssignmentExpressionSyntax a && a.IsKind(SyntaxKind.SimpleAssignmentExpression) && !(a.Right is AwaitExpressionSyntax)
                             && NameOf(a.Left) is SimpleNameSyntax name && _taskNames.Contains(name.Identifier.ValueText))
                        Add(_model.GetSymbolInfo(name).Symbol, a, a.Right);
                }
                foreach (var pair in kinds)
                {
                    ExternalWaits.Kind first = pair.Value.Select(k => k.Kind).FirstOrDefault(k => k != null);
                    if (first == null)
                        continue;
                    var wrong = pair.Value.FirstOrDefault(k => k.Kind != first);
                    if (wrong.At != null)
                    {
                        Error(wrong.At, MixedKindsMessage);
                        continue;
                    }
                    _externalVars[pair.Key] = first;
                    if (pair.Value.Any(k => k.At is VariableDeclaratorSyntax d ? ToUniTaskOf(d.Initializer.Value, out var c1) != null && HasToken(c1)
                            : ToUniTaskOf(((AssignmentExpressionSyntax)k.At).Right, out var c2) != null && HasToken(c2)))
                        _tokenVars.Add(pair.Key);
                }
                foreach (var pair in _fieldWaits.Kinds)
                    _externalVars[pair.Key] = pair.Value;
                _tokenVars.UnionWith(_fieldWaits.Tokens);
            }

            /// <summary>このクラスの、UniTask のフィールドへの代入（フィールド = 値）を集める（#301。フィールドは、ほかのクラスで宣言したものも）</summary>
            public void CollectFieldValues(FieldWaits into)
            {
                foreach (SyntaxNode n in OwnNodes())
                {
                    if (!(n is AssignmentExpressionSyntax a) || !a.IsKind(SyntaxKind.SimpleAssignmentExpression) || a.Right is AwaitExpressionSyntax)
                        continue;
                    // 型の名前・ToUniTask などの名前を書いた右辺だけを問い合わせる（ほかの代入は、UniTask のフィールドに入れられない）
                    SimpleNameSyntax name = NameOf(a.Left);
                    if (name == null || !(a.Right.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any()))
                        continue;
                    if (!(_model.GetSymbolInfo(name).Symbol is IFieldSymbol field) || !(field.Type is INamedTypeSymbol named) || named.Name != "UniTask" || !IsTaskType(field.Type))
                        continue;
                    ExternalWaits.Kind kind = ToUniTaskOf(a.Right, out InvocationExpressionSyntax call);
                    into.Add(field.OriginalDefinition, a, kind, kind != null && HasToken(call));
                }
            }
            private readonly HashSet<SimpleNameSyntax> _taskUses = new HashSet<SimpleNameSyntax>();

            private static bool IsTaskType(ITypeSymbol type)
            {
                if (type == null)
                    return false;
                string name = type.OriginalDefinition.ToDisplayString();
                return name == UniTaskName || name == UniTaskName + "<T>";
            }

            /// <summary>UniTask の名前を型に書いた（または var に async の呼び出しを入れた）変数・フィールドの名前を集める（以後の問い合わせは、この名前だけ）</summary>
            private void CollectTaskNames()
            {
                // partial のほかの部分・基底クラスで宣言した UniTask のフィールド（#301）
                for (ITypeSymbol t = _model.GetDeclaredSymbol(_cls) as INamedTypeSymbol; t != null && t.Locations.Any(l => l.IsInSource); t = t.BaseType)
                    foreach (IFieldSymbol f in t.GetMembers().OfType<IFieldSymbol>())
                        // 型の名前で先に絞る（タプルの型などを文字列にすると、Roslyn が例外を出すことがある）
                        if (!f.IsImplicitlyDeclared && f.Type is INamedTypeSymbol named && named.Name == "UniTask" && IsTaskType(f.Type))
                            _taskNames.Add(f.Name);
                foreach (SyntaxNode n in OwnNodes())
                {
                    if (!(n is VariableDeclarationSyntax d))
                        continue;
                    string text = d.Type.ToString();
                    bool named = text.IndexOf("UniTask", System.StringComparison.Ordinal) >= 0 && text.IndexOf("UniTaskVoid", System.StringComparison.Ordinal) < 0;
                    bool var = text == "var";
                    if (!named && !var)
                        continue;
                    foreach (VariableDeclaratorSyntax v in d.Variables)
                    {
                        ExpressionSyntax init = v.Initializer?.Value;
                        while (init is ParenthesizedExpressionSyntax p)
                            init = p.Expression;
                        if (named || init is InvocationExpressionSyntax call && (AsyncOf(call) != null || ExternalWaits.Of(_model.GetSymbolInfo(call).Symbol as IMethodSymbol) != null))
                            _taskNames.Add(v.Identifier.ValueText);
                    }
                }
            }

            private static SimpleNameSyntax NameOf(ExpressionSyntax e)
            {
                while (e is ParenthesizedExpressionSyntax p)
                    e = p.Expression;
                if (e is IdentifierNameSyntax id)
                    return id;
                if (e is MemberAccessExpressionSyntax access && access.Expression is ThisExpressionSyntax)
                    return access.Name as IdentifierNameSyntax;
                return null;
            }

            /// <summary>e が、UniTask の変数・フィールド（x ・ this.x）なら、その情報</summary>
            private TaskVar VarAt(ExpressionSyntax e)
            {
                SimpleNameSyntax name = NameOf(e);
                if (name == null || !_taskNames.Contains(name.Identifier.ValueText))
                    return null;
                ISymbol symbol = _model.GetSymbolInfo(name).Symbol;
                ITypeSymbol type = symbol is ILocalSymbol l ? l.Type : symbol is IFieldSymbol f ? f.Type : null;
                if (!IsTaskType(type))
                    return null;
                string text = name.Identifier.ValueText;
                string prefix = name.Parent is MemberAccessExpressionSyntax ? "this." : "";
                _externalVars.TryGetValue(symbol, out ExternalWaits.Kind external);
                return new TaskVar
                {
                    Handle = prefix + text,
                    Holder = external != null ? null : prefix + text + "__ar",
                    Result = type is INamedTypeSymbol nt && nt.TypeArguments.Length == 1 ? nt.TypeArguments[0] : null,
                    External = external,
                    Token = external != null && _tokenVars.Contains(symbol) ? prefix + text + "__ct" : null,
                };
            }

            /// <summary>書き換えた使い方として記録する（それ以外の使い方は、あとでエラーにする）</summary>
            private void Use(ExpressionSyntax e) => _taskUses.Add(NameOf(e));

            private bool IsTaskDeclaration(LocalDeclarationStatementSyntax ld)
            {
                VariableDeclarationSyntax d = ld.Declaration;
                string text = d.Type.ToString();
                if (text != "var" && (text.IndexOf("UniTask", System.StringComparison.Ordinal) < 0 || text.IndexOf("UniTaskVoid", System.StringComparison.Ordinal) >= 0))
                    return false;
                ExpressionSyntax init = d.Variables[0].Initializer?.Value;
                if (init is AwaitExpressionSyntax)
                    return false;
                if (text == "var" && !(init is InvocationExpressionSyntax call && (AsyncOf(call) != null || ToUniTaskOf(call, out _) != null)))
                    return false;
                return IsTaskType(_model.GetTypeInfo(d.Type).Type);
            }

            private bool IsTaskStatement(ExpressionStatementSyntax es)
            {
                if (es.Expression is AssignmentExpressionSyntax asg && asg.IsKind(SyntaxKind.SimpleAssignmentExpression) && !(asg.Right is AwaitExpressionSyntax))
                    return VarAt(asg.Left) != null;
                return es.Expression is InvocationExpressionSyntax inv && inv.ArgumentList.Arguments.Count == 0
                    && inv.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "Forget" && VarAt(access.Expression) != null;
            }

            /// <summary>フィールド UniTask t; → Coroutine t;（UniTask&lt;T&gt; は、置き場のフィールドも足す）</summary>
            private void TaskField(FieldDeclarationSyntax f)
            {
                string text = f.Declaration.Type.ToString();
                if (text.IndexOf("UniTask", System.StringComparison.Ordinal) < 0 || text.IndexOf("UniTaskVoid", System.StringComparison.Ordinal) >= 0)
                    return;
                ITypeSymbol type = _model.GetTypeInfo(f.Declaration.Type).Type;
                if (!IsTaskType(type))
                    return;
                if (f.Declaration.Variables.Count != 1 || f.Declaration.Variables[0].Initializer != null)
                {
                    Error(f, Loc.T("UniTask のフィールドは、1 つずつ、初期値なしで宣言してください（値は、async の呼び出しを代入します）",
                        "Declare a UniTask field one at a time without an initial value (assign a call to an async method to it)"));
                    return;
                }
                if (_externalVars.TryGetValue(_model.GetDeclaredSymbol(f.Declaration.Variables[0]), out ExternalWaits.Kind external))
                {
                    // ToUniTask のフィールド（#298）：待つもの X を持つ。トークンつきのもの（#296）を入れるなら、トークンのフィールドも足す
                    _edits.Add(f.Declaration.Type.Span, external.HandleTypeText);
                    if (_tokenVars.Contains(_model.GetDeclaredSymbol(f.Declaration.Variables[0])))
                        _edits.Add(new TextSpan(f.Span.End, 0), $" {CompanionModifiers(f)}{TokenTypeText} {f.Declaration.Variables[0].Identifier.ValueText}__ct;");
                    return;
                }
                _edits.Add(f.Declaration.Type.Span, "UnityEngine.Coroutine");
                if (type is INamedTypeSymbol nt && nt.TypeArguments.Length == 1)
                    _edits.Add(new TextSpan(f.Span.End, 0), $" {CompanionModifiers(f)}object[] {f.Declaration.Variables[0].Identifier.ValueText}__ar;");
            }

            /// <summary>
            /// UniTask のフィールドにつれて足すフィールド（__ar・__ct）の修飾子。元のフィールドと同じアクセスにする（派生クラス・partial のほかの部分の
            /// await からも使うため。#301）。public なら、Inspector に出ないよう [NonSerialized] を付ける
            /// </summary>
            private static string CompanionModifiers(FieldDeclarationSyntax f)
            {
                var access = f.Modifiers.Where(t => t.IsKind(SyntaxKind.PublicKeyword) || t.IsKind(SyntaxKind.ProtectedKeyword) || t.IsKind(SyntaxKind.InternalKeyword) || t.IsKind(SyntaxKind.PrivateKeyword))
                    .Select(t => t.ValueText).ToList();
                string text = access.Count == 0 ? "private" : string.Join(" ", access);
                if (f.Modifiers.Any(SyntaxKind.StaticKeyword))
                    text += " static";
                return (access.Contains("public") ? "[global::System.NonSerialized] " : "") + text + " ";
            }

            /// <summary>UniTask t = Foo(); ・ UniTask t; ・ t = Foo(); ・ t.Forget();</summary>
            private void TaskStatement(SyntaxNode statement)
            {
                string original = statement.ToString();
                if (statement is LocalDeclarationStatementSyntax ld)
                {
                    VariableDeclarationSyntax d = ld.Declaration;
                    if (d.Variables.Count != 1)
                    {
                        Error(ld, Loc.T("UniTask の変数は、1 つずつ宣言してください", "Declare a UniTask variable one at a time"));
                        return;
                    }
                    string name = d.Variables[0].Identifier.ValueText;
                    bool generic = _model.GetTypeInfo(d.Type).Type is INamedTypeSymbol nt && nt.TypeArguments.Length == 1;
                    ExpressionSyntax init = d.Variables[0].Initializer?.Value;
                    while (init is ParenthesizedExpressionSyntax p)
                        init = p.Expression;
                    string code;
                    if (_externalVars.TryGetValue(_model.GetDeclaredSymbol(d.Variables[0]), out ExternalWaits.Kind external))
                    {
                        // ToUniTask の変数（#298）：UniTask t = X.ToUniTask(); → T t = X;（トークンつき（#296）を入れることがあるなら、int[][] t__ct = トークン; も）
                        string x = "null", token = null;
                        if (init != null)
                        {
                            ToUniTaskOf(init, out InvocationExpressionSyntax tu);
                            token = TokenOf(tu);
                            x = HandleOf(tu, external);
                            if (x == null)
                                return;
                        }
                        code = $"{external.HandleTypeText} {name} = {x};";
                        if (_tokenVars.Contains(_model.GetDeclaredSymbol(d.Variables[0])))
                            code += $" {TokenTypeText} {name}__ct = {token ?? "null"};";
                    }
                    else if (init == null)
                        code = $"UnityEngine.Coroutine {name};" + (generic ? $" object[] {name}__ar;" : "");
                    else if (init is InvocationExpressionSyntax call && AsyncOf(call) != null)
                    {
                        string started = CallCode(call, generic ? name + "__ar" : null);
                        if (started == null)
                            return;
                        code = (generic ? $"object[] {name}__ar = __co_h(); " : "") + $"UnityEngine.Coroutine {name} = StartCoroutine({started});";
                    }
                    else
                    {
                        Error(init, Loc.T("UniTask の変数に入れられるのは、async メソッドの呼び出し・X.ToUniTask()・UniTask.Delay などの待ちだけです（Delay の TimeSpan は TimeSpan.FromSeconds(x) などの形、ignoreTimeScale は true か false で書いてください）", "Only a call to an async method, X.ToUniTask() or a wait such as UniTask.Delay can be stored in a UniTask variable (write the TimeSpan of Delay as TimeSpan.FromSeconds(x) and so on, and ignoreTimeScale as true or false)"));
                        return;
                    }
                    _edits.Add(ld.Span, KeepLines(code, original));
                    return;
                }
                var es = (ExpressionStatementSyntax)statement;
                if (es.Expression is AssignmentExpressionSyntax asg)
                {
                    TaskVar v = VarAt(asg.Left);
                    Use(asg.Left);
                    ExpressionSyntax right = asg.Right;
                    while (right is ParenthesizedExpressionSyntax p)
                        right = p.Expression;
                    if (v.External != null)
                    {
                        // ToUniTask の変数（#298）：t = X.ToUniTask(); → t = X;（種類は CollectExternalVars で確かめた）
                        if (ToUniTaskOf(right, out InvocationExpressionSyntax tu) != v.External)
                            return;
                        string token = TokenOf(tu);
                        string handle = HandleOf(tu, v.External);
                        if (handle == null)
                            return;
                        _edits.Add(es.Span, KeepLines($"{v.Handle} = {handle};" + (v.Token != null ? $" {v.Token} = {token ?? "null"};" : ""), original));
                        return;
                    }
                    if (!(right is InvocationExpressionSyntax rc) || AsyncOf(rc) == null)
                    {
                        Error(asg.Right, Loc.T("UniTask の変数に入れられるのは、async メソッドの呼び出し・X.ToUniTask()・UniTask.Delay などの待ちだけです（Delay の TimeSpan は TimeSpan.FromSeconds(x) などの形、ignoreTimeScale は true か false で書いてください）", "Only a call to an async method, X.ToUniTask() or a wait such as UniTask.Delay can be stored in a UniTask variable (write the TimeSpan of Delay as TimeSpan.FromSeconds(x) and so on, and ignoreTimeScale as true or false)"));
                        return;
                    }
                    string started = CallCode(rc, v.Result != null ? v.Holder : null);
                    if (started == null)
                        return;
                    string assign = $"{v.Handle} = StartCoroutine({started});";
                    _edits.Add(es.Span, KeepLines(v.Result != null ? $"{{ {v.Holder} = __co_h(); {assign} }}" : assign, original));
                    return;
                }
                // t.Forget(); → もう始まっているので、何もしない
                var forget = (InvocationExpressionSyntax)es.Expression;
                Use(((MemberAccessExpressionSyntax)forget.Expression).Expression);
                _edits.Add(es.Span, KeepLines(";", original));
            }

            /// <summary>await・WhenAll・WhenAny・代入・Forget 以外の使い方（引数に渡す・戻す・比べるなど）は、エラー</summary>
            private void CheckTaskUses()
            {
                var reported = new HashSet<int>();
                foreach (IdentifierNameSyntax id in OwnNodes().OfType<IdentifierNameSyntax>())
                {
                    if (!_taskNames.Contains(id.Identifier.ValueText) || _taskUses.Contains(id))
                        continue;
                    ISymbol symbol = _model.GetSymbolInfo(id).Symbol;
                    if (!IsTaskType(symbol is ILocalSymbol l ? l.Type : symbol is IFieldSymbol f ? f.Type : null))
                        continue;
                    if (reported.Add(id.GetLocation().GetLineSpan().StartLinePosition.Line))
                        Error(id, Loc.T("UniTask の変数は、await・WhenAll・WhenAny への指定・async の呼び出しの代入・Forget() だけで使えます（引数に渡す・戻す・比べるなどは未対応です）",
                            "A UniTask variable can only be used with await, as an argument of WhenAll / WhenAny, to store a call to an async method, and with Forget(). Passing it as an argument, returning it or comparing it is not supported"));
                }
            }

            /// <summary>UniTask.Delay(ms) / Delay(TimeSpan) → WaitForSeconds / WaitForSecondsRealtime</summary>
            private string DelayCode(InvocationExpressionSyntax inv, Dictionary<string, ExpressionSyntax> args, string ct, string token)
            {
                if (!DelayParts(args, true, out string seconds, out bool realtime))
                    return null;
                if (ct != null)
                {
                    // トークンつきの Delay は、毎フレーム、キャンセルと期限を見る（Cancel() の次のフレームに止まる）
                    string now = realtime ? "UnityEngine.Time.realtimeSinceStartup" : "UnityEngine.Time.time";
                    return $"{{ {TokenTypeText} {ct} = {token}; {Stop(ct)}float {ct}d = {now} + ({seconds}); do yield return null; while ({Live(ct)} && {now} < {ct}d); {Stop(ct)}}}";
                }
                return realtime
                    ? $"yield return new UnityEngine.WaitForSecondsRealtime({seconds});"
                    : $"yield return new UnityEngine.WaitForSeconds({seconds});";
            }

            /// <summary>
            /// UniTask.Delay の引数から、待つ秒数の式と、timeScale に左右されないか（ignoreTimeScale・DelayType）。書けないものはエラーにして false。
            /// pad は、秒数の式を元の行に合わせて置くか（文の await。WhenAll・WhenAny の引数（#311）は、呼ぶ側が行を合わせる）
            /// </summary>
            private bool DelayParts(Dictionary<string, ExpressionSyntax> args, bool pad, out string seconds, out bool realtime)
            {
                realtime = false;
                if (args.TryGetValue("millisecondsDelay", out ExpressionSyntax ms))
                    seconds = $"({(pad ? Arg(ms) : _edits.Take(ms))}) / 1000f";
                else if (args.TryGetValue("delayTimeSpan", out ExpressionSyntax span))
                {
                    seconds = SecondsOf(span, pad: pad);
                    if (seconds == null)
                        return false;
                }
                else
                {
                    seconds = null;
                    return false;
                }

                // 時間の種類：ignoreTimeScale（true なら timeScale に左右されない）・DelayType（DeltaTime は timeScale あり、UnscaledDeltaTime・Realtime はなし）
                if (args.TryGetValue("ignoreTimeScale", out ExpressionSyntax ignore))
                {
                    Optional<object> value = _model.GetConstantValue(ignore);
                    if (!value.HasValue || !(value.Value is bool b))
                    {
                        Error(ignore, Loc.T("ignoreTimeScale は true か false で書いてください", "Write ignoreTimeScale as true or false"));
                        return false;
                    }
                    realtime = b;
                }
                if (args.TryGetValue("delayType", out ExpressionSyntax type))
                {
                    string field = (_model.GetSymbolInfo(type).Symbol as IFieldSymbol)?.Name;
                    if (field == null)
                    {
                        Error(type, Loc.T("DelayType は DelayType.DeltaTime のように書いてください", "Write DelayType as DelayType.DeltaTime"));
                        return false;
                    }
                    realtime = field != "DeltaTime";
                }
                return true;
            }

            /// <summary>TimeSpan.FromSeconds(x) ・ FromMilliseconds(x) ・ FromMinutes(x) の、秒の式（TimeSpan は Udon にないので、この形だけ）</summary>
            private string SecondsOf(ExpressionSyntax span, string what = "UniTask.Delay", bool pad = true)
            {
                if (span is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax access
                    && _model.GetSymbolInfo(call).Symbol is IMethodSymbol m && m.ContainingType.ToDisplayString() == "System.TimeSpan"
                    && call.ArgumentList.Arguments.Count == 1)
                {
                    ExpressionSyntax arg = call.ArgumentList.Arguments[0].Expression;
                    string value = pad ? Arg(arg) : _edits.Take(arg);
                    switch (access.Name.Identifier.ValueText)
                    {
                        case "FromSeconds": return $"(float)({value})";
                        case "FromMilliseconds": return $"({value}) / 1000f";
                        case "FromMinutes": return $"({value}) * 60f";
                    }
                }
                Error(span, Loc.T($"{what} の TimeSpan は、TimeSpan.FromSeconds(x)・FromMilliseconds(x)・FromMinutes(x) の形で書いてください（TimeSpan は Udon にありません）",
                    $"Write the TimeSpan of {what} as TimeSpan.FromSeconds(x), FromMilliseconds(x) or FromMinutes(x) (TimeSpan does not exist in Udon)"));
                return null;
            }

            /// <summary>
            /// CancelAfter・new CancellationTokenSource の時間（ミリ秒の int、または TimeSpan）から、期限の式（#296）。
            /// -1（Timeout.Infinite）は期限なしで "0"。書けないものはエラーにして null
            /// </summary>
            private string DeadlineOf(ExpressionSyntax delay)
            {
                if (_model.GetTypeInfo(delay).Type?.ToDisplayString() == "System.TimeSpan")
                {
                    string seconds = SecondsOf(delay, "CancelAfter・new CancellationTokenSource", false);
                    return seconds == null ? null : $"{NowMs} + (int)(({seconds}) * 1000f)";
                }
                Optional<object> constant = _model.GetConstantValue(delay);
                if (constant.HasValue && constant.Value is int ms && ms == -1)
                {
                    _edits.Take(delay);
                    return "0";
                }
                return $"{NowMs} + ({_edits.Take(delay)})";
            }

            /// <summary>
            /// トークン c がキャンセルされていたら、そのコルーチンを終える（待っている親も終わる。__co_tk）。
            /// SuppressCancellationThrow（#304）の待ちの中では、終えずに印（_suppress）を立てて、待ちを囲む do { } while (false) を抜ける
            /// </summary>
            private string Stop(string c, string onCancel = null)
            {
                // onCancel：止めるときに先にする文（#306。トークンつきの VRCTween の待ちは、tween を Kill する）
                string first = string.IsNullOrEmpty(onCancel) ? "" : onCancel + " ";
                return _suppress != null
                    ? $"if (!{Live(c)}) {{ {first}{_suppress} = true; break; }} "
                    : _inTry
                        ? first.Length == 0 ? $"if (!{Live(c)}) {ThrowCanceled} " : $"if (!{Live(c)}) {{ {first}{ThrowCanceled} }} "
                        : $"if (!{Live(c)}) {{ {first}__co_tk(__s); yield break; }} ";
            }

            /// <summary>いま書き換えている SuppressCancellationThrow の待ちの、キャンセルの印の変数（#304）。ほかは null</summary>
            private string _suppress;

            // ---- try { } catch (OperationCanceledException) { }（#305） ----------------------------
            // try の中のキャンセル（Stop・async メソッドの子のキャンセル・ThrowIfCancellationRequested・catch の中の throw;）を
            // throw new System.OperationCanceledException(); にし、catch の変数を CatchMarker にする。
            // コルーチンの段（BodyWriter.Try）が、try を状態機械に平らにし、その throw を catch の位置へのジャンプにする

            /// <summary>いま書き換えている文が、キャンセルを受け止める try の本体の中か（#305）</summary>
            private bool _inTry;

            private const string CanceledName = "System.OperationCanceledException";
            private const string ThrowCanceled = "throw new System.OperationCanceledException();";

            /// <summary>キャンセルを受け止める try：catch (OperationCanceledException) が 1 つだけで、when・finally がない</summary>
            private bool IsCatchingTry(TryStatementSyntax t) =>
                t.Finally == null && t.Catches.Count == 1 && t.Catches[0].Filter == null && t.Catches[0].Declaration != null
                && _model.GetTypeInfo(t.Catches[0].Declaration.Type).Type?.ToDisplayString() == CanceledName;

            /// <summary>node を本体（try の { }）に含む、いちばん内側のキャンセルを受け止める try。catch の中のものは、その外の try。なければ null</summary>
            private TryStatementSyntax CatchingTryOf(SyntaxNode node)
            {
                for (SyntaxNode n = node; n != null && !(n is MemberDeclarationSyntax || n is AnonymousFunctionExpressionSyntax || n is LocalFunctionStatementSyntax); n = n.Parent)
                    if (n.Parent is TryStatementSyntax t && n == t.Block && IsCatchingTry(t))
                        return t;
                return null;
            }

            private bool IsGroupWait(InvocationExpressionSyntax inv) =>
                _model.GetSymbolInfo(inv).Symbol is IMethodSymbol m && m.IsStatic && m.ContainingType.ToDisplayString() == UniTaskName
                && (m.Name == "WhenAll" || m.Name == "WhenAny");

            /// <summary>
            /// try 文（#305）。async メソッドの中の、キャンセルを受け止める try は、catch の変数を CatchMarker にする（本体でキャンセルが起きないものは、本体だけ残す）。
            /// catch の中の throw; は、外の try へ投げ直すか、外になければ、ほかのキャンセルと同じくコルーチンを終える。
            /// ほかの try（finally・ほかの例外・when・async でないメソッドの中の catch (OperationCanceledException)）はエラー
            /// </summary>
            private void TryStatements()
            {
                foreach (TryStatementSyntax t in OwnNodes().OfType<TryStatementSyntax>().OrderByDescending(t => t.SpanStart))
                {
                    if (t.Ancestors().Any(a => a is AnonymousFunctionExpressionSyntax || a is LocalFunctionStatementSyntax))
                        continue;
                    bool catchesCanceled = t.Catches.Any(c => c.Declaration != null && _model.GetTypeInfo(c.Declaration.Type).Type?.ToDisplayString() == CanceledName);
                    if (OwnerOf(t) == null)
                    {
                        if (catchesCanceled)
                            Error(t.TryKeyword.Parent, Loc.T("catch (OperationCanceledException) は、async メソッドの中だけで使えます（ほかのメソッドではキャンセルが起きません）",
                                "catch (OperationCanceledException) can only be used inside an async method (cancellation never happens in other methods)"));
                        continue;
                    }
                    if (t.Finally != null)
                    {
                        Error(t.Finally, Loc.T("finally は未対応です。キャンセルを受け止める catch (OperationCanceledException) だけ書けます",
                            "finally is not supported. Only catch (OperationCanceledException), which catches a cancellation, can be written"));
                        continue;
                    }
                    if (!IsCatchingTry(t))
                    {
                        CatchClauseSyntax bad = t.Catches.FirstOrDefault(c => c.Filter != null) ?? t.Catches.FirstOrDefault(c => c.Declaration == null
                            || _model.GetTypeInfo(c.Declaration.Type).Type?.ToDisplayString() != CanceledName) ?? t.Catches.FirstOrDefault();
                        Error((SyntaxNode)bad ?? t, Loc.T("catch できるのは OperationCanceledException だけです（Udon には例外がなく、起きるのは CancellationToken のキャンセルだけです）。when も未対応です",
                            "Only OperationCanceledException can be caught (Udon has no exceptions; only a CancellationToken cancellation happens). when is not supported either"));
                        continue;
                    }
                    CatchClauseSyntax c0 = t.Catches[0];
                    if (!c0.Declaration.Identifier.IsKind(SyntaxKind.None) && _model.GetDeclaredSymbol(c0.Declaration) is ILocalSymbol e
                        && c0.Block.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id => id.Identifier.ValueText == e.Name && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(id).Symbol, e)))
                    {
                        Error(c0.Declaration, Loc.T($"catch の変数（{e.Name}）は使えません（Udon では例外のオブジェクトを作れません）。catch (OperationCanceledException) と書いてください",
                            $"The catch variable ({e.Name}) cannot be used (Udon cannot create an exception object). Write catch (OperationCanceledException)"));
                        continue;
                    }

                    // catch の中の throw;（外の try へ投げ直す。外になければ、コルーチンを終える）
                    foreach (ThrowStatementSyntax rethrow in c0.Block.DescendantNodes(n => !(n is AnonymousFunctionExpressionSyntax || n is LocalFunctionStatementSyntax))
                                 .OfType<ThrowStatementSyntax>().Where(s => s.Expression == null && s.Ancestors().OfType<CatchClauseSyntax>().First() == c0))
                        Replace(rethrow, CatchingTryOf(t) != null ? ThrowCanceled : "{ __co_tk(__s); yield break; }");

                    bool cancels = t.Block.DescendantNodes(n => !(n is AnonymousFunctionExpressionSyntax || n is LocalFunctionStatementSyntax))
                        .Any(n => n is AwaitExpressionSyntax || n is ThrowStatementSyntax
                                  || n is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "ThrowIfCancellationRequested");
                    if (cancels)
                        _edits.Add(c0.Declaration.Span, $"({CanceledName} {CoroutineLowering.CatchMarker})");
                    else
                    {
                        // キャンセルが起きない try は、本体だけを残す（catch は動かない）
                        _edits.Add(t.TryKeyword.Span, "");
                        _edits.Add(c0.Span, KeepLines("", _edits.Take(c0)));
                    }
                }
            }

            /// <summary>
            /// トークン c がまだキャンセルされていない（null は、キャンセルされないトークン）。
            /// 自分の状態 c[0]：[0] は Cancel() の印、[1] は CancelAfter の期限（起動からのミリ秒。0 は期限なし。#296）。
            /// つないだトークン（長さが 2 以上。#300）は、親の状態を、クラスに足す補助メソッドで見る
            /// </summary>
            private string Live(string c)
            {
                _tokenHelpers = true;
                return $"({c} == null || {c}[0][0] == 0 && ({c}[0][1] == 0 || {NowMs} < {c}[0][1]) && ({c}.Length == 1 || {LinkedLiveName}({c})))";
            }

            /// <summary>トークンの型と、new CancellationTokenSource() の書き換え先（#300）</summary>
            private const string TokenTypeText = "int[][]";
            private const string NewTokenText = "new int[][] { new int[2] }";

            /// <summary>つないだトークンの親を見る補助メソッドと、つなぐ補助メソッドの名前（クラスごと。継承の組で名前が重ならないように。#300）</summary>
            private string LinkedLiveName => "__co_tkl_" + _cls.Identifier.ValueText;
            private string LinkName => "__co_tka_" + _cls.Identifier.ValueText;

            /// <summary>Live を書いた（親を見る補助メソッドが要る）・CreateLinkedTokenSource でつないだ（つなぐ補助メソッドが要る）</summary>
            private bool _tokenHelpers, _tokenLinks;

            /// <summary>補助メソッド（#300）をクラスの最後に足す</summary>
            private void AddTokenHelpers()
            {
                if (!_tokenHelpers && !_tokenLinks)
                    return;
                var sb = new StringBuilder();
                // 親の状態のどれかが、キャンセル済みか期限を過ぎていたら false（[0] の自分の状態は、呼ぶ側の式が見る）
                sb.Append($" private bool {LinkedLiveName}(int[][] c) {{ int now = {NowMs}; for (int i = 1; i < c.Length; i++) {{ int[] s = c[i]; if (s[0] != 0 || s[1] != 0 && now >= s[1]) return false; }} return true; }}");
                // a に、b の状態（b 自身と、b の親）を足したもの。b が null（止まらないトークン）なら a のまま
                if (_tokenLinks)
                    sb.Append($" private int[][] {LinkName}(int[][] a, int[][] b) {{ if (b == null) return a; int[][] r = new int[a.Length + b.Length][]; for (int i = 0; i < a.Length; i++) r[i] = a[i]; for (int i = 0; i < b.Length; i++) r[a.Length + i] = b[i]; return r; }}");
                _edits.Add(new TextSpan(_cls.CloseBraceToken.SpanStart, 0), sb.Append(' ').ToString());
            }

            /// <summary>CancelAfter の時計：起動からの実時間のミリ秒（本物の CancelAfter と同じく、timeScale に左右されない）</summary>
            private const string NowMs = "(int)(UnityEngine.Time.realtimeSinceStartup * 1000f)";

            /// <summary>UniTask.WaitUntil・WaitWhile の条件（() => 式 の式、またはメソッドの名前の呼び出し）。書けないものはエラーにして null</summary>
            private string PredicateBody(ExpressionSyntax predicate, bool inGroup = false)
            {
                if (predicate is ParenthesizedLambdaExpressionSyntax lambda && lambda.ParameterList.Parameters.Count == 0 && lambda.ExpressionBody != null)
                    return _edits.Take(lambda.ExpressionBody);
                if (predicate is IdentifierNameSyntax name && _model.GetSymbolInfo(name).Symbol is IMethodSymbol)
                    return name.Identifier.ValueText + "()";
                if (inGroup)
                    Error(predicate, Loc.T("WhenAll・WhenAny に並べる WaitUntil・WaitWhile の条件は、() => 条件 の形のラムダか、メソッドの名前で書いてください",
                        "Write the condition of WaitUntil / WaitWhile in WhenAll / WhenAny as a lambda () => condition, or as the name of a method"));
                else
                    Error(predicate, Loc.T("CancellationToken つきの WaitUntil・WaitWhile の条件は、() => 条件 の形のラムダか、メソッドの名前で書いてください",
                        "Write the condition of WaitUntil / WaitWhile with a CancellationToken as a lambda () => condition, or as the name of a method"));
                return null;
            }

            /// <summary>default・default(CancellationToken)・CancellationToken.None・destroyCancellationToken・GetCancellationTokenOnDestroy()（キャンセルされないトークン）か</summary>
            private bool IsNoToken(ExpressionSyntax e)
            {
                while (e is ParenthesizedExpressionSyntax p)
                    e = p.Expression;
                if (e is DefaultExpressionSyntax || e.IsKind(SyntaxKind.DefaultLiteralExpression) || e.IsKind(SyntaxKind.NullLiteralExpression))
                    return true;
                if (e is InvocationExpressionSyntax call)
                    return _model.GetSymbolInfo(call).Symbol?.Name == "GetCancellationTokenOnDestroy";
                string name = (e as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText ?? (e as IdentifierNameSyntax)?.Identifier.ValueText;
                return name == "None" && _model.GetTypeInfo(e).Type?.ToDisplayString() == CancellationTokenName
                       || name == "destroyCancellationToken";
            }

            /// <summary>呼び出しの引数を、引数の名前 → 式にする（位置・名前付きの両方）</summary>
            private static Dictionary<string, ExpressionSyntax> ArgumentsOf(InvocationExpressionSyntax inv, IMethodSymbol method)
            {
                var result = new Dictionary<string, ExpressionSyntax>();
                for (int i = 0; i < inv.ArgumentList.Arguments.Count; i++)
                {
                    ArgumentSyntax arg = inv.ArgumentList.Arguments[i];
                    string name = arg.NameColon?.Name.Identifier.ValueText ?? (i < method.Parameters.Length ? method.Parameters[i].Name : null);
                    if (name != null)
                        result[name] = arg.Expression;
                }
                return result;
            }

            // ---- CancellationToken（#225）----------------------------------------------------

            private static bool IsTokenType(ITypeSymbol type)
            {
                string name = type?.ToDisplayString();
                return name == CancellationTokenName || name == CancellationTokenSourceName;
            }

            private void TokenError(SyntaxNode at, string what) => Error(at, Loc.T(
                $"{what} は未対応です。CancellationToken は、new CancellationTokenSource()・new CancellationTokenSource(時間)・CreateLinkedTokenSource(token, …)・Token・Cancel()・CancelAfter(時間)・IsCancellationRequested・ThrowIfCancellationRequested()・Dispose()・CancellationToken.None・default・destroyCancellationToken・GetCancellationTokenOnDestroy() と、UniTask.Delay・Yield・NextFrame・DelayFrame・WaitUntil・WaitWhile・ToUniTask・LoadStringAsync・RequestSerializationAsync の引数だけ使えます",
                $"{what} is not supported. CancellationToken supports only new CancellationTokenSource(), new CancellationTokenSource(delay), CreateLinkedTokenSource(token, ...), Token, Cancel(), CancelAfter(delay), IsCancellationRequested, ThrowIfCancellationRequested(), Dispose(), CancellationToken.None, default, destroyCancellationToken, GetCancellationTokenOnDestroy(), and as an argument of UniTask.Delay, Yield, NextFrame, DelayFrame, WaitUntil, WaitWhile, ToUniTask, LoadStringAsync and RequestSerializationAsync"));

            /// <summary>node を、text に置き換える（中にある書き換えは捨てる）</summary>
            private void Replace(SyntaxNode node, string text)
            {
                _edits.Take(node);
                _edits.Add(node.Span, text);
            }

            /// <summary>トークンを 2 回書く式（IsCancellationRequested・ThrowIfCancellationRequested）の左側。名前・this.名前だけ（呼び出しなどは、2 回動かすので書けない）</summary>
            private string Receiver(ExpressionSyntax e)
            {
                ExpressionSyntax inner = e;
                while (inner is ParenthesizedExpressionSyntax p)
                    inner = p.Expression;
                bool simple = inner is IdentifierNameSyntax || inner is ThisExpressionSyntax
                    || inner is MemberAccessExpressionSyntax access && (access.Expression is ThisExpressionSyntax || access.Expression is IdentifierNameSyntax);
                if (!simple)
                {
                    TokenError(e, Loc.T("トークンを返す式（メソッドの呼び出しなど）に直接つけた IsCancellationRequested・ThrowIfCancellationRequested", "IsCancellationRequested / ThrowIfCancellationRequested on an expression that is not a variable"));
                    return null;
                }
                return _edits.Take(e);
            }

            /// <summary>書き換えたトークンの式が null（None・default・destroyCancellationToken）</summary>
            private static bool IsNullText(string text)
            {
                text = text.Trim();
                while (text.Length > 1 && text[0] == '(' && text[text.Length - 1] == ')')
                    text = text.Substring(1, text.Length - 2).Trim();
                return text == "null";
            }

            /// <summary>
            /// CancellationTokenSource・CancellationToken を int[][]（#300）に書き換える。Udon に、これらの型の実体がないため。
            /// 型の名前は int[][]、new CancellationTokenSource() は new int[][] { new int[2] }、default・None・destroyCancellationToken は null（止まらないトークン）
            /// </summary>
            private void TokenRewrite()
            {
                if (!CoroutineLowering.MayContain(_cls, _tokenWords))
                    return;
                var nodes = OwnNodes().Where(n => n is IdentifierNameSyntax id && (id.Identifier.ValueText == "CancellationToken" || id.Identifier.ValueText == "CancellationTokenSource" || id.Identifier.ValueText == "destroyCancellationToken")
                    || n is QualifiedNameSyntax || n is MemberAccessExpressionSyntax || n is InvocationExpressionSyntax || n is ObjectCreationExpressionSyntax
                    || n is DefaultExpressionSyntax || n.IsKind(SyntaxKind.DefaultLiteralExpression) || n is ConditionalAccessExpressionSyntax).ToList();
                // public・[SerializeField]・[UdonSynced] のフィールドは、書き換えると int[][] の public フィールドになり、Inspector・同期に出てしまうので、エラー
                foreach (FieldDeclarationSyntax field in _cls.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (!IsTokenType(_model.GetTypeInfo(field.Declaration.Type).Type))
                        continue;
                    bool exposed = field.Modifiers.Any(SyntaxKind.PublicKeyword)
                        || field.AttributeLists.SelectMany(a => a.Attributes).Any(a =>
                        {
                            string n = a.Name.ToString();
                            return n.EndsWith("SerializeField") || n.EndsWith("UdonSynced");
                        });
                    if (exposed)
                        TokenError(field.Declaration.Type, Loc.T("public・[SerializeField]・[UdonSynced] の CancellationToken・CancellationTokenSource のフィールド（private で、属性なしで書いてください）",
                            "A public, [SerializeField] or [UdonSynced] field of CancellationToken / CancellationTokenSource (write it private, without attributes)"));
                }
                // 外側の式が、中の式の書き換えを取り込めるよう、中のものから（あとにあるもの・短いものから）書き換える
                foreach (SyntaxNode n in nodes.OrderByDescending(x => x.SpanStart).ThenBy(x => x.Span.Length))
                {
                    switch (n)
                    {
                        case ObjectCreationExpressionSyntax creation when IsTokenType(_model.GetTypeInfo(creation).Type):
                        {
                            int count = creation.ArgumentList?.Arguments.Count ?? 0;
                            if (count > 1 || creation.Initializer != null || _model.GetTypeInfo(creation).Type.ToDisplayString() != CancellationTokenSourceName)
                            {
                                TokenError(creation, Loc.T("new CancellationToken(...)・引数が 2 つ以上の new CancellationTokenSource(...)", "new CancellationToken(...) / new CancellationTokenSource(...) with two or more arguments"));
                                break;
                            }
                            if (count == 0)
                            {
                                Replace(creation, NewTokenText);
                                break;
                            }
                            // new CancellationTokenSource(ミリ秒・TimeSpan)（#296）：期限つきで作る
                            string deadline = DeadlineOf(creation.ArgumentList.Arguments[0].Expression);
                            if (deadline != null)
                                Replace(creation, deadline == "0" ? NewTokenText : $"new int[][] {{ new int[] {{ 0, {deadline} }} }}");
                            break;
                        }
                        case DefaultExpressionSyntax _:
                        case LiteralExpressionSyntax _ when n.IsKind(SyntaxKind.DefaultLiteralExpression):
                            if (IsTokenType(_model.GetTypeInfo(n).ConvertedType) || IsTokenType(_model.GetTypeInfo(n).Type))
                                Replace(n, "null");
                            break;
                        case QualifiedNameSyntax qualified when IsTokenType(_model.GetTypeInfo(qualified).Type):
                            TokenType(qualified);
                            break;
                        case ConditionalAccessExpressionSyntax conditional when IsTokenType(_model.GetTypeInfo(conditional.Expression).Type):
                            TokenError(conditional, Loc.T("?. （null 条件演算子）", "The ?. operator"));
                            break;
                        case IdentifierNameSyntax id:
                            TokenName(id);
                            break;
                        case MemberAccessExpressionSyntax access:
                            TokenMember(access);
                            break;
                        case InvocationExpressionSyntax invocation:
                            TokenCall(invocation);
                            break;
                    }
                }
            }

            /// <summary>型の名前（int[][] に）と、destroyCancellationToken（null に）</summary>
            private void TokenName(IdentifierNameSyntax id)
            {
                string name = id.Identifier.ValueText;
                ISymbol symbol = _model.GetSymbolInfo(id).Symbol;
                if (name == "destroyCancellationToken")
                {
                    // this.destroyCancellationToken の名前の側は、メンバーの参照（TokenMember）で扱う。ほかは null に
                    if (symbol is IPropertySymbol && !(id.Parent is MemberAccessExpressionSyntax owner && owner.Name == id))
                        Replace(id, "null");
                    return;
                }
                if (id.Parent is QualifiedNameSyntax || id.Parent is MemberAccessExpressionSyntax access && (access.Expression == id || access.Name == id) || id.Parent is ObjectCreationExpressionSyntax)
                    return;   // 型の名前のあとのメンバー・new の型・メンバーの名前は、外側で扱う
                if (symbol is ITypeSymbol type && IsTokenType(type))
                    TokenType(id);
            }

            /// <summary>型の名前を int[][] にする。List・配列・タプルの要素にする書き方は、エラー</summary>
            private void TokenType(TypeSyntax type)
            {
                if (type.Parent is TypeArgumentListSyntax || type.Parent is ArrayTypeSyntax || type.Parent is TupleElementSyntax)
                {
                    TokenError(type, Loc.T("CancellationToken・CancellationTokenSource を List・配列・タプルの要素にする書き方", "Using CancellationToken / CancellationTokenSource as the element of a List, array or tuple"));
                    return;
                }
                Replace(type, TokenTypeText);
            }

            /// <summary>メンバーの参照：Token・IsCancellationRequested・CancellationToken.None・this.destroyCancellationToken。使えないものはエラー</summary>
            private void TokenMember(MemberAccessExpressionSyntax access)
            {
                ISymbol symbol = _model.GetSymbolInfo(access).Symbol;
                if (symbol == null)
                    return;
                string owner = symbol.ContainingType?.ToDisplayString();
                if (symbol.Name == "destroyCancellationToken" && symbol is IPropertySymbol)
                {
                    Replace(access, "null");
                    return;
                }
                if (owner != CancellationTokenName && owner != CancellationTokenSourceName)
                    return;
                if (symbol.IsStatic)
                {
                    if (symbol.Name == "CreateLinkedTokenSource" && access.Parent is InvocationExpressionSyntax linked && linked.Expression == access)
                        return;   // 呼び出しは、TokenCall で書き換える（#296）
                    if (symbol.Name == "None" && owner == CancellationTokenName)
                        Replace(access, "null");
                    else
                        TokenError(access, Loc.T($"{symbol.ContainingType.Name}.{symbol.Name}", $"{symbol.ContainingType.Name}.{symbol.Name}"));
                    return;
                }
                switch (symbol.Name)
                {
                    case "Token":
                        Replace(access, "(" + _edits.Take(access.Expression) + ")");
                        return;
                    case "IsCancellationRequested":
                    {
                        string recv = Receiver(access.Expression);
                        if (recv != null)
                            Replace(access, IsNullText(recv) ? "false" : $"!{Live(recv)}");   // null は、キャンセルされないトークン
                        return;
                    }
                    case "Cancel":
                    case "CancelAfter":
                    case "Dispose":
                    case "ThrowIfCancellationRequested":
                        if (!(access.Parent is InvocationExpressionSyntax call && call.Expression == access))
                            TokenError(access, Loc.T($"{symbol.Name} をメソッドとして呼ばない書き方", $"Using {symbol.Name} without calling it"));
                        return;   // 呼び出しは、TokenCall で書き換える
                    default:
                        TokenError(access.Name, Loc.T($"{owner.Substring(owner.LastIndexOf('.') + 1)}.{symbol.Name}", $"{owner.Substring(owner.LastIndexOf('.') + 1)}.{symbol.Name}"));
                        return;
                }
            }

            /// <summary>メソッドの呼び出し：Cancel()・Dispose()・ThrowIfCancellationRequested()・GetCancellationTokenOnDestroy()</summary>
            private void TokenCall(InvocationExpressionSyntax call)
            {
                if (!(_model.GetSymbolInfo(call).Symbol is IMethodSymbol method))
                    return;
                if (method.Name == "GetCancellationTokenOnDestroy")
                {
                    Replace(call, "null");   // GameObject を破棄すると、Udon はコルーチンを全部止めるので、キャンセルされないトークンと同じ
                    return;
                }
                string owner = method.ContainingType?.ToDisplayString();
                if (owner == CancellationTokenSourceName && method.IsStatic && method.Name == "CreateLinkedTokenSource")
                {
                    // CreateLinkedTokenSource（#296・#300）：自分の状態に、つなぐトークンの状態（その親も）を足す。止まらないトークン（destroyCancellationToken・None・default）は飛ばす。
                    // 変数・引数に入れたトークンは中身が分からないので、つなぐ補助メソッドに渡す（null なら飛ばす）
                    if (call.ArgumentList.Arguments.Count == 0 || call.ArgumentList.Arguments.Any(a => _model.GetTypeInfo(a.Expression).Type?.ToDisplayString() != CancellationTokenName && !IsNoToken(a.Expression)))
                    {
                        TokenError(call, Loc.T("CancellationToken を 1 つずつ並べない CreateLinkedTokenSource（配列を渡す形など）", "CreateLinkedTokenSource without listing the CancellationTokens one by one (passing an array, etc.)"));
                        return;
                    }
                    string linked = NewTokenText;
                    foreach (ArgumentSyntax a in call.ArgumentList.Arguments)
                    {
                        string parent = _edits.Take(a.Expression);
                        if (IsNoToken(a.Expression) || IsNullText(parent))
                            continue;
                        linked = $"{LinkName}({linked}, {parent})";
                        _tokenLinks = true;
                    }
                    Replace(call, linked);
                    return;
                }
                if ((owner != CancellationTokenName && owner != CancellationTokenSourceName) || method.IsStatic || !(call.Expression is MemberAccessExpressionSyntax access))
                    return;
                switch (method.Name)
                {
                    case "Cancel":
                    {
                        if (call.ArgumentList.Arguments.Count > 0)
                        {
                            TokenError(call, Loc.T("Cancel(bool)", "Cancel(bool)"));
                            return;
                        }
                        string recv = _edits.Take(access.Expression);
                        Replace(call, System.Text.RegularExpressions.Regex.IsMatch(recv, @"^[\w\.]+$") ? $"{recv}[0][0] = 1" : $"({recv})[0][0] = 1");
                        return;
                    }
                    case "CancelAfter":
                    {
                        // cts.CancelAfter(ミリ秒・TimeSpan)（#296）：期限を書く（あとから呼んだもので上書き）。もうキャンセルされたものは、そのまま
                        if (!(call.Parent is ExpressionStatementSyntax afterStatement))
                        {
                            TokenError(call, Loc.T("式の中の CancelAfter()", "CancelAfter() inside an expression"));
                            return;
                        }
                        string recv = Receiver(access.Expression);
                        if (recv == null || call.ArgumentList.Arguments.Count != 1)
                            return;
                        string deadline = DeadlineOf(call.ArgumentList.Arguments[0].Expression);
                        if (deadline != null)
                            Replace(afterStatement, $"{{ if ({Live(recv)}) {recv}[0][1] = {deadline}; }}");
                        return;
                    }
                    case "Dispose":
                        if (call.Parent is ExpressionStatementSyntax disposeStatement)
                            Replace(disposeStatement, ";");   // 何も確保していないので、何もしない
                        else
                            TokenError(call, Loc.T("式の中の Dispose()", "Dispose() inside an expression"));
                        return;
                    case "ThrowIfCancellationRequested":
                    {
                        if (!(call.Parent is ExpressionStatementSyntax statement) || OwnerOf(call) == null)
                        {
                            TokenError(call, Loc.T("async メソッドの外・文でない ThrowIfCancellationRequested()", "ThrowIfCancellationRequested() outside an async method, or not as a statement"));
                            return;
                        }
                        string recv = Receiver(access.Expression);
                        if (recv != null)
                        {
                            // catch (OperationCanceledException) の try の中（#305）では、catch へ飛ぶ
                            _inTry = CatchingTryOf(statement) != null;
                            Replace(statement, IsNullText(recv) ? ";" : Stop(recv).TrimEnd());
                            _inTry = false;
                        }
                        return;
                    }
                    default:
                        TokenError(call, Loc.T($"{method.Name}()", $"{method.Name}()"));
                        return;
                }
            }

            // ---- メソッドの宣言 ----------------------------------------------------

            private void Declaration(MethodDeclarationSyntax m, AsyncMethod info)
            {
                SyntaxToken first = m.Modifiers.Count > 0 ? m.Modifiers[0] : m.ReturnType.GetFirstToken();
                string modifiers = string.Join(" ", m.Modifiers.Where(x => !x.IsKind(SyntaxKind.AsyncKeyword)).Select(x => x.ValueText));
                string original = _cls.SyntaxTree.GetText().ToString(TextSpan.FromBounds(first.SpanStart, m.ReturnType.Span.End));
                string header;
                if (info.Wrapper)
                {
                    // Udon がイベント名で呼ぶので、同じ名前の void のメソッドで、コルーチンを始める
                    string parameters = string.Join(", ", m.ParameterList.Parameters.Select(p =>
                        (p.Modifiers.Count > 0 ? string.Join(" ", p.Modifiers.Select(x => x.ValueText)) + " " : "") + _edits.Take(p.Type) + " " + p.Identifier.ValueText
                        + (p.Default != null ? " " + _edits.Take(p.Default) : "")));
                    string args = string.Join(", ", m.ParameterList.Parameters.Select(p => p.Identifier.ValueText));
                    header = $"{modifiers} void {m.Identifier.ValueText}({parameters}) {{ StartCoroutine({info.CoroutineName}({args})); }} private System.Collections.IEnumerator";
                    _edits.Add(m.Identifier.Span, info.CoroutineName);
                }
                else
                    header = $"{modifiers} System.Collections.IEnumerator";
                _edits.Add(TextSpan.FromBounds(first.SpanStart, m.ReturnType.Span.End), KeepLines(header.Trim(), original));
                // 値を返すメソッド（UniTask<T>）：戻り値は、呼ぶ側が作る object[1] に入れる（最後の引数。呼ぶ側が名前付きで渡す）
                if (info.ResultType != null)
                    _edits.Add(new TextSpan(m.ParameterList.CloseParenToken.SpanStart, 0), (m.ParameterList.Parameters.Count > 0 ? ", " : "") + "object[] __ar");

                // 最後まで行ったときに終わるよう、本体の最後に yield break; を足す（await のない async メソッドも、コルーチンとして書けるように）
                _edits.Add(new TextSpan(m.Body.CloseBraceToken.SpanStart, 0), "yield break; ");
            }

            private static string KeepLines(string code, string original) =>
                code + new string('\n', System.Math.Max(0, original.Count(c => c == '\n') - code.Count(c => c == '\n')));
        }
    }
}
