using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>
    /// ソース上で宣言されたインタフェースを、UdonSharp が扱える形へ書き換える。
    ///
    /// 実装側 (UdonSharpBehaviour : IFoo、汎用クラス : IFoo):
    ///   - 基底リストから IFoo を除去するだけ。
    ///   - UdonSharpBehaviour の実装メソッドの Udon 上の名前は MethodExportLayout のコンストラクタパッチ
    ///     (<see cref="MethodExportLayoutPatch"/>) でシグネチャ由来の固定名に揃える。
    ///     そのため、ここでは対象メソッドのキー一覧 (<see cref="InterfaceNaming.ImplementationKeys"/>) を作る。
    /// 呼び出し側:
    ///   - 型 IFoo → object（実体は UdonSharpBehaviour か、汎用クラスのインスタンス object[]。#50）
    ///   - x.M(a)  → __if_M__sig__call(x, a)
    ///     汎用クラスなら if (x is Bullet) return ((Bullet)x).M(a); のように普通の C# で振り分ける
    ///     （この後の汎用クラスの段（ClassLowering）が、コピーの呼び出しに書き換え、実装クラスのコピーを入れる）。
    ///     実装クラスが 4 個以上なら、インスタンスの型番号（[1]）の switch（ジャンプテーブル）で振り分ける（#65）。
    ///     それ以外は UdonSharpBehaviour として SetProgramVariable / SendCustomEvent / GetProgramVariable
    ///   - x is IFoo → __if_K__is(x),  x as IFoo → __if_K__as(x)
    ///     （汎用クラスは is で、UdonSharpBehaviour は U# の型ID "__refl_typeid" を実装クラスの型IDと照合）
    ///
    /// 書き換えは「行を増やさない」ようにしている（生成メンバーはクラス末尾 '}' と同じ行に置く）ので、
    /// U# のエラー行番号は元ソースと一致する。
    /// </summary>
    internal static class InterfaceLowering
    {
        internal const string UsbType = "global::UdonSharp.UdonSharpBehaviour";

        /// <summary>インタフェース型の置き換え先（UdonSharpBehaviour と汎用クラスの object[] の両方を入れられるもの。#50）</summary>
        internal const string ErasedType = "object";

        /// <summary>振り分けのメソッドの受け側の引数。振り分けの中では null でないことを確かめてから、実装クラスにキャストして呼ぶ（#104）</summary>
        internal const string DispatchReceiver = "__t";
        /// <summary>書き換え後のソースの出力先（テストでは一時フォルダに差し替える。#100）</summary>
        internal static string DumpDir = Path.Combine("Library", "UdonSharpPlus");

        /// <summary>書き換え後のソースを DumpDir に出すか（テストでは止める。AssetImportWorker の中では、本体の出力を消さないよう出さない。#258）</summary>
        internal static bool DumpEnabled = !ImportWorker.IsCurrent;

        /// <summary>直前の書き換えでエラーが出たか（変更分だけのコンパイルの確かめ用。#204）</summary>
        internal static bool LastHadErrors;

        internal sealed class InterfaceInfo
        {
            public INamedTypeSymbol Symbol;
            public string Key;
            public readonly List<long> ImplTypeIds = new List<long>();   // 実装クラス (具象) の U# 型ID
            public readonly List<INamedTypeSymbol> ImplClasses = new List<INamedTypeSymbol>();   // 実装する汎用クラスのうち、振り分けに入れるもの（UdonSharpBehaviour から届くもの。#50・#270）
            public readonly List<INamedTypeSymbol> AllImplClasses = new List<INamedTypeSymbol>();   // 実装する汎用クラス全部（型番号はこれで振る。届くかが変わっても、ほかのクラスの番号が変わらないよう。#270）
            public string IsHelper => $"__if_{Key}__is";
            public string AsHelper => $"__if_{Key}__as";
            public readonly List<MethodInfo> Methods = new List<MethodInfo>();
        }

        internal sealed class MethodInfo
        {
            public IMethodSymbol Symbol;
            public string Signature;            // InterfaceNaming.SignatureName
            public string HelperKey;            // 呼び出しの補助メソッドの名前。ふつうは Signature（戻り値の型が違う同じシグネチャがあれば分ける）
            public string Export => Symbol.Name;  // Udon 上のメソッド名は元の名前（#51。代わりにオーバーロードを禁止する）
            public string CallHelper => $"__if_{HelperKey ?? Signature}__call";
            public string ParamField(int i) => InterfaceNaming.ParameterName(Signature, i);
            public string RetField => InterfaceNaming.ReturnName(Signature);
            public bool HasReturn => !Symbol.ReturnsVoid;
        }

        /// <param name="context">
        /// U# の CompilationContext。本パッケージのエラー・警告を U# の診断として登録する
        /// （エラーがあれば U# はこの直後でコンパイルを止める）。null ならログに出すだけ。
        /// </param>
        public static void Process(Array bindings, FieldInfo treeField, FieldInfo sourceTextField, object context)
        {
            // 書き換えは、位置の印（SourceMap）などの static の情報を使うので、同時に 2 つ走らせない。
            // U# のコンパイルは普通 1 つずつだが、テストのコンパイル（UdonSharpTestCompiler）が、裏で走る U# のコンパイルと重なることがある（CI）
            lock (ProcessLock)
            {
                // 段の間で使い回すコンパイル（#163）は、この書き換えの中だけで使う
                Compilations.Clear();
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    LoweringProgress.Begin();   // 右下の進捗バー（#256）
                    var before = new Dictionary<object, SyntaxTree>();
                    foreach (object b in bindings)
                        before[b] = (SyntaxTree)treeField.GetValue(b);
                    ProcessCore(bindings, treeField, sourceTextField, context);
                    // U# が出すエラーの位置（書き換えたあとの tree）の列を、元の行の列に戻すため、書き換える前のソースを覚えておく（#287）
                    foreach (object b in bindings)
                    {
                        var lowered = (SyntaxTree)treeField.GetValue(b);
                        if (before.TryGetValue(b, out SyntaxTree source) && !ReferenceEquals(source, lowered) && source != null)
                            SourceMap.RegisterOriginal(lowered, source.GetText());
                    }
                    if (IncrementalLowering.LogEnabled)
                        UnityEngine.Debug.Log($"[UdonSharpPlus] {Loc.T("書き換えの時間", "Lowering time")}: {watch.ElapsedMilliseconds} ms ({bindings.Length} files)");
                }
                finally
                {
                    LoweringProgress.End();
                    Compilations.Clear();
                }
            }
        }

        /// <summary>書き換えを 1 つずつにするロック。テストのコンパイラーも、コンパイル全体をこのロックの中で行う</summary>
        internal static readonly object ProcessLock = new object();

        private static void ProcessCore(Array bindings, FieldInfo treeField, FieldInfo sourceTextField, object context)
        {
            InterfaceNaming.ImplementationKeys = new HashSet<string>();
            SourceMap.Clear();
            // 書き換えは毎回すべてのスクリプトが対象なので、前回の出力を消してから書く（消したスクリプトなどの古い出力を残さない。#100）
            if (DumpEnabled && !IncrementalLowering.SubsetMode)
                ClearDump();

            // U# はファイルを並列に読むので、binding の並びがコンパイルごとに変わる。生成する名前（匿名型の番号・__p2 など）と、
            // partial のクラスのフィールドの並び（Roslyn はファイルの順に並べる）がそれで変わり、プログラムのアセットが毎回書き変わるので、
            // ファイルのパスの順に並べ替える（#164）。U# はこの配列（CompilationContext.ModuleBindings と同じもの）をそのまま使う
            SortByFilePath(bindings);
            // 進捗（#256）：変更分だけの書き換えの 1 回か、変わったファイルを調べるところ（全部になるときは、下で全部の 1 回を始める）
            if (IncrementalLowering.SubsetMode)
                LoweringProgress.Pass(true, bindings.Length);
            else
                LoweringProgress.Checking();
            var original = new List<SyntaxTree>(bindings.Length);
            foreach (object b in bindings)
                original.Add((SyntaxTree)treeField.GetValue(b));

            // 変更分だけの書き換え（#204）：一部のファイルだけを書き換えられたら、ここで終わり
            if (IncrementalLowering.TryProcess(bindings, new IncrementalLowering.FieldInfoPair { Tree = treeField, SourceText = sourceTextField }, original,
                    subset => ProcessCore(subset, treeField, sourceTextField, null), context))
            {
                return;
            }
            if (!IncrementalLowering.SubsetMode)
                LoweringProgress.Pass(false, bindings.Length);
            // 一部のファイルだけの書き換えを試して戻ってきたときのために、状態を作り直す
            InterfaceNaming.ImplementationKeys = new HashSet<string>();
            SourceMap.Clear();
            // 全部の書き換えで決めた、全体で決めるもの（型番号など）を記録する（一部のファイルだけのときは、覚えた値を使うので記録しない）
            IncrementalLowering.CollectedPins = IncrementalLowering.SubsetMode ? null : new IncrementalLowering.Pins();
            IncrementalLowering.CollectedUses = null;
            IncrementalLowering.ActiveNumberOverrides = null;
            IncrementalLowering.BlockChanges = null;
            IncrementalLowering.SubsetBlockKeys = null;
            GenericLowering.CopyDeclarations.Clear();

            var diagnostics = new LoweringDiagnostics();
            List<SyntaxTree> current = original;
            SourceMap.RegisterTrees(current);
            var fileKeys = new string[bindings.Length];
            for (int i = 0; i < fileKeys.Length; i++)
                fileKeys[i] = (UdonSharpInternals.BindingFilePath?.GetValue(bindings.GetValue(i)) as string)?.Replace('\\', '/') ?? "#" + i;
            SourceMap.SetFileKeys(fileKeys);
            SourceMap.SetSources(original);

            // コンパイル時の注意（#118）。書き換える前の元のソースから探し、最後にエラーがなければ出す
            LoweringProgress.Enter(LoweringProgress.Stage.Notices);
            Notices.Found notices = Notices.Scan(original, GetMetadataReferences(), UdonSharpPlusSettings.IsEnabled);

            // U# と関係のない MonoBehaviour・ScriptableObject・エディタ用クラスなどと struct、UdonSharpBehaviour から届かない普通のクラスは、
            // 中身を空にする（#267）。Udon にならないので、書き換えの段にも検査にも入れない（宣言は残す。そこに出たエラーは下で落とす）。
            // 変更分だけの書き換えでは、ほかのファイル（今回は書き換えない）から使われるクラスも届くものに入れる
            var stubbed = new NonUdonStubs.Ranges();
            var reachPerTree = new List<HashSet<string>>();
            HashSet<string> reachable = ClassLowering.ReachableTags(Compilations.For(current, GetMetadataReferences()), current, reachPerTree);
            // 変更分だけの書き換え（#270）：ファイルごとの届くクラスを覚える（U# が同じファイルを 2 つ入れていることがあるので、まとめる）
            var reachByFile = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (int i = 0; i < reachPerTree.Count && i < fileKeys.Length; i++)
            {
                if (!reachByFile.TryGetValue(fileKeys[i], out HashSet<string> tags))
                    reachByFile[fileKeys[i]] = tags = new HashSet<string>(StringComparer.Ordinal);
                tags.UnionWith(reachPerTree[i]);
            }
            IncrementalLowering.CollectedReach = reachByFile;
            if (IncrementalLowering.ActivePins != null && IncrementalLowering.ActiveOutsideReach != null)
                reachable.UnionWith(IncrementalLowering.ActiveOutsideReach);
            // インタフェースの段の振り分けに入れる普通のクラス（#270）。UdonSharpBehaviour から届くものだけ
            var reachableImplementers = new HashSet<string>(reachable, StringComparer.Ordinal);
            if (IncrementalLowering.ActivePins != null)
                reachable.UnionWith(IncrementalLowering.ActiveOutsideUses ?? (IEnumerable<string>)IncrementalLowering.ActivePins.usedClasses);
            current = NonUdonStubs.StubOtherTypes(current, GetMetadataReferences(), reachable, stubbed);
            SourceMap.RegisterTrees(current);

            // UdonSharp が扱えず、UdonSharp の内部の言葉のエラーになる書き方（U# のない asmdef の型・IEnumerable<T> の宣言・is のパターン・is / as）を、
            // 本パッケージのエラーにする（#280）。中身を空にした型の中は、あとで DropInside が落とす
            UdonUnsupportedCheck.Deferred unsupportedDeferred = UdonUnsupportedCheck.Run(current, Compilations.For(current, GetMetadataReferences()), diagnostics);

            // パターンのラベル（when・関係・or など）を含む switch 文 → if で決めた番号の switch（#198）。UdonSharp はパターンのラベルを黙って読み飛ばす。
            // 書き換えたあとはふつうの C# なので、ほかの段より前に置く
            LoweringProgress.Enter(LoweringProgress.Stage.Switch);
            if (SwitchLowering.MayHavePatternSwitches(current))
            {
                current = SwitchLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // 匿名型（new { ... }）→ メンバーの並びごとの普通のクラス（#70）。ジェネリクスの前に 1 回（匿名型を型引数にするジェネリックメソッドのため）、
            // 型引数を使う匿名型はジェネリクスのあとにもう 1 回（型引数が決まってから）
            LoweringProgress.Enter(LoweringProgress.Stage.AnonymousBefore);
            int anonymousCount = 0;
            if (AnonymousTypeLowering.MayHaveAnonymousTypes(current))
            {
                current = AnonymousTypeLowering.Run(current, diagnostics, GetMetadataReferences(), ref anonymousCount, beforeGenerics: true);
                SourceMap.RegisterTrees(current);
            }

            // 0) ユーザー定義のジェネリクス → 型引数ごとのコピー（#59）。後の段はジェネリクスのないコードを見る
            LoweringProgress.Enter(LoweringProgress.Stage.Generics);
            List<SyntaxTree> beforeCopies = current;
            if (GenericLowering.MayHaveGenerics(current))
            {
                current = GenericLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // 匿名型の 2 回目。デリゲートの段は、匿名型を知らなくてよいよう、その前に置く。
            // 1 回目で匿名型を作っていれば、new { ... } が残っていなくても動かす（型引数が匿名型になった List<T>.Contains などを、コピーの中で見つけるため。#71）
            LoweringProgress.Enter(LoweringProgress.Stage.AnonymousAfter);
            if (anonymousCount > 0 || AnonymousTypeLowering.MayHaveAnonymousTypes(current))
            {
                current = AnonymousTypeLowering.Run(current, diagnostics, GetMetadataReferences(), ref anonymousCount, beforeGenerics: false, beforeCopies);
                SourceMap.RegisterTrees(current);
            }

            // UniTask の async / await（#207）→ コルーチン。UniTask を使わないプロジェクトでは何もしない（UniTask のアセンブリは参照しない）。
            // タプルの段より前に置く：await UniTask.WhenAll(A(), B()) の値（タプル）を、タプルの式で書くので、あとのタプルの段に書き換えさせる
            LoweringProgress.Enter(LoweringProgress.Stage.Async);
            if (AsyncLowering.MayHaveAsync(current))
            {
                current = AsyncLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // タプル → 要素の型の並びごとの普通のクラス（#82）。ジェネリクスのコピーのあとに 1 回（タプルは型として書けるので、型引数のままコピーでき、
            // ジェネリックメソッドの型の推論（Pick((3, 4))）も、元のタプルの型のまま行える）。匿名型の 2 回目のあと（匿名型を要素にするタプルのため）
            LoweringProgress.Enter(LoweringProgress.Stage.Tuples);
            if (TupleLowering.MayHaveTuples(current))
            {
                int tupleCount = 0;
                current = TupleLowering.Run(current, diagnostics, GetMetadataReferences(), ref tupleCount, beforeGenerics: false);
                SourceMap.RegisterTrees(current);
            }

            // ユーザー定義の演算子・変換 → 名前の付いた static メソッドと、その呼び出し（#105）。ジェネリクスのコピーとタプルの段のあと
            // （コピーの中の演算子と、タプルの == が生成する要素の == も書き換えるため）。普通のクラスの段より前（メソッドとしてコピーさせるため）
            LoweringProgress.Enter(LoweringProgress.Stage.Operators);
            if (OperatorLowering.MayHaveOperators(current))
            {
                current = OperatorLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // コルーチンの下ごしらえ（#107）：WaitUntil・WaitWhile のラムダを、デリゲートの段より前にふつうの文にする
            LoweringProgress.Enter(LoweringProgress.Stage.CoroutinePrepare);
            current = CoroutineLowering.Prepare(current, diagnostics, GetMetadataReferences());
            SourceMap.RegisterTrees(current);

            // ソースで宣言したデリゲート → object[] と、呼び出しの static クラス・中継メソッド（#69 / #119）。
            // 生成するコードは普通のクラス・インタフェースの型のままなので、それらの段より前に置く
            LoweringProgress.Enter(LoweringProgress.Stage.Delegates);
            if (DelegateLowering.MayHaveDelegates(current))
            {
                current = DelegateLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // 1) インタフェース → 2) 汎用クラス（#49）の順に書き換える。どちらも行数を変えず、tree の並びも変えない。
            // インタフェースの段は、汎用クラスの実装への振り分けを普通の C#（((Bullet)x).M(a)）で書き、
            // 汎用クラスの段がそれをコピーの呼び出しにする（#50）
            LoweringProgress.Enter(LoweringProgress.Stage.Interfaces);
            var rewrittenClasses = new List<RewrittenClass>();
            var classNumbers = new Dictionary<string, int>();
            if (current.Any(t => TypeDeclarations.Of<InterfaceDeclarationSyntax>(t.GetRoot()).Any()))
            {
                current = LowerInterfaces(current, diagnostics, rewrittenClasses, classNumbers, reachableImplementers);
                SourceMap.RegisterTrees(current);
            }

            // 変更分だけの書き換え（#204）：インタフェースの段に入らなかった（その段が動かなかった）クラスも、全部のときの型番号にする
            if (IncrementalLowering.ActivePins != null)
            {
                for (int k = 0; k < IncrementalLowering.ActivePins.classTags.Count; k++)
                    classNumbers[IncrementalLowering.ActivePins.classTags[k]] = IncrementalLowering.ActivePins.classNumbers[k];
                // 枠の中で振り直した番号（#243）
                if (IncrementalLowering.ActiveNumberOverrides != null)
                    foreach (var pair in IncrementalLowering.ActiveNumberOverrides)
                        classNumbers[pair.Key] = pair.Value;
            }

            var usedClasses = new HashSet<string>();
            var uses = new List<(int User, string Tag, int Declarer)>();
            var plainDeclarations = new List<(int Tree, int Line, string Name, string Tag)>();
            LoweringProgress.Enter(LoweringProgress.Stage.Classes);
            if (ClassLowering.MayHaveClasses(current))
            {
                current = ClassLowering.Run(current, diagnostics, GetMetadataReferences(), usedClasses, classNumbers, uses, plainDeclarations);
                SourceMap.RegisterTrees(current);
            }
            // 変更分だけの書き換え（#204・#243）：どのファイルがどのクラスを使うかを、ファイルのパスで渡す
            IncrementalLowering.CollectedUses = uses
                .Select(u => (User: fileKeys[u.User], u.Tag, Declarer: u.Declarer >= 0 ? fileKeys[u.Declarer] : null)).ToList();
            // 使われている普通のクラスの組は、書き換えに入れなかったファイルからの分（前回の結果）を足して、全体の組にする。
            // 組が前回と変わったときは、呼んだ側が、そのクラスを宣言したファイルを書き換え直す（使われないクラスは元に戻すため）
            if (IncrementalLowering.ActivePins != null)
                usedClasses.UnionWith(IncrementalLowering.ActiveOutsideUses ?? (IEnumerable<string>)IncrementalLowering.ActivePins.usedClasses);
            else if (IncrementalLowering.CollectedPins != null)
            {
                var fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var u in IncrementalLowering.CollectedUses)
                    if (u.Declarer != null && !fileOf.ContainsKey(u.Tag))
                        fileOf[u.Tag] = u.Declarer;
                foreach (string u in usedClasses.OrderBy(u => u, StringComparer.Ordinal))
                {
                    IncrementalLowering.CollectedPins.usedClasses.Add(u);
                    IncrementalLowering.CollectedPins.usedClassFiles.Add(fileOf.TryGetValue(u, out string f) ? f : "");
                }
            }

            // 汎用クラスの中で出たインタフェースのエラーは、UdonSharpBehaviour から使われるクラスのものだけ残す
            // （使われないクラスは書き換えず、検査もしない。#49 と同じ）
            diagnostics.DropUnusedOwners(usedClasses);
            current = RestoreUnusedClasses(current, rewrittenClasses, usedClasses);
            // 使われない普通のクラスは、中身も空にする（#267）。元に戻すだけでは、ほかの段の書き換え（タプル・デリゲートなど）が中に残り、
            // U# でも使う型（U# 向けの形になる）と元の C# のコードが合わずに通らないことがある
            current = NonUdonStubs.StubUnusedPlainClasses(current, original, plainDeclarations, usedClasses, stubbed);
            // 使う普通のクラスも、元の宣言の中身は空にする（写しが Udon になる。残すと、U# の側の List・タプルの形と合わない。#268）
            current = NonUdonStubs.StubUsedPlainClasses(current, original, plainDeclarations, usedClasses);
            SourceMap.RegisterTrees(current);
            diagnostics.DropInside(stubbed);

            // 3) List / Dictionary → DataList / DataDictionary（#56）。汎用クラスのコピーの中も含め、UdonSharpBehaviour の中を書き換える
            LoweringProgress.Enter(LoweringProgress.Stage.Collections);
            if (CollectionLowering.MayHaveCollections(current))
            {
                current = CollectionLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }

            // コルーチン → 状態機械と遅れのイベント（#107）。状態に入れる値の型が Udon の型になっているよう、ほかの段のあとに置く
            LoweringProgress.Enter(LoweringProgress.Stage.Coroutines);
            if (CoroutineLowering.MayHaveCoroutines(current))
            {
                current = CoroutineLowering.Run(current, diagnostics, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }
            // Udon にない IEnumerable<T> の型（#280）は、同じメンバーにここまでの段の詳しいエラーがなければ出す
            UdonUnsupportedCheck.ReportDeferred(unsupportedDeferred, diagnostics);

            // 中身を空にした型の宣言を、元のソースの宣言（中身は空）に戻す。宣言に残った段の書き換えが、元の C# と合わないため（#267）
            current = NonUdonStubs.RestoreDeclarations(current, original, stubbed);
            SourceMap.RegisterTrees(current);
            // 中身を空にした型の宣言に、あとの段が出したもの
            diagnostics.DropInside(stubbed);

            LoweringProgress.Enter(LoweringProgress.Stage.HelperNames);
            // 4) 基底と派生の UdonSharpBehaviour の両方にできた同じ名前の生成メソッドは、派生の側の名前を変える（#111）
            if (!diagnostics.HasErrors)
            {
                current = InheritedHelperNames.Run(current, GetMetadataReferences());
                SourceMap.RegisterTrees(current);
            }
            LoweringProgress.Enter(LoweringProgress.Stage.Finish);

            LastHadErrors = diagnostics.HasErrors;
            // 一部のファイルだけの書き換え（#204）でエラーが出たら、結果は使わず、呼んだ側が全部を書き換え直す（エラーはそちらで出す）
            if (IncrementalLowering.SubsetMode && diagnostics.HasErrors)
            {
                IncrementalLowering.SubsetHadErrors = true;
                return;
            }

            // エラーがあれば U# はこの直後でコンパイルを止めるので、書き換えた tree は使われない。
            // 元の tree のままにしておくと、U# が診断の位置からファイル名を引ける（binding.tree と照合するため）
            if (diagnostics.HasErrors && context != null)
            {
                diagnostics.Report(context, original);
                return;
            }

            for (int i = 0; i < bindings.Length; i++)
            {
                if (ReferenceEquals(current[i], original[i]))
                    continue;

                object binding = bindings.GetValue(i);
                string newText = current[i].GetText().ToString();
                treeField.SetValue(binding, current[i]);
                sourceTextField?.SetValue(binding, newText);

                if (DumpEnabled)
                    Dump(binding, newText);
            }

            // 警告・注意は、変更分だけの書き換え（#204）のために、ファイルごとに記録する。その書き換えの途中（SubsetMode）では出さず、
            // 呼んだ側が、前回の結果を使ったファイルの分と合わせて出す
            bool emit = !IncrementalLowering.SubsetMode;
            var warnings = new List<(int Tree, int Line, int Character, string Text)>();
            diagnostics.Report(context, current, warnings, emit);

            Notices.AddRewritten(notices, original, current, UdonSharpPlusSettings.IsEnabled);
            var paths = new List<string>(bindings.Length);
            foreach (object b in bindings)
                paths.Add(UdonSharpInternals.BindingFilePath?.GetValue(b) as string);
            List<Notices.Candidate> candidates = !diagnostics.HasErrors && !notices.IsEmpty
                ? notices.Candidates(paths, usedClasses)
                : new List<Notices.Candidate>();
            if (emit)
                Notices.Emit(candidates);
            IncrementalLowering.RecordDiagnostics(paths, warnings, candidates);
            if (IncrementalLowering.CollectedPins != null)
                IncrementalLowering.CollectedPins.implementationKeys = InterfaceNaming.ImplementationKeys.OrderBy(k => k, StringComparer.Ordinal).ToList();

            if (!diagnostics.HasErrors)
                IncrementalLowering.Store(bindings, original, current, context);
        }

        /// <summary>binding の配列を、その場でファイルのパスの順に並べ替える（パスが取れなければ、そのまま）</summary>
        internal static void SortByFilePath(Array bindings)
        {
            FieldInfo pathField = UdonSharpInternals.BindingFilePath;
            if (pathField == null || bindings.Length < 2)
                return;
            object[] items = bindings.Cast<object>().ToArray();
            // 拡張子を除いたパスで比べる（Foo.cs を Foo.Part.cs より前にする）。同じなら元の並びのまま（OrderBy は安定）
            string Key(object b) => pathField.GetValue(b) as string ?? "";
            object[] sorted = items
                .OrderBy(b => Path.ChangeExtension(Key(b), null), StringComparer.Ordinal)
                .ThenBy(Key, StringComparer.Ordinal)
                .ToArray();
            for (int i = 0; i < sorted.Length; i++)
                bindings.SetValue(sorted[i], i);
        }

        /// <summary>インタフェースの段で中身を書き換えた汎用クラス（使われなければ元に戻す）</summary>
        private sealed class RewrittenClass
        {
            public int TreeIndex;
            public string Tag;
            public ClassDeclarationSyntax Original;
        }

        /// <summary>
        /// UdonSharpBehaviour から使われなかった汎用クラスの宣言を、書き換え前に戻す。
        /// 使われないクラスは汎用クラスの段で書き換えないので、インタフェースの段の書き換え（型を object にする、など）だけが残り、
        /// 書き換えられなかった書き方（?. など）が C# として通らなくなるため。インタフェースの宣言は残しているので、元のままで通る
        /// </summary>
        private static List<SyntaxTree> RestoreUnusedClasses(List<SyntaxTree> trees, List<RewrittenClass> rewritten, HashSet<string> used)
        {
            var result = new List<SyntaxTree>(trees);
            foreach (var group in rewritten.Where(c => !used.Contains(c.Tag)).GroupBy(c => c.TreeIndex))
            {
                SyntaxTree tree = result[group.Key];
                SyntaxNode root = tree.GetRoot();
                var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
                foreach (RewrittenClass c in group)
                {
                    int line = c.Original.GetLocation().GetLineSpan().StartLinePosition.Line;
                    ClassDeclarationSyntax target = TypeDeclarations.Of<ClassDeclarationSyntax>(root).FirstOrDefault(d =>
                        d.Identifier.ValueText == c.Original.Identifier.ValueText && d.GetLocation().GetLineSpan().StartLinePosition.Line == line);
                    if (target != null)
                        replacements[target] = c.Original;
                }
                if (replacements.Count == 0)
                    continue;
                SyntaxNode newRoot = root.ReplaceNodes(replacements.Keys, (o, _) => replacements[o]);
                result[group.Key] = CSharpSyntaxTree.ParseText(newRoot.ToFullString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8);
            }
            SourceMap.RegisterTrees(result);
            return result;
        }

        /// <summary>ジェネリッククラスの写しの型番号の枠で、使っている写しの数に足しておく予約の数（#243）</summary>
        internal const int ClassNumberReserve = 4;

        /// <summary>写しが count 個のときの枠の大きさ（予約が常に 1〜ClassNumberReserve 個残る）</summary>
        internal static int ClassNumberBlockSize(int count) => (count / ClassNumberReserve + 1) * ClassNumberReserve;

        /// <summary>ジェネリッククラスの宣言 1 つ分の、型番号の枠（#243）</summary>
        internal sealed class NumberBlock
        {
            public string Key;             // 宣言の型タグ（Box<T>）
            public int Base;               // 枠の最初の番号
            public int Size;               // 枠の大きさ
            public List<string> Members;   // 写しの型タグ（名前の順。番号は Base + 並びの番号）
            public List<string> Helpers;   // 写しへ振り分ける補助メソッドの名前（__if_…）
        }

        /// <summary>
        /// 汎用クラスの型番号（インスタンスの [1]。#65）を振る。呼び出しヘルパーは型番号の switch で実装クラスへ振り分けるので、
        /// 同じヘルパーで振り分けるクラス（groups の 1 つ）の中では重ならないようにする。
        /// 番号は、まとまり（ジェネリックでないクラスは 1 つずつ、ジェネリッククラスの写しは宣言ごと）の名前の順に、
        /// 重ならない最小の番号から取る（複数のグループに入るクラスも 1 つ）。
        /// ジェネリッククラスの写しは、宣言ごとに予約を含む枠（ClassNumberBlockSize）を取り、枠の中で写しの名前の順に振る。
        /// 型引数が増えても枠に収まれば、ほかのクラスの番号は変わらないので、変更分だけの書き換えで、その宣言を使うファイルだけを書き換えればよい（#243）。
        /// 番号が小さいほど U# の switch がジャンプテーブルになりやすい（0〜256）。どこのグループにも入らないクラスは 0（表に入れない）
        /// </summary>
        private static void AssignClassNumbers(IEnumerable<List<INamedTypeSymbol>> groups, Dictionary<string, int> numbers, List<NumberBlock> blocks)
        {
            var groupsOf = new Dictionary<string, List<List<INamedTypeSymbol>>>();
            foreach (List<INamedTypeSymbol> group in groups)
                foreach (INamedTypeSymbol c in group)
                {
                    string tag = ClassLowering.TagOf(c);
                    if (!groupsOf.TryGetValue(tag, out var list))
                        groupsOf[tag] = list = new List<List<INamedTypeSymbol>>();
                    if (!list.Contains(group))
                        list.Add(group);
                }

            // まとまり：ジェネリッククラスの写しは宣言の型タグ、ほかはそのクラスの型タグ
            var units = new Dictionary<string, (bool Generic, List<string> Members)>(StringComparer.Ordinal);
            foreach (string tag in groupsOf.Keys)
            {
                bool generic = GenericLowering.CopyDeclarations.TryGetValue(tag, out string declaration);
                string key = generic ? declaration : tag;
                if (!units.TryGetValue(key, out var unit))
                    units[key] = unit = (generic, new List<string>());
                unit.Members.Add(tag);
            }

            var reserved = new Dictionary<List<INamedTypeSymbol>, HashSet<int>>();
            foreach (var pair in units.OrderBy(u => u.Key, StringComparer.Ordinal))
            {
                List<string> members = pair.Value.Members.OrderBy(t => t, StringComparer.Ordinal).ToList();
                int size = pair.Value.Generic ? ClassNumberBlockSize(members.Count) : 1;
                var mine = members.SelectMany(t => groupsOf[t]).Distinct().ToList();
                foreach (var group in mine)
                    if (!reserved.ContainsKey(group))
                        reserved[group] = new HashSet<int>();
                int start = 0;
                while (mine.Any(g => Enumerable.Range(start, size).Any(reserved[g].Contains)))
                    start++;
                foreach (var group in mine)
                    for (int k = 0; k < size; k++)
                        reserved[group].Add(start + k);
                for (int k = 0; k < members.Count; k++)
                    numbers[members[k]] = start + k;
                if (pair.Value.Generic)
                    blocks?.Add(new NumberBlock { Key = pair.Key, Base = start, Size = size, Members = members });
            }
        }

        /// <summary>インタフェースの書き換え。書き換えた tree の一覧を返す（変わらない tree はそのまま）</summary>
        /// <param name="classNumbers">汎用クラスの型番号（型タグ → 番号）を入れて返す（#65）</param>
        /// <param name="reachableImplementers">振り分けに入れる普通のクラスの型タグ（UdonSharpBehaviour から届くもの。#270）。ジェネリッククラスの写しは宣言の型タグで見る</param>
        private static List<SyntaxTree> LowerInterfaces(List<SyntaxTree> trees, LoweringDiagnostics diagnostics, List<RewrittenClass> rewrittenClasses,
            Dictionary<string, int> classNumbers, HashSet<string> reachableImplementers)
        {
            var compilation = Compilations.For(trees, GetMetadataReferences());

            var interfaces = CollectInterfaces(compilation, trees, diagnostics);
            if (interfaces.Count == 0)
                return trees;
            Prebind.Run(compilation, trees);

            var changedImplementers = new List<INamedTypeSymbol>();
            CollectImplementers(compilation, trees, interfaces, diagnostics, reachableImplementers, changedImplementers);

            // 呼び出しの補助メソッドは、同じシグネチャなら別のインタフェースのメソッドとも共有するので、
            // 汎用クラスへの振り分けは、そのシグネチャのメソッドを持つインタフェースを実装する全クラスにする
            // ただし、戻り値の型が違う別のインタフェースのメソッド（IA.Size() は int、IB.Size() はタプル など）とは共有できないので、
            // そのときは戻り値の型ごとに補助メソッドを分ける
            foreach (var same in interfaces.Values.SelectMany(i => i.Methods).GroupBy(m => m.Signature))
            {
                var returns = same.Select(m => m.Symbol.ReturnType.ToDisplayString()).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
                foreach (MethodInfo m in same)
                {
                    m.HelperKey = returns.Count > 1 ? m.Signature + "__r" + returns.IndexOf(m.Symbol.ReturnType.ToDisplayString()) : m.Signature;
                    // 変更分だけの書き換え（#204）：番号は、見えるインタフェースの組で変わるので、全部のときの名前を使う
                    string key = IncrementalLowering.MethodKey(m.Symbol);
                    if (IncrementalLowering.ActivePins != null)
                    {
                        string pinned = IncrementalLowering.ActivePins.HelperKey(key);
                        if (pinned == null)
                            IncrementalLowering.Miss("new interface method: " + key);
                        else
                            m.HelperKey = pinned;
                    }
                    else if (IncrementalLowering.CollectedPins != null)
                    {
                        IncrementalLowering.CollectedPins.methodKeys.Add(key);
                        IncrementalLowering.CollectedPins.helperKeys.Add(m.HelperKey);
                    }
                }
            }
            // 補助メソッドごとの、振り分ける汎用クラス（UdonSharpBehaviour から届くもの。#270）と、型番号を振る汎用クラス（実装するもの全部）
            Dictionary<string, List<INamedTypeSymbol>> ImplsByHelper(Func<InterfaceInfo, List<INamedTypeSymbol>> of)
            {
                var map = new Dictionary<string, List<INamedTypeSymbol>>();
                foreach (InterfaceInfo info in interfaces.Values)
                    foreach (MethodInfo m in info.Methods)
                    {
                        if (!map.TryGetValue(m.HelperKey, out var list))
                            map[m.HelperKey] = list = new List<INamedTypeSymbol>();
                        foreach (INamedTypeSymbol c in of(info))
                            if (!list.Contains(c, SymbolEqualityComparer.Default))
                                list.Add(c);
                    }
                foreach (var list in map.Values)
                    list.Sort((a, b) => string.CompareOrdinal(a.ToDisplayString(), b.ToDisplayString()));
                return map;
            }
            var classImpls = ImplsByHelper(i => i.ImplClasses);

            var blocks = new List<NumberBlock>();
            AssignClassNumbers(ImplsByHelper(i => i.AllImplClasses).Values, classNumbers, blocks);
            // 枠の写しへ振り分ける補助メソッド（変更分だけのとき、番号が変わったら、それを呼ぶファイルも書き換える。#243）
            foreach (NumberBlock b in blocks)
            {
                var members = new HashSet<string>(b.Members, StringComparer.Ordinal);
                b.Helpers = interfaces.Values.Where(i => i.AllImplClasses.Any(c => members.Contains(ClassLowering.TagOf(c))))
                    .SelectMany(i => new[] { i.IsHelper, i.AsHelper }.Concat(i.Methods.Select(m => m.CallHelper)))
                    .Distinct().OrderBy(h => h, StringComparer.Ordinal).ToList();
            }
            // 変更分だけの書き換え（#270）：振り分けに入るかが前回と変わったクラスの、インタフェースの補助メソッド。それを持つファイルを書き換え直す
            if (IncrementalLowering.ActivePins != null && changedImplementers.Count > 0)
                IncrementalLowering.ChangedImplementerHelpers = interfaces.Values
                    .Where(i => i.AllImplClasses.Any(c => changedImplementers.Contains(c, SymbolEqualityComparer.Default)))
                    .SelectMany(i => new[] { i.IsHelper, i.AsHelper }.Concat(i.Methods.Select(m => m.CallHelper)))
                    .Distinct().OrderBy(h => h, StringComparer.Ordinal).ToList();
            // 変更分だけの書き換え（#204）：型番号は、見えるクラスの組で変わるので、全部のときの番号を使う
            if (IncrementalLowering.ActivePins != null)
            {
                // ジェネリッククラスの写しが増えた・減った宣言は、前回と同じ大きさの枠に収まるなら、枠の中で名前の順に振り直す（#243）。
                // 写しを宣言したファイルが書き換えに入っていれば、それを使うファイルもすべて入るので、見えている写しの組は全体のものと同じ
                IncrementalLowering.Pins pins = IncrementalLowering.ActivePins;
                var overrides = new Dictionary<string, int>(StringComparer.Ordinal);
                var changes = new List<NumberBlock>();
                foreach (NumberBlock b in blocks)
                {
                    int p = pins.blockKeys.IndexOf(b.Key);
                    if (p < 0)
                    {
                        IncrementalLowering.Miss("new class number block: " + b.Key);
                        continue;
                    }
                    List<string> old = IncrementalLowering.Pins.Split(pins.blockMembers[p]);
                    if (old.SequenceEqual(b.Members))
                        continue;
                    if (pins.blockSizes[p] != b.Size)
                    {
                        IncrementalLowering.Miss("class number block resized: " + b.Key);
                        continue;
                    }
                    for (int k = 0; k < b.Members.Count; k++)
                        overrides[b.Members[k]] = pins.blockBases[p] + k;
                    changes.Add(new NumberBlock { Key = b.Key, Base = pins.blockBases[p], Size = b.Size, Members = b.Members, Helpers = b.Helpers });
                }
                foreach (string tag in classNumbers.Keys.ToList())
                {
                    if (overrides.TryGetValue(tag, out int moved))
                        classNumbers[tag] = moved;
                    else if (pins.TryNumber(tag, out int pinned))
                        classNumbers[tag] = pinned;
                    else
                        IncrementalLowering.Miss("new class number: " + tag);
                }
                IncrementalLowering.ActiveNumberOverrides = overrides;
                IncrementalLowering.BlockChanges = changes;
                IncrementalLowering.SubsetBlockKeys = blocks.Select(b => b.Key).ToList();
            }
            else if (IncrementalLowering.CollectedPins != null)
            {
                foreach (var pair in classNumbers)
                {
                    IncrementalLowering.CollectedPins.classTags.Add(pair.Key);
                    IncrementalLowering.CollectedPins.classNumbers.Add(pair.Value);
                }
                foreach (NumberBlock b in blocks)
                {
                    IncrementalLowering.CollectedPins.blockKeys.Add(b.Key);
                    IncrementalLowering.CollectedPins.blockBases.Add(b.Base);
                    IncrementalLowering.CollectedPins.blockSizes.Add(b.Size);
                    IncrementalLowering.CollectedPins.blockMembers.Add(string.Join("\n", b.Members));
                    IncrementalLowering.CollectedPins.blockHelpers.Add(string.Join("\n", b.Helpers));
                }
            }

            var result = new List<SyntaxTree>(trees.Count);
            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                var rewriter = new Rewriter(model, interfaces, classImpls, classNumbers, diagnostics);
                SyntaxNode newRoot = rewriter.Visit(tree.GetRoot());
                foreach (var (tag, decl) in rewriter.RewrittenClasses)
                    rewrittenClasses.Add(new RewrittenClass { TreeIndex = result.Count, Tag = tag, Original = decl });
                result.Add(rewriter.Changed
                    ? CSharpSyntaxTree.ParseText(newRoot.ToFullString(), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8)
                    : tree);
            }
            return result;
        }

        /// <summary>本パッケージが出すエラー・警告</summary>
        internal sealed class LoweringDiagnostics
        {
            private const string Prefix = "[UdonSharpPlus] ";

            private readonly List<(bool IsError, Location Location, string Message, string Owner)> _entries =
                new List<(bool IsError, Location Location, string Message, string Owner)>();

            public bool HasErrors => _entries.Any(e => e.IsError);

            /// <param name="owner">汎用クラスの中で出たものなら、そのクラスの名前（ClassLowering.ClassInfo.Tag と同じ表記）</param>
            public void Error(Location location, string message, string owner = null) => _entries.Add((true, location, message, owner));

            public void Warning(Location location, string message) => _entries.Add((false, location, message, null));

            /// <summary>足したエラー（足した順。テスト用）</summary>
            internal IEnumerable<(Location Location, string Message)> Errors => _entries.Where(e => e.IsError).Select(e => (e.Location, e.Message));

            /// <summary>今までに足したエラー・警告の数（InsertErrors の位置に使う）</summary>
            public int Count => _entries.Count;

            /// <summary>エラーを index の位置に足す（あとで見つけたエラーを、前の作りで足していた順に並べるため）</summary>
            public void InsertErrors(int index, IEnumerable<(Location Location, string Message)> errors) =>
                _entries.InsertRange(index, errors.Select(e => (true, e.Location, e.Message, (string)null)));

            /// <summary>
            /// 中身を空にした型（#267）の中の位置に出すが、UdonSharpBehaviour から使ったことによるエラー
            /// （ユーザー定義の構造体・外部のクラスを継承したクラスを使った、など）。DropInside で捨てない
            /// </summary>
            public void ErrorOnUse(Location location, string message) => _entries.Add((true, location, message, UseOwner));

            private const string UseOwner = "\0use";

            /// <summary>汎用クラスの中で出たもののうち、使われないクラスのものを捨てる</summary>
            public void DropUnusedOwners(HashSet<string> usedClasses) =>
                _entries.RemoveAll(e => e.Owner != null && e.Owner != UseOwner && !usedClasses.Contains(e.Owner));

            /// <summary>中身を空にした型（#267）の中で出たものを捨てる（その型は Udon にならないので、書き換えの段の検査は要らない）</summary>
            public void DropInside(NonUdonStubs.Ranges ranges) =>
                _entries.RemoveAll(e => e.Owner != UseOwner && ranges.Contains(e.Location));

            /// <param name="context">U# の CompilationContext（null ならログに出す）</param>
            /// <param name="targets">U# に渡す tree（binding と同じ並び）。位置を同じ binding のこの tree に移す</param>
            /// <param name="warnings">渡すと、出した警告を足す（binding の番号・行・列・文。変更分だけの書き換えのキャッシュ用。#204）</param>
            /// <param name="emit">false なら出さない（記録だけ）</param>
            public void Report(object context, IReadOnlyList<SyntaxTree> targets, List<(int Tree, int Line, int Character, string Text)> warnings = null, bool emit = true)
            {
                System.Reflection.MethodInfo add = null;
                Type severityType = null;
                if (context != null && _entries.Count > 0)
                {
                    severityType = UdonSharpInternals.DiagnosticSeverity;
                    add = UdonSharpInternals.AddDiagnosticWithLocation;
                    if (add == null)
                        Debug.LogWarning(Prefix + Loc.T("CompilationContext.AddDiagnostic が見つからないため、エラー・警告をログに出します。UdonSharp の内部が変わった可能性があります", "CompilationContext.AddDiagnostic was not found, so errors and warnings are written to the log. UdonSharp's internals may have changed"));
                }

                // 警告を先、エラーを後に（従来のログと同じ順）。同じ位置・内容の重複は 1 つにする
                var seen = new HashSet<string>();
                foreach (var entry in _entries.OrderBy(e => e.IsError))
                {
                    // 汎用クラスのコピーの中なら、元のクラスの位置に戻す（#52）
                    SourceMap.Entry source = SourceMap.Find(entry.Location, out int anchor);
                    Location location = source != null && source.TreeIndex >= 0 && source.TreeIndex < targets.Count
                        ? SourceMap.ToLocation(source, targets[source.TreeIndex], entry.Location, anchor) ?? Remap(entry.Location, targets)
                        : Remap(entry.Location, targets);
                    string message = source != null && !ReferenceEquals(location, entry.Location)
                        ? entry.Message + SourceMap.Describe(source)
                        : entry.Message;
                    // ジェネリッククラスのコピーが複数あると、同じ位置に同じエラーが「どのコピーの中か」だけ違って並ぶので、
                    // 末尾の説明を除いた内容で比べて 1 つにする（#81）
                    if (!seen.Add($"{entry.IsError}|{At(location, entry.Message)}"))
                        continue;

                    if (warnings != null && !entry.IsError && location != null && location.IsInSource)
                    {
                        int tree = -1;
                        for (int t = 0; t < targets.Count; t++)
                            if (ReferenceEquals(targets[t], location.SourceTree))
                                tree = t;
                        var start = location.GetLineSpan().StartLinePosition;
                        warnings.Add((tree, start.Line, start.Character, Prefix + message));
                    }
                    if (!emit)
                        continue;

                    if (add != null)
                    {
                        object severity = Enum.Parse(severityType, entry.IsError ? "Error" : "Warning");
                        add.Invoke(context, new[] { severity, location, Prefix + message });
                    }
                    else if (entry.IsError)
                        Debug.LogError(Prefix + At(location, message));
                    else
                        Debug.LogWarning(Prefix + At(location, message));
                }
            }

            /// <summary>
            /// 書き換えでは行数を変えないので、同じ binding の U# に渡す tree の、同じ行・列の位置にする
            /// （途中の書き換えでできた tree の位置も、元の tree の位置も、この方法で移せる。列は書き換えでずれることがある）。
            /// tree はファイルパスではなく binding の番号で対応付ける（U# の tree はパスを持たないため）
            /// </summary>
            private static Location Remap(Location location, IReadOnlyList<SyntaxTree> targets)
            {
                int index = location != null && location.IsInSource ? SourceMap.TreeIndex(location.SourceTree) : -1;
                if (index < 0 || index >= targets.Count || ReferenceEquals(location.SourceTree, targets[index]))
                    return location;
                SyntaxTree target = targets[index];

                var start = location.GetLineSpan().StartLinePosition;
                var lines = target.GetText().Lines;
                if (start.Line >= lines.Count)
                    return location;

                // 途中の段の tree の列は、前の段で書き換えた行なら、書き換える前の列に戻す（#287）
                int character = SourceMap.SourceCharacter(location.SourceTree, location.SourceSpan.Start);
                var line = lines[start.Line];
                int position = line.Start + Math.Min(character, line.End - line.Start);
                return Location.Create(target, new Microsoft.CodeAnalysis.Text.TextSpan(position, 0));
            }
        }

        /// <summary>"path(line,col): message" の形にする（U# や Roslyn の診断と同じ書式）</summary>
        internal static string At(Location location, string message)
        {
            if (location == null || !location.IsInSource)
                return message;
            var span = location.GetLineSpan();
            return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {message}";
        }

        private static Dictionary<INamedTypeSymbol, InterfaceInfo> CollectInterfaces(CSharpCompilation compilation, List<SyntaxTree> trees, LoweringDiagnostics diagnostics)
        {
            var result = new Dictionary<INamedTypeSymbol, InterfaceInfo>(SymbolEqualityComparer.Default);

            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                foreach (var decl in TypeDeclarations.Of<InterfaceDeclarationSyntax>(tree.GetRoot()))
                {
                    if (model.GetDeclaredSymbol(decl) is INamedTypeSymbol symbol && !result.ContainsKey(symbol))
                    {
                        result.Add(symbol, new InterfaceInfo
                        {
                            Symbol = symbol,
                            Key = InterfaceNaming.Sanitize(symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)),
                        });
                    }
                }
            }

            // メソッド名はインタフェース型→UdonSharpBehaviour の置換を反映して作る（全インタフェースが揃ってから）
            Func<INamedTypeSymbol, bool> erase = t => result.ContainsKey(t.OriginalDefinition);
            foreach (InterfaceInfo info in result.Values)
            {
                // Udon 上の名前は元のメソッド名なので、同じ名前で引数の違うメソッドは置けない（継承したインタフェースを含む）
                var all = new[] { info.Symbol }.Concat(info.Symbol.AllInterfaces)
                    .SelectMany(i => i.GetMembers().OfType<IMethodSymbol>())
                    .Where(m => m.MethodKind == MethodKind.Ordinary)
                    .ToList();
                foreach (var group in all.GroupBy(m => m.Name).Where(g => g.Count() > 1))
                {
                    IMethodSymbol own = group.FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, info.Symbol));
                    if (own != null)
                        diagnostics.Error(own.Locations.FirstOrDefault(),
                            Loc.T($"'{info.Symbol.Name}.{group.Key}' : インタフェースのメソッドのオーバーロードは未対応です（Udon 上の名前が元のメソッド名になるため、名前を変えてください）", $"'{info.Symbol.Name}.{group.Key}' : Overloading interface methods is not supported (the name in Udon is the original method name, so use different names)"));
                }

                foreach (ISymbol member in info.Symbol.GetMembers())
                {
                    if (member is IMethodSymbol m && m.MethodKind == MethodKind.Ordinary)
                        info.Methods.Add(new MethodInfo { Symbol = m, Signature = InterfaceNaming.SignatureName(m, erase) });
                    else if (!(member is IMethodSymbol))
                        diagnostics.Warning(member.Locations.FirstOrDefault(), Loc.T($"'{member}' : インタフェースはメソッドのみ対応しています（プロパティ/イベントは未対応）", $"'{member}' : Interfaces support only methods (properties and events are not supported)"));
                }
            }

            return result;
        }

        /// <summary>
        /// 1) is/as 判定用に、各インタフェースを実装する具象 UdonSharpBehaviour の型IDを集める。
        ///    型IDは U# が全 Behaviour のヒープに置く "__refl_typeid" と同じ計算式（TypeSymbol.GetFullTypeName → SHA256）。
        /// 2) 名前を固定化する実装メソッドのキーを集める。U# はオーバーライドを根元のメソッドの名前で呼ぶので、
        ///    オーバーライド元もたどって登録する。
        /// </summary>
        private static void CollectImplementers(CSharpCompilation compilation, List<SyntaxTree> trees,
            Dictionary<INamedTypeSymbol, InterfaceInfo> interfaces, LoweringDiagnostics diagnostics, HashSet<string> reachableImplementers,
            List<INamedTypeSymbol> changedImplementers)
        {
            var fullTypeFormat = (SymbolDisplayFormat)UdonSharpInternals.FullTypeFormat.GetValue(null);
            var getTypeId = UdonSharpInternals.GetTypeId;

            Func<INamedTypeSymbol, bool> erase = t => interfaces.ContainsKey(t.OriginalDefinition);
            var keys = new HashSet<string>();
            var reported = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

            foreach (SyntaxTree tree in trees)
            {
                SemanticModel model = compilation.Model(tree);
                foreach (var decl in TypeDeclarations.Of<ClassDeclarationSyntax>(tree.GetRoot()))
                {
                    if (!(model.GetDeclaredSymbol(decl) is INamedTypeSymbol cls))
                        continue;

                    if (!IsUdonSharpBehaviour(cls))
                    {
                        if (ClassLowering.IsPlainClass(cls))
                            CollectClassImplementer(cls, interfaces, diagnostics, reported, IsReachableImplementer(cls, interfaces, reachableImplementers, changedImplementers));
                        continue;
                    }

                    long id = (long)getTypeId.Invoke(null, new object[] { cls.ToDisplayString(fullTypeFormat) });

                    foreach (INamedTypeSymbol implemented in cls.AllInterfaces)
                    {
                        if (!interfaces.TryGetValue(implemented.OriginalDefinition, out var info))
                            continue;

                        if (!cls.IsAbstract && !info.ImplTypeIds.Contains(id))
                            info.ImplTypeIds.Add(id);

                        foreach (MethodInfo m in info.Methods)
                        {
                            if (!(cls.FindImplementationForInterfaceMember(m.Symbol) is IMethodSymbol impl))
                                continue;

                            if (impl.ExplicitInterfaceImplementations.Length > 0)
                            {
                                diagnostics.Error(impl.Locations.FirstOrDefault(), Loc.T($"'{cls.Name}.{m.Symbol.Name}' : 明示的インタフェース実装は未対応です。public メソッドとして実装してください", $"'{cls.Name}.{m.Symbol.Name}' : Explicit interface implementations are not supported. Implement it as a public method"));
                                continue;
                            }

                            for (IMethodSymbol cur = impl; cur != null; cur = cur.OverriddenMethod)
                                keys.Add(InterfaceNaming.Key(cur, erase));

                            CheckNoOverload(cls, impl, m.Symbol, diagnostics, reported);
                        }
                    }
                }
            }

            InterfaceNaming.ImplementationKeys = keys;
        }

        /// <summary>
        /// 普通のクラスを振り分けに入れるか（#270）。UdonSharpBehaviour から届かないクラスは、インスタンスが Udon にないので入れない
        /// （中身は #267 と同じく空にして渡す）。ジェネリッククラスの写しは、宣言が届くかで見る。
        /// 変更分だけの書き換えでは、前回と振り分けに入るかが変わった（初めて使う・最後の使いをやめた）クラスを changed に入れる。
        /// そのインタフェースの補助メソッドを持つファイルは、書き換え直す（書き換えないファイルの振り分けが、前回の組のままになるため）
        /// </summary>
        private static bool IsReachableImplementer(INamedTypeSymbol cls, Dictionary<INamedTypeSymbol, InterfaceInfo> interfaces, HashSet<string> reachable,
            List<INamedTypeSymbol> changed)
        {
            if (reachable == null)
                return true;
            string tag = ClassLowering.TagOf(cls);
            bool now = reachable.Contains(tag)
                || GenericLowering.CopyDeclarations.TryGetValue(tag, out string declaration) && reachable.Contains(declaration);
            // 前回の組：振り分けに入るクラスは UdonSharpBehaviour から使われるので、使われる普通のクラスの組（覚えた値）に入っている
            if (IncrementalLowering.ActivePins != null && now != IncrementalLowering.ActivePins.usedClasses.Contains(tag)
                && cls.AllInterfaces.Any(i => interfaces.ContainsKey(i.OriginalDefinition)))
                changed?.Add(cls);
            return now;
        }

        /// <summary>
        /// インタフェースを実装する汎用クラス（#50）。呼び出しは普通の C# の呼び出しにする（Udon 上の名前は関係ない）ので、
        /// オーバーロードの制約はない。明示的インタフェース実装だけは、((Bullet)x).M(a) で呼べないので未対応
        /// </summary>
        /// <param name="reachable">振り分けに入れるか（IsReachableImplementer）。入れないクラスも、型番号は振る（AllImplClasses）</param>
        private static void CollectClassImplementer(INamedTypeSymbol cls, Dictionary<INamedTypeSymbol, InterfaceInfo> interfaces,
            LoweringDiagnostics diagnostics, HashSet<ISymbol> reported, bool reachable)
        {
            foreach (INamedTypeSymbol implemented in cls.AllInterfaces)
            {
                if (!interfaces.TryGetValue(implemented.OriginalDefinition, out var info))
                    continue;

                if (!cls.IsAbstract && !cls.IsStatic && !info.AllImplClasses.Contains(cls, SymbolEqualityComparer.Default))
                {
                    info.AllImplClasses.Add(cls);
                    if (reachable)
                        info.ImplClasses.Add(cls);
                }
                if (!reachable)
                    continue;

                foreach (MethodInfo m in info.Methods)
                {
                    if (cls.FindImplementationForInterfaceMember(m.Symbol) is IMethodSymbol impl
                        && impl.ExplicitInterfaceImplementations.Length > 0 && reported.Add(impl))
                        diagnostics.Error(impl.Locations.FirstOrDefault(), Loc.T($"'{cls.Name}.{m.Symbol.Name}' : 明示的インタフェース実装は未対応です。public メソッドとして実装してください", $"'{cls.Name}.{m.Symbol.Name}' : Explicit interface implementations are not supported. Implement it as a public method"),
                            ClassLowering.TagOf(cls));
                }
            }
        }

        /// <summary>
        /// インタフェース実装メソッドは Udon 上で元の名前になるので、素の U# の [NetworkCallable] と同じく、
        /// 同じクラス（基底の UdonSharpBehaviour を含む）に同じ名前のメソッドを置けない（引数なしでも）。
        /// オーバーライドの関係にあるものは同じメソッドとみなす。
        /// </summary>
        private static void CheckNoOverload(INamedTypeSymbol cls, IMethodSymbol impl, IMethodSymbol interfaceMethod,
            LoweringDiagnostics diagnostics, HashSet<ISymbol> reported)
        {
            IMethodSymbol root = impl;
            while (root.OverriddenMethod != null)
                root = root.OverriddenMethod;

            for (INamedTypeSymbol t = cls; t != null && t.ToDisplayString() != "UdonSharp.UdonSharpBehaviour"; t = t.BaseType)
            {
                foreach (IMethodSymbol other in t.GetMembers(impl.Name).OfType<IMethodSymbol>())
                {
                    IMethodSymbol otherRoot = other;
                    while (otherRoot.OverriddenMethod != null)
                        otherRoot = otherRoot.OverriddenMethod;
                    if (SymbolEqualityComparer.Default.Equals(otherRoot, root) || !reported.Add(other))
                        continue;

                    diagnostics.Error(other.Locations.FirstOrDefault(),
                        Loc.T($"'{cls.Name}.{impl.Name}' : インタフェース（{interfaceMethod.ContainingType.Name}）の実装メソッドと同じ名前のメソッドは置けません", $"'{cls.Name}.{impl.Name}' : A method with the same name as an implementation of interface {interfaceMethod.ContainingType.Name} cannot be declared") +
                        Loc.T("（Udon 上の名前が元のメソッド名になるため。[NetworkCallable] と同じ制約です）", " (the name in Udon is the original method name; this is the same restriction as [NetworkCallable])"));
                }
            }
        }

        internal static bool IsUdonSharpBehaviour(INamedTypeSymbol type) => UdonSharpBehaviourFact.Of(type);

        /// <summary>型ごとに 1 回だけ調べる（#165。書き換えの段が式ごとに呼ぶ）</summary>
        private static readonly TypeFact UdonSharpBehaviourFact = new TypeFact(t => ComputeIsUdonSharpBehaviour((INamedTypeSymbol)t));

        private static bool ComputeIsUdonSharpBehaviour(INamedTypeSymbol type)
        {
            for (var t = type.BaseType; t != null; t = t.BaseType)
                if (t.ToDisplayString() == "UdonSharp.UdonSharpBehaviour")
                    return true;
            return false;
        }

        /// <summary>
        /// 値が使われない位置に書かれた式か（代入・インクリメントを文に書き換えてよいか）。
        /// 式文、for の増分、戻り値が void のラムダの式の本体（ForEach(x => a.b = x) など。C# では文と同じ意味。#73）
        /// </summary>
        internal static bool IsStatementExpression(ExpressionSyntax node, SemanticModel model)
        {
            switch (node.Parent)
            {
                case ExpressionStatementSyntax _:
                    return true;
                case ForStatementSyntax f:
                    return f.Incrementors.Contains(node);
                case LambdaExpressionSyntax lambda when lambda.Body == node:
                    return model.GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol d && d.DelegateInvokeMethod != null && d.DelegateInvokeMethod.ReturnsVoid;
                // 式形式のメンバーで、値を返さないもの（コンストラクタ、set、void のメソッド・ローカル関数）の本体（#79）
                case ArrowExpressionClauseSyntax arrow:
                    switch (arrow.Parent)
                    {
                        case ConstructorDeclarationSyntax _:
                        case DestructorDeclarationSyntax _:
                            return true;
                        case AccessorDeclarationSyntax accessor:
                            return !accessor.IsKind(SyntaxKind.GetAccessorDeclaration);
                        case MethodDeclarationSyntax method:
                            return model.GetDeclaredSymbol(method) is IMethodSymbol m && m.ReturnsVoid;
                        case LocalFunctionStatementSyntax local:
                            return model.GetDeclaredSymbol(local) is IMethodSymbol lm && lm.ReturnsVoid;
                        default:
                            return false;
                    }
                default:
                    return false;
            }
        }

        /// <summary>
        /// UdonSharp 自身のライブラリ（UdonSharp.Lib.Internal.GetComponentShim など）の型か。
        /// ユーザーのスクリプトと一緒にコンパイル対象に入るが、UdonSharp が名前で探して呼ぶので、書き換えてはいけない（#78）
        /// </summary>
        internal static bool IsUdonSharpLibrary(ISymbol symbol)
        {
            string ns = symbol.ContainingNamespace?.ToDisplayString();
            return ns == "UdonSharp.Lib" || ns != null && ns.StartsWith("UdonSharp.Lib.", StringComparison.Ordinal);
        }

        private static readonly HashSet<string> GetComponentNames = new HashSet<string>
        {
            "GetComponent", "GetComponents", "GetComponentInChildren", "GetComponentsInChildren", "GetComponentInParent", "GetComponentsInParent",
        };

        /// <summary>
        /// Component・GameObject の GetComponent 系（型引数で取得するもの）なら、その型引数。違えば null。
        /// インタフェース・普通のクラスを渡すと、書き換えで GetComponent&lt;object&gt; などになり、実行時に例外で止まる（#76）
        /// </summary>
        internal static ITypeSymbol GetComponentTypeArgument(IMethodSymbol method)
        {
            if (!method.IsGenericMethod || method.TypeArguments.Length != 1 || !GetComponentNames.Contains(method.Name))
                return null;
            string container = method.ContainingType?.ToDisplayString();
            return container == "UnityEngine.Component" || container == "UnityEngine.GameObject" || container == "UdonSharp.UdonSharpBehaviour"
                ? method.TypeArguments[0]
                : null;
        }

        internal static string GetComponentError(IMethodSymbol method, ITypeSymbol type) =>
            Loc.T($"'{method.Name}<{type.Name}>' : インタフェース・普通のクラスは GetComponent 系で取得できません（実行時に例外になります）。", $"'{method.Name}<{type.Name}>' : Interfaces and plain classes cannot be retrieved with GetComponent and similar methods (it throws at runtime). ") +
            Loc.T("GetComponent<UdonSharpBehaviour>() などで受けて、is / キャストしてください", "Receive it as GetComponent<UdonSharpBehaviour>() or similar, then use is / a cast");

        private static IEnumerable<MetadataReference> GetMetadataReferences()
        {
            return (IEnumerable<MetadataReference>)UdonSharpInternals.GetMetadataReferences.Invoke(null, null);
        }

        private static void ClearDump()
        {
            try
            {
                // 出力先を差し替えたときの設定ミスで、ほかのフォルダを消さないよう、名前に UdonSharpPlus を含むフォルダだけを消す
                if (string.IsNullOrEmpty(DumpDir) || Path.GetFileName(Path.GetFullPath(DumpDir).TrimEnd('/', '\\')).IndexOf("UdonSharpPlus", StringComparison.Ordinal) < 0)
                    return;
                if (Directory.Exists(DumpDir))
                    Directory.Delete(DumpDir, recursive: true);
            }
            catch
            {
                // デバッグ用の出力なので失敗は無視
            }
        }

        internal static void Dump(object binding, string text)
        {
            try
            {
                string path = DumpPath((string)UdonSharpInternals.BindingFilePath.GetValue(binding));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
            }
            catch
            {
                // デバッグ用の出力なので失敗は無視
            }
        }

        /// <summary>
        /// 出力するファイルのパス。スクリプトのプロジェクトからの相対パスのまま置く（Assets/A/User.cs → DumpDir/Assets/A/User.cs）。
        /// ファイル名だけだと、別のフォルダの同じ名前のスクリプトが上書きし合う（#100）。
        /// プロジェクトの外の絶対パスは、ドライブなどを除いて _external/ の下に置く
        /// </summary>
        internal static string DumpPath(string filePath)
        {
            string relative = filePath.Replace('\\', '/');
            if (Path.IsPathRooted(relative))
            {
                string project = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
                relative = relative.StartsWith(project, StringComparison.OrdinalIgnoreCase)
                    ? relative.Substring(project.Length)
                    : "_external/" + relative.Substring(Path.GetPathRoot(relative).Length);
            }
            // 「..」で出力先の外に出ないようにする
            var parts = relative.Split('/').Where(p => p.Length > 0 && p != "." && p != "..");
            return Path.Combine(DumpDir, Path.Combine(parts.ToArray()));
        }

        // ------------------------------------------------------------------

        private sealed class ClassState
        {
            public readonly HashSet<MethodInfo> CallHelpers = new HashSet<MethodInfo>();
            public readonly HashSet<InterfaceInfo> IsHelpers = new HashSet<InterfaceInfo>();
            public readonly HashSet<InterfaceInfo> AsHelpers = new HashSet<InterfaceInfo>();
        }

        private sealed class Rewriter : CSharpSyntaxRewriter
        {
            private readonly SemanticModel _model;
            private readonly Dictionary<INamedTypeSymbol, InterfaceInfo> _interfaces;
            private readonly Dictionary<string, List<INamedTypeSymbol>> _classImpls;   // シグネチャ → 実装する汎用クラス
            private readonly Dictionary<string, int> _classNumbers;                    // 型タグ → 型番号（#65）
            private readonly LoweringDiagnostics _diagnostics;
            private readonly Func<INamedTypeSymbol, bool> _erase;
            private readonly Stack<ClassState> _states = new Stack<ClassState>();

            public bool Changed { get; private set; }

            /// <summary>中身を書き換えた汎用クラス（型タグ、元の宣言）</summary>
            public readonly List<(string Tag, ClassDeclarationSyntax Original)> RewrittenClasses = new List<(string, ClassDeclarationSyntax)>();

            public Rewriter(SemanticModel model, Dictionary<INamedTypeSymbol, InterfaceInfo> interfaces,
                Dictionary<string, List<INamedTypeSymbol>> classImpls, Dictionary<string, int> classNumbers, LoweringDiagnostics diagnostics)
            {
                _model = model;
                _interfaces = interfaces;
                _classImpls = classImpls;
                _classNumbers = classNumbers;
                _diagnostics = diagnostics;
                _erase = t => interfaces.ContainsKey(t.OriginalDefinition);
            }

            private readonly Stack<string> _owners = new Stack<string>();   // 書き換え中の汎用クラス（UdonSharpBehaviour の中なら null）

            private void Error(SyntaxNode node, string message) =>
                _diagnostics.Error(node.GetLocation(), message, _owners.Count > 0 ? _owners.Peek() : null);

            private InterfaceInfo AsTarget(ITypeSymbol type)
            {
                return type is INamedTypeSymbol named && _interfaces.TryGetValue(named.OriginalDefinition, out var info) ? info : null;
            }

            private string TypeName(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array)
                    return TypeName(array.ElementType) + "[]";
                if (AsTarget(type) != null)
                    return ErasedType;
                // List<IShape> → List<object>（型引数の中も置き換える。#56）
                if (type is INamedTypeSymbol named && CollectionLowering.GenericText(named, TypeName) is string generic)
                    return generic;
                return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }

            // インタフェース宣言自体には手を入れない
            public override SyntaxNode VisitInterfaceDeclaration(InterfaceDeclarationSyntax node) => node;

            // using エイリアス（using IDmg = Game.IDamageable;）の右側は名前しか書けないので、object に置き換えない。
            // エイリアスを使う側（IDmg x）は、名前が指すインタフェースとして置き換わる（#79）
            public override SyntaxNode VisitUsingDirective(UsingDirectiveSyntax node) => node;

            // 明示的インタフェース実装（void IFoo.M()）の IFoo は、名前の位置なので object に置き換えられない（エラーは別に出す）
            public override SyntaxNode VisitExplicitInterfaceSpecifier(ExplicitInterfaceSpecifierSyntax node) => node;

            // ---- フィールド（シリアライズ・同期は未対応。#72） ---------------------

            /// <summary>
            /// UdonSharpBehaviour のインタフェース型（とその配列）のフィールドに [SerializeField] / [UdonSynced] / [SerializeReference] があればエラーにする。
            /// object になるので Unity はシリアライズせず（Inspector に出ない）、同期もできないため。public は、コードで代入して使う分には問題ないのでそのまま
            /// （普通のクラス型のフィールドと同じ扱い）
            /// </summary>
            public override SyntaxNode VisitFieldDeclaration(FieldDeclarationSyntax node)
            {
                ITypeSymbol type = _model.GetTypeInfo(node.Declaration.Type).Type;
                bool isArray = type is IArrayTypeSymbol;
                while (type is IArrayTypeSymbol array)
                    type = array.ElementType;
                if (AsTarget(type) == null
                    || !(_model.GetDeclaredSymbol(node.Declaration.Variables[0]) is IFieldSymbol field) || !IsUdonSharpBehaviour(field.ContainingType))
                    return base.VisitFieldDeclaration(node);

                if (node.AttributeLists.SelectMany(l => l.Attributes).Any(a => IsSerializationAttribute(_model.SymbolInfoOf(a).Symbol?.ContainingType)))
                {
                    foreach (VariableDeclaratorSyntax v in node.Declaration.Variables)
                        Error(v, Loc.T($"'{v.Identifier.ValueText}' : インタフェース型のフィールドは、シリアライズ・同期できません（[SerializeField] / [UdonSynced] は付けられません）。Inspector で設定するなら UdonSharpBehaviour 型で受けて、キャストしてください", $"'{v.Identifier.ValueText}' : Fields of an interface type cannot be serialized or synced ([SerializeField] / [UdonSynced] cannot be used). To set it in the Inspector, receive it as an UdonSharpBehaviour and cast it"));
                    return base.VisitFieldDeclaration(node);
                }

                // 配列は object[] になり、public のままだと U# がシリアライズするフィールドとして扱い、初期値を空の配列にする
                // （C# では null。== null が false になる）。普通のクラス型・デリゲート型の配列と同じく、シリアライズさせない（#127・#277）
                var visited = (FieldDeclarationSyntax)base.VisitFieldDeclaration(node);
                return isArray ? SerializationFields.MakeNonSerialized(visited) : visited;
            }

            private static bool IsSerializationAttribute(INamedTypeSymbol attribute)
            {
                string name = attribute?.ToDisplayString();
                return name == "UnityEngine.SerializeField" || name == "UnityEngine.SerializeReference" || name == "UdonSharp.UdonSyncedAttribute";
            }

            // ---- 型参照の置換 -------------------------------------------------

            public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
            {
                if (_model.SymbolInfoOf(node).Symbol is INamedTypeSymbol t && AsTarget(t) != null)
                    return ReplaceType(node);
                return base.VisitIdentifierName(node);
            }

            public override SyntaxNode VisitQualifiedName(QualifiedNameSyntax node)
            {
                if (_model.SymbolInfoOf(node).Symbol is INamedTypeSymbol t && AsTarget(t) != null)
                    return ReplaceType(node);
                return base.VisitQualifiedName(node);
            }

            public override SyntaxNode VisitAliasQualifiedName(AliasQualifiedNameSyntax node)
            {
                // global::IFoo：右側だけを object にすると SimpleNameSyntax にならないので、全体を置き換える
                if (_model.SymbolInfoOf(node).Symbol is INamedTypeSymbol t && AsTarget(t) != null)
                    return ReplaceType(node);
                return base.VisitAliasQualifiedName(node);
            }

            private SyntaxNode ReplaceType(SyntaxNode node)
            {
                Changed = true;
                return SyntaxFactory.ParseTypeName(ErasedType).WithTriviaFrom(node);
            }

            // ---- is / as ------------------------------------------------------

            public override SyntaxNode VisitBinaryExpression(BinaryExpressionSyntax node)
            {
                if (node.IsKind(SyntaxKind.IsExpression) || node.IsKind(SyntaxKind.AsExpression))
                {
                    InterfaceInfo info = AsTarget(_model.GetTypeInfo(node.Right).Type);
                    if (info != null)
                    {
                        if (_states.Count == 0)
                        {
                            Error(node, Loc.T("is/as はクラス内でのみ対応しています", "is / as is only supported inside a class"));
                            return base.VisitBinaryExpression(node);
                        }

                        bool isIs = node.IsKind(SyntaxKind.IsExpression);
                        _states.Peek().IsHelpers.Add(info);
                        if (!isIs)
                            _states.Peek().AsHelpers.Add(info);

                        var left = (ExpressionSyntax)Visit(node.Left);
                        Changed = true;
                        // (object)(expr) にして、どんな静的型からでもヘルパーに渡せるようにする
                        var arg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"(object)({left.WithoutTrivia().ToFullString()})"));
                        return SyntaxFactory.InvocationExpression(SyntaxFactory.IdentifierName(isIs ? info.IsHelper : info.AsHelper),
                                SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(arg)))
                            .WithTriviaFrom(node);
                    }
                }

                return base.VisitBinaryExpression(node);
            }

            // ---- メソッド呼び出し ---------------------------------------------

            public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
            {
                if (IsNameOf(node))
                    return RewriteNameOf(node);

                if (!(_model.SymbolInfoOf(node).Symbol is IMethodSymbol method))
                    return base.VisitInvocationExpression(node);

                if (GetComponentTypeArgument(method) is ITypeSymbol component && AsTarget(component) != null)
                {
                    Error(node, GetComponentError(method, component));
                    return base.VisitInvocationExpression(node);
                }

                if (AsTarget(method.ContainingType) == null)
                    return base.VisitInvocationExpression(node);

                InterfaceInfo iface = AsTarget(method.ContainingType);
                MethodInfo info = iface.Methods.FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.Symbol, method.OriginalDefinition));

                if (info == null || !IsSupported(info.Symbol, node))
                    return base.VisitInvocationExpression(node);

                if (!(node.Expression is MemberAccessExpressionSyntax) || _states.Count == 0)
                {
                    Error(node, Loc.T($"'{method.Name}' : クラス内の x.Method(...) 形式以外のインタフェース呼び出しは未対応です（?. など）", $"'{method.Name}' : Interface calls other than the x.Method(...) form inside a class are not supported (?. and so on)"));
                    return base.VisitInvocationExpression(node);
                }

                var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node);
                var receiver = ((MemberAccessExpressionSyntax)visited.Expression).Expression.WithoutTrivia();

                _states.Peek().CallHelpers.Add(info);
                Changed = true;

                var args = new List<ArgumentSyntax> { SyntaxFactory.Argument(receiver) };
                args.AddRange(visited.ArgumentList.Arguments);

                return SyntaxFactory.InvocationExpression(
                        SyntaxFactory.IdentifierName(info.CallHelper),
                        SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(args)))
                    .WithTriviaFrom(node);
            }

            // ---- nameof --------------------------------------------------------

            private bool IsNameOf(ExpressionSyntax expr)
            {
                return expr is InvocationExpressionSyntax inv
                    && inv.Expression is IdentifierNameSyntax id
                    && id.Identifier.ValueText == "nameof"
                    && inv.ArgumentList.Arguments.Count == 1
                    && _model.GetConstantValue(inv).HasValue;   // 同名のユーザーメソッドではなく nameof 演算子
            }

            /// <summary>
            /// 対象インタフェースを含む nameof(...) は、元の結果の文字列リテラルにする
            /// （型の置き換えで nameof(UdonSharpBehaviour.M) になり壊れるのを防ぐ）。
            /// メソッド名は Udon 上でも元の名前なので、イベント名として渡してもそのまま届く。
            /// </summary>
            private SyntaxNode RewriteNameOf(InvocationExpressionSyntax node)
            {
                ExpressionSyntax target = node.ArgumentList.Arguments[0].Expression;
                bool referencesInterface = target.DescendantNodesAndSelf().OfType<NameSyntax>()
                    .Any(n => _model.SymbolInfoOf(n).Symbol is INamedTypeSymbol t && AsTarget(t) != null);
                if (!referencesInterface)
                    return base.VisitInvocationExpression(node);

                Changed = true;
                return StringLiteral((string)_model.GetConstantValue(node).Value).WithTriviaFrom(node);
            }

            private static LiteralExpressionSyntax StringLiteral(string text) =>
                SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(text));

            private bool IsSupported(IMethodSymbol m, SyntaxNode where)
            {
                if (m.IsGenericMethod)
                {
                    Error(where, Loc.T($"'{m.Name}' : ジェネリックメソッドは未対応です", $"'{m.Name}' : Generic methods are not supported"));
                    return false;
                }

                if (m.Parameters.Any(p => p.RefKind != RefKind.None || p.IsParams))
                {
                    Error(where, Loc.T($"'{m.Name}' : ref/out/in/params 引数は未対応です", $"'{m.Name}' : ref / out / in / params parameters are not supported"));
                    return false;
                }

                return true;
            }

            // ---- クラス ---------------------------------------------------------

            /// <summary>
            /// 基底の一覧から remove の型を外す。外すトークン（型・区切りの「,」・全部外すなら「:」）のトリビア（改行・プリプロセッサ指令など）は、
            /// 並びを変えずに次に残るトークンの前（なければ最後に残るトークンのうしろ）へ移す。行数を変えず、基底の一覧を #if で囲む形
            /// （`class C : UdonSharpBehaviour` の次の行から `#if UNITY_EDITOR` / `, IShape` / `#endif`）も壊さない（#273）
            /// </summary>
            private static ClassDeclarationSyntax WithoutBaseTypes(ClassDeclarationSyntax visited, List<BaseTypeSyntax> remove)
            {
                BaseListSyntax list = visited.BaseList;
                var keep = list.Types.Where(t => !remove.Contains(t)).ToList();
                var pending = new List<SyntaxTrivia>();
                SyntaxTriviaList Take(SyntaxTriviaList before)
                {
                    SyntaxTriviaList result = SyntaxFactory.TriviaList(pending).AddRange(before);
                    pending.Clear();
                    return result;
                }

                if (keep.Count == 0)
                {
                    // 「:」から全部外す。トリビアはクラス名のうしろへ
                    foreach (SyntaxToken t in list.DescendantTokens())
                    {
                        pending.AddRange(t.LeadingTrivia);
                        pending.AddRange(t.TrailingTrivia);
                    }
                    return visited.WithBaseList(null)
                        .WithIdentifier(visited.Identifier.WithTrailingTrivia(visited.Identifier.TrailingTrivia.AddRange(pending)));
                }

                // 残す型は、それぞれのトークンのトリビアの前に、それまでに外したトークンのトリビアを付ける。区切りは、残す型の間に新しく置く
                var newTypes = new List<SyntaxNodeOrToken>();
                foreach (SyntaxNodeOrToken item in list.Types.GetWithSeparators())
                {
                    if (item.IsNode && keep.Contains((BaseTypeSyntax)item.AsNode()))
                    {
                        SyntaxNode type = item.AsNode();
                        if (newTypes.Count > 0)
                            newTypes.Add(SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(SyntaxFactory.Space));
                        newTypes.Add(type.WithLeadingTrivia(Take(type.GetLeadingTrivia())));
                    }
                    else
                    {
                        foreach (SyntaxToken t in item.IsNode ? item.AsNode().DescendantTokens() : new[] { item.AsToken() })
                        {
                            pending.AddRange(t.LeadingTrivia);
                            pending.AddRange(t.TrailingTrivia);
                        }
                    }
                }
                if (pending.Count > 0)
                {
                    SyntaxNode last = newTypes[newTypes.Count - 1].AsNode();
                    newTypes[newTypes.Count - 1] = last.WithTrailingTrivia(last.GetTrailingTrivia().AddRange(pending));
                }
                return visited.WithBaseList(list.WithTypes(SyntaxFactory.SeparatedList<BaseTypeSyntax>(SyntaxFactory.NodeOrTokenList(newTypes))));
            }

            public override SyntaxNode VisitClassDeclaration(ClassDeclarationSyntax node)
            {
                var classSymbol = _model.GetDeclaredSymbol(node);
                var state = new ClassState();

                // 書き換えるのは UdonSharpBehaviour と汎用クラス（#49）の中身。汎用クラスはこの後の段で、
                // 書き換え後の中身が使う側にコピーされる。それ以外のクラス（UdonSharp と関係ないもの）には手を入れない
                bool plainClass = classSymbol != null && ClassLowering.IsPlainClass(classSymbol);
                bool rewriteMembers = classSymbol == null || IsUdonSharpBehaviour(classSymbol) || plainClass;

                _states.Push(state);
                _owners.Push(plainClass ? ClassLowering.TagOf(classSymbol) : null);
                var visited = rewriteMembers ? (ClassDeclarationSyntax)base.VisitClassDeclaration(node) : node;
                _owners.Pop();
                _states.Pop();

                if (classSymbol == null)
                    return visited;

                // 実装側：基底リストから対象インタフェースを外すだけ（名前の固定化はコンストラクタパッチ側）。
                // UdonSharpBehaviour と普通のクラス以外（MonoBehaviour など）は、インタフェースを実装していても手を入れない。
                // インタフェースの宣言も、そのクラスの中身も元のままなので C# として通り、Udon の呼び出しの振り分けにも入らない（#261）
                if (node.BaseList != null && rewriteMembers)
                {
                    var remove = new List<BaseTypeSyntax>();
                    for (int i = 0; i < node.BaseList.Types.Count; i++)
                    {
                        ITypeSymbol baseType = _model.GetTypeInfo(node.BaseList.Types[i].Type).Type;
                        if (AsTarget(baseType) != null)
                            remove.Add(visited.BaseList.Types[i]);
                    }

                    if (remove.Count > 0)
                    {
                        Changed = true;

                        visited = WithoutBaseTypes(visited, remove);
                    }
                }

                // 呼び出し側ヘルパー（同じシグネチャを持つ別インタフェースのメソッドは同名ヘルパーになるので重複除去）
                var members = new List<string>();
                var emitted = new HashSet<string>();
                foreach (MethodInfo m in state.CallHelpers)
                    if (emitted.Add(m.CallHelper))
                        members.Add(BuildCallHelper(m));
                foreach (InterfaceInfo i in state.IsHelpers)
                    members.Add(BuildIsHelper(i));
                foreach (InterfaceInfo i in state.AsHelpers)
                    members.Add($"private static {ErasedType} {i.AsHelper}(object __o) {{ return {i.IsHelper}(__o) ? __o : null; }}");

                // 生成メンバーは閉じ括弧 '}' と同じ行に置き、行番号を一切ずらさない
                if (members.Count > 0)
                    visited = GeneratedMembers.AppendOnClosingLine(visited, members);

                if (plainClass && visited != node)
                    RewrittenClasses.Add((ClassLowering.TagOf(classSymbol), node));
                return visited;
            }

            /// <summary>キーワードと同じ名前（@int など）は @ を付けて書く（#275）</summary>
            private static string Ident(string name) =>
                SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

            private string BuildCallHelper(MethodInfo m)
            {
                var ps = m.Symbol.Parameters;
                var sb = new StringBuilder();
                string ret = m.HasReturn ? TypeName(m.Symbol.ReturnType) : "void";

                sb.Append($"private static {ret} {m.CallHelper}({ErasedType} __t");
                for (int i = 0; i < ps.Length; i++)
                {
                    sb.Append($", {TypeName(ps[i].Type)} {Ident(ps[i].Name)}");
                    if (ps[i].DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax p && p.Default != null)
                        sb.Append(' ').Append(p.Default.WithoutTrivia().ToFullString());
                }

                sb.Append(") { ");

                // 汎用クラス（#50）：普通の C# で呼ぶ。この後の段で、そのクラスのメソッドのコピーの呼び出しになる
                string args = string.Join(", ", ps.Select(p => Ident(p.Name)));
                if (_classImpls.TryGetValue(m.HelperKey ?? m.Signature, out var classes) && UseSwitch(classes))
                {
                    // 実装クラスが多いとき（#65）：汎用クラスのインスタンスかを 1 回だけ確かめ、型番号（[1]）の switch で振り分ける。
                    // U# は case が 0〜256 の定数で 4 個以上の switch をジャンプテーブル（JUMP_INDIRECT）にするので、クラスの数によらない
                    sb.Append("if (__t != null && __t.GetType().Equals(typeof(object[]))) { object[] __a = (object[])__t; ");
                    sb.Append("if (__a.Length > 1 && __a[0] != null && __a[0].GetType().Equals(typeof(string))) { switch ((int)__a[1]) { ");
                    foreach (INamedTypeSymbol c in classes)
                    {
                        string name = c.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        string call = $"(({name})__t).{Ident(m.Symbol.Name)}({args})";
                        sb.Append($"case {_classNumbers[ClassLowering.TagOf(c)]}: ");
                        sb.Append(m.HasReturn ? $"return {call}; " : $"{call}; return; ");
                    }
                    sb.Append("} } } ");
                }
                else if (classes != null)
                {
                    foreach (INamedTypeSymbol c in classes)
                    {
                        string name = c.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        string call = $"(({name})__t).{Ident(m.Symbol.Name)}({args})";
                        sb.Append(m.HasReturn
                            ? $"if (__t is {name}) return {call}; "
                            : $"if (__t is {name}) {{ {call}; return; }} ");
                    }
                }

                // UdonSharpBehaviour：プログラム変数とイベントで呼ぶ
                sb.Append($"{UsbType} __u = ({UsbType})__t; ");
                for (int i = 0; i < ps.Length; i++)
                    sb.Append($"__u.SetProgramVariable(\"{m.ParamField(i)}\", {Ident(ps[i].Name)}); ");
                sb.Append($"__u.SendCustomEvent(\"{m.Export}\"); ");
                if (m.HasReturn)
                    sb.Append($"return ({ret})__u.GetProgramVariable(\"{m.RetField}\"); ");
                sb.Append('}');
                return sb.ToString();
            }

            /// <summary>
            /// 型番号の switch で振り分けるか（#65）。U# がジャンプテーブルにする条件（case が 4 個以上、0〜256）を満たすときだけ。
            /// 満たさなければ is を並べる形のまま（3 個以下なら比べる回数も少ない）
            /// </summary>
            private bool UseSwitch(List<INamedTypeSymbol> classes) =>
                classes.Count >= 4 && classes.All(c => _classNumbers.TryGetValue(ClassLowering.TagOf(c), out int n) && n <= 256);

            // 汎用クラス（#50）は is で見る（この後の段で、型タグを見る判定になる）。
            // UdonSharpBehaviour は、U# が is 演算子非対応のため GetType() で UdonBehaviour か確認し、
            // U# の型ID (__refl_typeid) を実装クラス一覧と照合
            private static string BuildIsHelper(InterfaceInfo i)
            {
                var sb = new StringBuilder();
                sb.Append($"private static bool {i.IsHelper}(object __o) {{ if (__o == null) return false; ");
                foreach (INamedTypeSymbol c in i.ImplClasses.OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal))
                    sb.Append($"if (__o is {c.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}) return true; ");
                if (i.ImplTypeIds.Count == 0)
                    return sb.Append("return false; }").ToString();

                string cond = string.Join(" || ", i.ImplTypeIds.Select(id => $"__id == {id}L"));
                sb.Append($"if (!__o.GetType().Equals(typeof(global::VRC.Udon.UdonBehaviour))) return false; object __v = (({UsbType})__o).GetProgramVariable(\"__refl_typeid\"); if (__v == null) return false; long __id = (long)__v; return {cond}; }}");
                return sb.ToString();
            }
        }
    }
}
