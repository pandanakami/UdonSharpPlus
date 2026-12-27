# 仕組み

[English](how-it-works.md) | 日本語

![仕組みの図](images/how-it-works.ja.svg)

図のオレンジが、本パッケージの部分です。

1. `CompilationContext.LoadSyntaxTreesAndCreateModules` にPostfixを当て、UdonSharp に渡す SyntaxTree を書き換えます。
   0. `switch` 文のパターン：UdonSharp は `switch` 文のラベルのうち `case 定数:` と `default:` しか見ず、パターンのラベル（`case "b" when n > 0:`・`case > 5:`・`case 1 or 2:`・`case var x:` など）を黙って読み飛ばします。そうした `switch` 文は、どの `case` に入るかを書いた順に `if` で調べて番号にし、番号の `switch` にします（中身はそのまま残るので、`break`・`continue` の意味は変わりません）。`switch` 式（UdonSharp は未対応）は、三項演算子の並びにします（調べる式が変数・定数でなければ、文の前で一時変数に入れます。どの腕にも合わないときは、エラーのログを出して止まるメソッドを呼びます）。ほかの変換より前に動きます。
   1. ジェネリクス：使われる型引数ごとに、ジェネリッククラス・メソッドのコピーを作り、使う側をコピーの名前にします。後の変換はジェネリクスのないコードとして扱います。
   2. 匿名型：`new { ... }` を、メンバーの並びごとに作る普通のクラスの `new` にします（`ToString`・`Equals` などは、そのクラスのメソッドの呼び出しにします）。ジェネリクスの前と、ジェネリクスのコピーのあとの 2 回動きます。あとは普通のクラスとして扱われます。
   3. タプル：タプルを、要素の型の並びごとに作る普通のクラスにします（`(1, "a")` は `new`、分解は同じ行に並べた代入の文）。ジェネリクスのコピーのあとに動きます
   4. 演算子のオーバーロード：演算子・変換の宣言を、名前の付いた普通の static メソッド（`op_Addition__Vec__Vec` など）にし、使う側の式（`a + b`、暗黙の変換、`a += b`、`++a`）を、そのメソッドの呼び出しにします。ジェネリクスのコピー・タプルのあとに動きます
   5. デリゲート（自分で宣言したもの）：デリゲート型を `object[]`（呼ぶ相手の UdonSharpBehaviour・ラッパーメソッドの名前・予備）に置き換えます。`d = F;` は、作る側の UdonSharpBehaviour に `F` を呼ぶだけの引数なしの public メソッド（ラッパーメソッド）を足して、その名前を入れる形にします。`d(x)` は、デリゲートの宣言の隣に置く static クラスのメソッドの呼び出しにし、その中で引数を `SetProgramVariable`、ラッパーメソッドを `SendCustomEvent`、戻り値を `GetProgramVariable` します（引数・戻り値の変数の名前は、デリゲート型ごとに決まった名前にします）。呼び出しのメソッドには `[RecursiveMethod]` を付け、`SendCustomEvent` の前後で途中の値を UdonSharp にスタックへ積んで戻してもらいます（呼ばれた先から同じデリゲート型をまた呼んでも壊れないように）。生成するコードは普通のクラス・インタフェースの型のまま書き、後の変換に書き換えてもらいます。
   6. インタフェース：インタフェース型を `object` に置き換えます。呼び出しは、普通のクラスならそのクラスのメソッドの呼び出し（実装クラスが 4 個以上なら型番号の `switch`）に、UdonSharpBehaviour なら `SetProgramVariable`／`SendCustomEvent`／`GetProgramVariable` 経由に振り分けます。`is`／`as` は型名と型IDで判定する形にします。
   7. 普通のクラス：インスタンスを `object[]` にし、コンストラクタ・メソッドのコピーを、使う UdonSharpBehaviour に生成します。
   8. List / Dictionary：`DataList` / `DataDictionary` に置き換え、要素の出し入れを `DataToken` との変換にします。`foreach` は添字で回すループにします。ラムダを受け取るメソッドは、ループとラムダの本体を入れたメソッドを生成し、その呼び出しにします。キャプチャしたローカル変数・引数は、読むだけなら値で、書き込むなら `ref` で渡します（書き込むかどうかは Roslyn のデータフロー解析で判定します）。LINQ は、つないだ呼び出しを 1 つのループの生成メソッドにまとめます。
   9. UniTask の async / await（タプルの段より前に動きます）：UdonSharpBehaviour の `async UniTask` / `UniTaskVoid` / `async void` / `async UniTask<T>` のメソッドを、`IEnumerator` を返すコルーチンにふつうの C# で書き換えます（`await UniTask.Delay(500)` → `yield return new WaitForSeconds(0.5f)`、`await Foo()` → `yield return Foo()`、`Foo();` → `StartCoroutine(Foo())`。`Start`・`override` のイベントは、同じ名前の `void` のメソッドがコルーチンを始めます）。UniTask のアセンブリには依存せず、型の名前で見分けるので、UniTask を使わないスクリプトは何も変わりません。このあとの、コルーチンの段が動かします。
   10. コルーチン：`IEnumerator` を返すメソッドを、再開する位置で分けた状態機械のメソッドにし、待つ処理を遅れのイベント（`SendCustomEventDelayedFrames`・`SendCustomEventDelayedSeconds`）にします。`Coroutine`・`IEnumerator` の値は、開始ごとの状態（`object[]`）の番号（`int`）になります。`WaitUntil`・`WaitWhile` のラムダは、デリゲートの段より前に、条件を調べるふつうのループにしておきます（[コルーチン](coroutines.ja.md)の「仕組み」）。
   11. 生成したメソッドは、使う UdonSharpBehaviour ごとに同じ名前で作ります。基底と派生の両方に同じ名前のものができると、UdonSharp が「基底のメソッドを隠している」とみなしてエラーにするので、最後に派生の側の名前を変えます（`__if_GetWidth__call__Game_Derived` など、クラスの完全名を付けます）。partial のクラスの 2 つのファイルの両方に同じ名前のものができたときも、2 つ目のファイルの側の名前を変えます（`__p2` を付けます）。
