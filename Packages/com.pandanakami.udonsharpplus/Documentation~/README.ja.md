<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="images/logo-dark.svg">
    <img alt="UdonSharp Plus" src="images/logo.svg" height="72">
  </picture>
</p>

# UdonSharp Plus ドキュメント

[English](README.md) | 日本語

UdonSharp で書ける C# を増やすパッケージ、UdonSharp Plus の詳しい説明です。導入方法と概要は、[リポジトリの README](https://github.com/pandanakami/UdonSharpPlus/blob/main/README.ja.md) を見てください。

> **実験段階です。** UdonSharp の内部 API に依存しているため、SDK のバージョンが変わると動かなくなる可能性があります。動作対象は VRChat Worlds SDK 3.10.x です。使うことによって生じたいかなる損害についても、作者は一切の責任を負いません（[免責事項](https://github.com/pandanakami/UdonSharpPlus/blob/main/README.ja.md#免責事項)）。

## 機能

| 機能 | 内容 |
|---|---|
| [インタフェース](interface.ja.md) | UdonSharpBehaviour と普通のクラスで、ユーザー定義のインタフェースを実装・利用する |
| [普通のクラス](class.ja.md) | UdonSharpBehaviour 以外の普通のクラスを、UdonSharpBehaviour の中で使う |
| [ジェネリクス](generics.ja.md) | ジェネリッククラス・ジェネリックメソッドを宣言して使う |
| [List / Dictionary・ラムダ・LINQ](collections.ja.md) | `List<T>`・`Dictionary<TKey, TValue>`、それらのメソッドに渡すラムダ、LINQ |
| [匿名型](anonymous-types.ja.md) | `new { Name = "a", Score = 1 }`、`var` で受ける・メンバーを読む・LINQ の射影・`ToString`・`Equals` |
| [タプル](tuples.ja.md) | `(int, string)`、`(1, "a")`、`var (x, y) = ...`・入れ替え・`foreach` の分解・`==`・`ToString` |
| [演算子のオーバーロード](operators.ja.md) | `operator +`・`==`・`++` など、`implicit`／`explicit` の変換を、普通のクラスと UdonSharpBehaviour に宣言して使う |
| [コルーチン](coroutines.ja.md) | `IEnumerator` を返すメソッドの `yield return`（`null`・`WaitForSeconds`・`WaitUntil`・子のコルーチンなど）、`StartCoroutine`・`StopCoroutine`・`StopAllCoroutines` |
| [UniTask](unitask.ja.md) | `async UniTask` / `UniTaskVoid` / `async void`、`await UniTask.Delay`・`Yield`・`NextFrame`・`DelayFrame`・`WaitUntil`・`WaitWhile`、`await` で子の async を待つ・`Foo();` で並行して始める、`WhenAll`・`WhenAny`、`CancellationToken`（`CancelAfter` のタイムアウト・`SuppressCancellationThrow()`・`catch (OperationCanceledException)` も）。GPU の読み出し・画像の読み込み・`VRCTween` を `ToUniTask()` で、文字列の読み込み・同期を `this.LoadStringAsync()`・`this.RequestSerializationAsync()` で待つ。コルーチンに書き換えて動かします |
| [デリゲート・ローカル関数](delegates.ja.md) | 自分で宣言したデリゲートと `Action`・`Func`・`Predicate`・`Comparison` に、メソッド・ラムダ・匿名メソッド・ローカル関数を入れて呼ぶ。ローカル関数を使う |

それぞれのページに、対応している書き方と、未対応の書き方（コンパイルエラーになるもの）を書いています。

機能ごとの負荷の目安（`SendCustomEvent`・`GetProgramVariable`・`SetProgramVariable`・動的なメモリ確保を、操作 1 回で何個使うか）は、[負荷の目安](cost.ja.md)にあります。

## 全体に共通すること

- **書き換えはエディタの中だけ**：UdonSharp がコンパイルする前に、C# のソースを UdonSharp が扱える形に書き換えます。出力されるのは通常の Udon プログラムなので、VRChat のクライアント側には何も要りません。
- **エラーの位置**：書き換えで生成したコードの中で出たコンパイルエラーと実行時例外は、元のソースの位置に表示されます。必要に応じて、どのクラス・メンバーのコピーの中かの補足が付きます（[普通のクラス](class.ja.md)の「注意」）。
- **コンパイル時の注意**：コンパイルエラーにはならないが C# と動きが違うもの（LINQ の結果を変数に入れる、など）を使っていると、コンパイルのたびにコンソールに `USP001` などの ID 付きの Info のログを出します。Project Settings > Udon Sharp Plus で、注意ごとに出す・出さないを選べます（[コンパイル時の注意](notices.ja.md)）。
- **書き換え後のソース**：デバッグ用に、プロジェクトの `Library/UdonSharpPlus/` に、元のスクリプトと同じフォルダの形で出力されます（`Assets/Scripts/Enemy.cs` なら `Library/UdonSharpPlus/Assets/Scripts/Enemy.cs`）。思ったとおりに動かないときは、ここを見ると何に書き換わったか分かります。UdonSharp のコンパイルのたびに作り直すので、書き換えのなかったスクリプトは出ません（下の「変更分だけのコンパイル」のときは、書き換えたファイルだけを書き直します）。
- **変更分だけのコンパイル（試験的）**：Project Settings > Udon Sharp Plus の「変更分だけコンパイルする」がオンのとき、UdonSharp Plus の書き換えを、変えたファイルと、それに関係するファイルだけにします（ほかは前回の書き換えの結果を使います）。コンパイルのときの UdonSharp Plus での処理時間が、数分の 1 になります（どれだけ縮むかはプロジェクトによります）。既定はオンです。直したのに反映されない、身に覚えのないエラーが出る、など、正しくコンパイルされないときは、オフにしてください。
  - 前回の結果は `Library/UdonSharpPlusCache/` に置きます。
  - 次のときは、変更分だけにせず、全部を書き換えます（結果を確かにするため）。
    - アップロード時のビルド（VRChat SDK の Build & Upload・Build & Test）
    - Unity を起動して最初のコンパイル
    - 前回と前提が変わったとき：Unity・VRChat SDK・UdonSharp Plus の版、Scripting Define Symbols、参照する dll が変わった
    - ファイルを足した・消した、ファイルの中で型（クラス・構造体・インタフェースなど）を足した・消した
    - クラスの基底・実装するインタフェースを変えた、インタフェースの宣言（メソッドなど）を変えた
    - インタフェースのメソッドを、プロジェクトで初めて呼んだ（ほかのビヘイビアで呼んだことがあれば、変更分だけです）
    - インタフェースを実装するジェネリックのクラスを、プロジェクトで初めて使った・最後の使いをやめた、または型引数の種類が増えて、型番号の枠（4 つずつ）を超えた（インタフェースを実装しないジェネリックのクラスは、変更分だけです）
    - それまでプロジェクトになかった形の匿名型・タプル・ラムダなど、ほかのファイルとつながる生成したクラスやメソッドが、増えた・なくなった
    - 関係するファイルが多いとき（全体の 4 割を超える）。ファイル同士のつながりが多いプロジェクト（多くのファイルが同じクラス・インタフェース・生成したクラスを使う）では、こうなりやすく、全部を書き換えたときより少し時間がかかることがあります
    - 書き換えでエラーが出たとき
  - 全部か変更分だけかと、その理由は、Project Settings > Udon Sharp Plus の「コンパイルのたびに、全部か変更分だけかをコンソールに出す（この PC だけ）」をオンにすると、コンソールで見られます（メニューの Tools > UdonSharpPlus > Log Incremental Compile と同じ設定です。見たいかは人によるので、プロジェクトの設定には入れず、その PC の Unity に保存します）。
  - 前回の結果を使ったファイルで UdonSharp のエラーが出たときは、前回の結果が合わなくなったとみて、自動で全部をコンパイルし直します（直したファイルのエラーでは、やり直しません）。
  - 匿名型・タプルなどのために生成するクラスを置くファイルが、全部を書き換えたときと変わることがあります（動きは同じです）。
  - おかしいと思ったときは、メニューの Tools > UdonSharpPlus > Compile All (U# full compile) で、前回の結果を消して、全部をコンパイルし直せます。コンソールへのログは、上の Project Settings のチェックか、Tools > UdonSharpPlus > Log Incremental Compile で切り替えます。
- **対応していない SDK**：UdonSharp の内部 API が見つからないときは自動で無効になり、コンソールに `[UdonSharpPlus] この VRChat SDK（…）では UdonSharp の内部が変わっているため、無効にしました` のエラーが出ます。そのときは素の UdonSharp と同じ動きになるので、UdonSharp Plus を更新してください。SDK のバージョンが動作を確かめた範囲の外のときは、`[UdonSharpPlus] この VRChat SDK（…）は、動作を確かめた範囲（…）の外です` の警告が出ます（動きは変わりません）。
- **アセンブリ（asmdef）**：普通のクラス・インタフェース・ジェネリッククラスは、UdonSharp がコンパイルするアセンブリ（Assembly-CSharp か、U# Assembly Definition を付けた asmdef）に置いてください。その間なら、アセンブリをまたいで使えます。U# Assembly Definition のない asmdef に置くと書き換えの対象にならず、UdonSharp の「`Method is not exposed to Udon: 'new PlainHelper()'`」などのエラーになります（そこの `const` は使えます。enum・インタフェース・デリゲートの型は Udon にない型なので、UdonSharpBehaviour で変数・フィールド・引数の型や、定数でない値に使うと「`'ExtEnum' は、UdonSharp がコンパイルしないアセンブリ（U# Assembly Definition のない asmdef・プラグイン・パッケージ）の enum で、Udon にない型なので、…`」のエラーになります。enum の値は `(int)ExtEnum.B` のように、定数のまま int にすれば使えます。UdonSharpBehaviour から使わない型の中でなら、何を使ってもかまいません）
- **U# と関係のないコード**：UdonSharp は、Assembly-CSharp（と U# Assembly Definition を付けた asmdef）のスクリプトを、すべてコンパイルに入れます。そのうち、UdonSharpBehaviour でも、UdonSharpBehaviour から使う[普通のクラス](class.ja.md)でもない型は Udon にならないので、本パッケージは中身（メソッド・プロパティの本体と、フィールドの初期化子）を空にして UdonSharp に渡し、書き換えも検査もしません。対象は、MonoBehaviour・ScriptableObject・`#if UNITY_EDITOR` の中のエディタ用クラス（`Editor`・`EditorWindow` など）・struct・record・UdonSharpBehaviour から使わない普通のクラス（static クラスも）です。
  - これらの中では、UdonSharp では使えない C# の書き方（継承・`event`・`?.Invoke`・struct・タプルの要素への代入など）も使えます。UdonSharp でも使うインタフェース・普通のクラス・UdonSharpBehaviour も、普通の C# として使えます（インタフェースの変数に入れる、など）
  - これらの中の C# のエラーは、Unity のコンパイルで出ます（UdonSharp のコンパイルでは出ません）
  - 書き換え後のソース（`Library/UdonSharpPlus/`）では、これらの型の中身は `throw null` になっています
  - UdonSharp でも使うインタフェースを実装する普通のクラスも、UdonSharpBehaviour から（ほかのクラスを通してでも）使わなければ、ここに入ります。インスタンスを作るコードが Udon にないので、インタフェースの呼び出しの振り分けにも入れません
- **`__` で始まる名前**：本パッケージが書き換えで足すメンバー・クラス（`__cls_…`・`__if_…`・`__Tuple_…` など）は、どれも `__`（アンダースコア 2 つ）で始まります。UdonSharpBehaviour と、そこから使う普通のクラスでは、`__` で始まる名前を使わないでください（同じ名前があると、C# のエラーになることがあります）。名前の途中の `__` は使えます
- **プリプロセッサ指令（`#if` など）**：UdonSharp と同じシンボル（`COMPILER_UDONSHARP`、エディタでのコンパイルでは `UNITY_EDITOR` も）が定義された状態で読むので、`#if UNITY_EDITOR`・`#if !COMPILER_UDONSHARP` は UdonSharp と同じに使えます。普通のクラス・ジェネリッククラス・ラムダの中でも使えます（書き換えでは、有効な側のコードだけを使います）。`#region`・`#pragma` なども、どこに書いても使えます。
- **`[Conditional]`**：`[Conditional("DEBUG_LOG")]`（`System.Diagnostics.ConditionalAttribute`）を付けたメソッドの呼び出しは、C# と同じく、呼ぶ側でどのシンボルも定義されていなければ、引数の評価ごと消えます（UdonSharp は `[Conditional]` を見ず、呼び出しをそのまま残していたため、書き換えています）。
  - シンボルは、上の `#if` と同じもの（`COMPILER_UDONSHARP`・Scripting Define Symbols・asmdef の定義、エディタでのコンパイルでは `UNITY_EDITOR`・`DEBUG`・`UNITY_ASSERTIONS` も）と、そのファイルの `#define`・`#undef` です。アップロード時のビルドには `UNITY_EDITOR`・`DEBUG`・`UNITY_ASSERTIONS` がないので、`[Conditional("UNITY_EDITOR")]` のメソッドの呼び出しは、ClientSim では動き、アップロードしたワールドでは消えます
  - 自分で書いたメソッドだけでなく、Unity・.NET のメソッドも同じです。`Debug.Assert`（`UNITY_ASSERTIONS`）は、アップロードしたワールドでは引数ごと消えます（もともと Udon の `Debug.Assert` は何もしないので、変わるのは引数を評価しなくなることだけです）。`System.Diagnostics.Debug.WriteLine`（`DEBUG`）は、消えるときは Udon にないメソッドのエラーにならなくなります
  - `override` したメソッドは、元のメソッドに付いた `[Conditional]` で決まります（C# と同じ）。呼び出しの受け手（`GetLogger().Log()` の `GetLogger()`）・`a?.Log()` の `a` も一緒に消えます
- **`switch` 文のパターン**：`case "b" when n > 0:`・`case > 5:`・`case >= 0 and < 10:`・`case 1 or 2:`・`case not null:`・`case var x when x > 0:` が、C# と同じに動きます（UdonSharp はパターンのラベルを黙って読み飛ばし、条件を見ずに入ってしまうため、書き換えています）。数・文字・`bool`・文字列・enum の `switch` で使えます。ほかの型の `switch` のパターン、`switch` の式と違う型の型パターン（`case Bullet b:`）、プロパティ・位置のパターン（`case { Hp: 0 }:`）はコンパイルエラーです
- **`is` のパターンと `is`・`as`**：UdonSharp は、`is` のパターン（`x is null`・`x is not null`・`x is int i`・`n is > 0 and < 10` など）と、`is`・`as`（`c is Transform`・`o as string`）を扱えません。本パッケージは、[普通のクラス](class.ja.md)・[インタフェース](interface.ja.md)の型の `is`・`as` だけを書き換えます。それ以外は「`is のパターン（…）は、UdonSharp で未対応です。== null・!= null・比較の式（&&・||）で書いてください`」「`is は、普通のクラス・インタフェースの型にだけ使えます（UdonSharp は is・as に未対応です）…`」のエラーになります（UdonSharp のままだと、内部の例外や「`node type 'IsPatternExpression'`」のエラーになるため）。`switch` 文・`switch` 式のパターンは使えます
- **`switch` 式**：`var s = n switch { < 0 => "neg", 0 => "zero", var x when x > 100 => "big", _ => "pos" };` が使えます（UdonSharp 自体は対応していません）。パターンは `switch` 文と同じ範囲です。どの腕にも合わないときは、C# の例外の代わりに、エラーのログ（`[UdonSharpPlus] switch 式：どの腕にも合いませんでした`）を出して止まります。調べる式（`switch` の左）は 1 回だけ評価します。調べる式がメソッドの呼び出しなど（変数・引数・フィールド・定数でないもの）のときは、`return`・変数の宣言・代入の式全体か、`=>` のメソッド・プロパティの本体にだけ書けます（式の途中に書くとコンパイルエラーなので、変数に入れてから `switch` してください）
- **文言の言語**：本パッケージが出すエラー・警告・注意の文言と、書き換えたコードの中の実行時のログは、既定では英語です。Project Settings > Udon Sharp Plus の「Language / 言語」で日本語にできます（変えたあとのコンパイルから使います。実行時のログは、コンパイルしたときの言語になります）。このドキュメントに載せている文言の例は日本語のものです。

## 仕組み

[仕組み](how-it-works.ja.md)に、UdonSharp のどこにパッチを当てて、何に書き換えているかの概要を書いています。