2. `CompilationContext.MethodExportLayout` のコンストラクタにPrefixを当て、インタフェース実装メソッドの Udon 上の名前を、どの実装クラスでも揃うものにします（メソッドは元の名前、引数は `Damage__int__string__p0`、戻り値は `Damage__int__string__ret`）。
3. `CompilationContext.AddDiagnostic` と `AssemblyDebugInfo`（実行時例外の位置を引くデバッグ情報）にパッチを当て、普通のクラスのコピーの中の位置を、元のクラスのソースの位置に戻します。`switch` の書き換えで 1 か所にまとめた条件・どの腕にも合わないときの処理も、元のラベル・`switch` 式の位置に戻します。
4. `Serializer.Create`（エディタ上の C# のコンポーネントと Udon の変数の間で値を写す方法を決める処理）にPrefixを当て、型を書き換えたフィールド（List・Dictionary・普通のクラス・インタフェース・デリゲート・タプルと、それらの配列）は写さないようにします。C# 側と Udon 側で型が違うため、そのままだと Play モードに入るたびに `not compatible with serializer` のエラーが出ます。
5. `UdonSharpUpgrader.UpgradeScripts`（UdonSharp の自動アップグレード。プログラムアセットを新しく作ったときなどに、フィールドに `[OdinSerialize]` を足してスクリプトのファイルに書き戻す処理）にパッチを当て、その中でのソースの読み込みでは 1 の書き換えをしないようにします。書き換えると、書き換え後のコードがユーザーのスクリプトに書き込まれてしまうためです。アップグレードの最後に走る UdonSharp のコンパイルでは、普通に書き換えます。
   また、アップグレードが `[OdinSerialize]` を足すフィールドから、本パッケージが書き換える型（普通のクラス・インタフェース・デリゲートと、その配列）のフィールドを外します（`SerializationUpdateSyntaxRewriter.VisitFieldDeclaration` にPrefix）。書き換えた後はシリアライズしない型で、`[OdinSerialize]` があると UdonSharp がシリアライズするフィールドとみなし、`null` でなく空の配列で始めてしまうためです。すでに付いているものは、1 の書き換えで外します。
   書き換えないので、アップグレードには UdonSharp の知らない書き方（ジェネリッククラスの `T` 型のフィールドなど）が見えます。アップグレードの間は `TypeSymbol.TryGetSystemType` にもパッチを当て、そうした型は「型が分からない」として飛ばすようにしています（そのままだと例外になり、アップグレードが毎フレームやり直されてエディタが使えなくなるため）。それでもアップグレードが例外で止まったときは、毎フレームやり直さないよう、アップグレードの印を消します。

書き換え後のソースは、デバッグ用に `Library/UdonSharpPlus/` に、元のスクリプトと同じフォルダの形で出力されます（コンパイルのたびに作り直します）。

## コンパイルにかかる時間

U# のコンパイルのたびに、UdonSharp がコンパイルする前に上の書き換えを行うので、そのぶん時間が増えます。
書き換えにかかる時間は、UdonSharp 自体のコンパイルの時間の 約 1.5 倍です（U# のコンパイル全体では、UdonSharp だけのときの 約 2.5 倍）。
秒数はスクリプトの量と、使っている機能で変わります。書き換えの各段は、その段の対象を含まないファイルをほとんど見ないので、使う機能が少ないほど短くなります。

測った環境（0.1.6）：約 1 万行・約 90 ファイルのテスト用のプロジェクト（本パッケージのほぼすべての機能を使うもの）で、書き換えが 約 32 秒、UdonSharp が 約 21 秒、U# のコンパイル全体が 約 53 秒（3 回の平均。測るたびに 1 割ほど揺れます）。

UniTask の `async` / `await` の書き換え（[UniTask](unitask.ja.md)）は、同じ環境（0.1.7 の開発版）で、2 回の測定で 1.1 秒（書き換え全体 約 33 秒・U# のコンパイル全体 約 52〜53 秒の、約 3%）でした。`async` と `UniTask` の文字がないプロジェクトでは、この段は動かないので、ほぼ 0 秒です（ミリ秒未満）。
