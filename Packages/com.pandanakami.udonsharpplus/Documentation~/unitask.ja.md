# UniTask の async / await（実験的）

[English](unitask.md) | 日本語

UdonSharpBehaviour で、UniTask の `async` / `await` が書けます（UdonSharp 自体は対応していません）。書き換えでは、`async` のメソッドを[コルーチン](coroutines.ja.md)にするので、待つ処理・止まる条件・動くフレームは、コルーチンと同じです。

UniTask（Cysharp、MIT License）は VRChat SDK に同梱されているので、別にインストールする必要はありません。このパッケージには UniTask は含まれていません。`Assets` の中のスクリプトは、そのまま `using Cysharp.Threading.Tasks;` が使えます。自分で asmdef を作っている場合は、その asmdef の参照に `UniTask` を足してください（[`ToUniTask()`](#udon-の非同期の機能を待つtounitask) を使うなら `UdonSharpPlus.Runtime` も）。

```csharp
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;

public class Door : UdonSharpBehaviour
{
    public Transform panel;

    public override async void Interact()
    {
        await Open(2f);
        await UniTask.Delay(5000);      // 5 秒
        await Close();
    }

    private async UniTask Open(float seconds)
    {
        await UniTask.WaitUntil(() => !_locked);
        for (float t = 0f; t < seconds; t += Time.deltaTime)
        {
            panel.localPosition = Vector3.up * (t / seconds);
            await UniTask.NextFrame();
        }
    }

    private async UniTask Close() { /* ... */ await UniTask.Yield(); }

    private bool _locked;
}
```

## 使えるもの

UniTask は、VRChat SDK に同梱されています（`com.vrchat.base` の `Plugins/UniTask`。2.5.x）。書き換えは、型の名前（`Cysharp.Threading.Tasks.UniTask` など）で見分けます。`ToUniTask()` の宣言を置くアセンブリ（`UdonSharpPlus.Runtime`）だけが UniTask を参照しますが、UniTask は VRChat SDK に入っているので、別に入れるものはありません。UniTask を使わないスクリプトは、何も変わりません。

- **書ける場所**：UdonSharpBehaviour の、`async UniTask`・`async UniTaskVoid`・`async void`・値を返す `async UniTask<T>` のインスタンスメソッド。`virtual`／`override`・引数のあるメソッドも使えます。`{ }` の本体で書いてください（`=>` の式の本体は未対応です）
- **イベント**：`Start`・`Update`・`OnEnable` などの Unity のメッセージや、`override` したイベント（`Interact`・`OnPlayerJoined` など）も `async` にできます。Udon が名前で呼ぶので、同じ名前の `void` のメソッドが、コルーチンを始めます。`public` の `async void`・`UniTaskVoid` のメソッドも同じで、UI の `Button`・`SendCustomEvent("名前")`・`SendCustomNetworkEvent`・`SendCustomEventDelayedSeconds("名前", 秒)` で名前を指定して呼べます（`UniTask` を返すメソッドは、`await` されるので、名前では呼べません。`async void` のメソッドを 1 つ書いて、その中で呼んでください）
- **`await` の書き方**（文として書きます）：

  | 書き方 | 待ち方 |
  |---|---|
  | `await UniTask.Yield();`・`await UniTask.NextFrame();` | 次のフレーム |
  | `await UniTask.Delay(ms);`・`await UniTask.Delay(TimeSpan.FromSeconds(x));` | 指定の時間（`Time.time`）。`TimeSpan` は、`FromSeconds`・`FromMilliseconds`・`FromMinutes` の形だけ |
  | `await UniTask.Delay(ms, ignoreTimeScale: true);`・`DelayType.UnscaledDeltaTime`／`Realtime` | `Time.timeScale` に左右されない時間（`Time.realtimeSinceStartup`） |
  | `await UniTask.DelayFrame(n);` | `n` フレーム（`0` は `Yield` と同じで 1 フレーム） |
  | `await UniTask.WaitUntil(() => 条件);`・`WaitWhile` | 条件が成り立つ（外れる）まで。条件は、式のラムダかメソッドの名前 |
  | `await Foo();`（`Foo` も async） | 子の `Foo` が終わるまで。終わると、同じフレームのうちに再開します |
  | `await X.ToUniTask();`（`X` は Udon の非同期の機能。下の節） | `X` の完了のイベントが届くまで |
  | `await h.ToUniTask();`（`h` は `VRCTweenHandle`。下の節） | tween が終わる（完了・`Kill`）まで |
  | `var r = await this.LoadStringAsync(url);`（文字列の読み込み。下の節） | 読み込みが終わる（成功・失敗）まで |
  | `var r = await this.RequestSerializationAsync();`（同期。下の節） | 同期が終わる（`OnPostSerialization`）まで |

- **待たずに呼ぶ**：`Foo();`・`Foo().Forget();`・`_ = Foo();`（警告を消す書き方。並行して動きます。最初の `await` までは、呼んだ場所で動きます）
- **値を返す async**（`UniTask<T>`）：`async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; }` を、次の形で受け取れます。`T` は、数・文字列・クラスなど、ふつうの値です
  - `var x = await Add(1, 2);`・`int x = await Add(1, 2);`
  - `x = await Add(1, 2);`（左は、変数・フィールド・要素）
  - `return await Add(1, 2);`（値を返す async の中）
  - 値を使わない `await Add(1, 2);`・`Add(1, 2);`・`Add(1, 2).Forget();`・`_ = Add(1, 2);`・`_ = await Add(1, 2);`（値を捨てて待つ）
  - 式の途中の `await`（`n = 1 + await Add(1, 2);`・`if (await Check())`）は、前のものの評価の順番が変わるので、未対応です。`var` に受けてから使ってください
- **`UniTask.WhenAll`**（`async` メソッドの呼び出し・変数・`X.ToUniTask()`・`UniTask.Delay` などの待ちを並べる形）：全部を始めて、全部が終わるまで待ちます。値を返すものは、`var (a, b) = await UniTask.WhenAll(A(), B());`（タプル）で受け取れます（`UniTask` の本物と同じ。引数が 2〜15 個のとき）。値を返すものと返さないものを混ぜると、値を返さない `WhenAll` になります（`UniTask` の本物と同じ）
- **`UniTask.WhenAny`**（`async` メソッドの呼び出し・変数・`X.ToUniTask()`・`UniTask.Delay` などの待ちを並べる形）：全部を始めて、どれかが終わるまで待ちます（残りは動き続けます）。`int i = await UniTask.WhenAny(A(), B());` は終わったものの番号、値を返すものは、`UniTask` の本物と同じ形で受け取れます：`var (i, r1, r2) = await UniTask.WhenAny(A(), B());`（2〜15 個。`i` は終わったものの番号、`r1`・`r2` は、それぞれの値。終わったもの以外は、既定の値）
- **`WhenAll`・`WhenAny` に並べる待ち**：`UniTask.Delay(...)`・`DelayFrame(n)`・`NextFrame()`・`WaitUntil(...)`・`WaitWhile(...)`（`CancellationToken` も渡せます）を、async メソッドで包まずに、そのまま並べられます。`await UniTask.WhenAll(A(), B(), UniTask.DelayFrame(1));`（全部が終わり、少なくとも 1 フレームたつまで）・`int i = await UniTask.WhenAny(Load(), UniTask.Delay(3000));`（3 秒のタイムアウト）
  - 動きは、文の `await` と同じです。どれも少なくとも 1 フレーム待ち、`WaitUntil` は、待ち始めに条件が成り立っていても次のフレームに終わります。フレーム数・時間の引数は、並べた順に、待ち始めに 1 回だけ計算します
  - `WaitUntil`・`WaitWhile` の条件は、文の `await` のトークンつきと同じく、式のラムダ（`() => 条件`）かメソッドの名前で書きます。条件は毎フレーム見るので、1 フレームだけ成り立った条件も見逃しません
  - `UniTask.Yield()`（引数なし）は、`UniTask` ではなく `YieldAwaitable` を返すので、本物の C# でも `WhenAll`・`WhenAny` に並べられません。`UniTask.NextFrame()` を使ってください（`Yield(token)` は並べられます）
- **変数・フィールドに入れた `UniTask`**：`UniTask t = Foo();`・`var t = Foo();`・`_t = Foo();`（フィールドは `UniTask _t;` と宣言）で、その場で始めて、あとで `await t;`・`var x = await t;`（`UniTask<T>`）・`UniTask.WhenAll(t1, t2)`・`UniTask.WhenAny(t1, t2)` に渡せます。`t.Forget();` も書けます。変数に入れられるのは、`async` メソッドの呼び出しと、下の待ちです（`ToUniTask()` などは下の「Udon の非同期の機能を待つ」）。同じ `UniTask` を 2 回 `await` する書き方は、できません
  - `UniTask.Delay(...)`・`DelayFrame(n)`・`NextFrame()`・`Yield(token)`・`WaitUntil(...)`・`WaitWhile(...)` も入れられます：`var t = UniTask.Delay(1000); await A(); await t;`・`_t = UniTask.WaitUntil(() => _ready);`。入れたときに待ち始めるので、`Delay` の時間・`DelayFrame` のフレーム数は入れたときから数え、`WaitUntil`・`WaitWhile` は入れたときから毎フレーム条件を見ます（`await` する前に 1 フレームだけ成り立った条件も見逃しません。本物の UniTask と同じ）。`CancellationToken` も渡せます。中では、待ちだけをする `async` メソッド（`__uw_` で始まる名前）を作って呼んでいます
- **`return;`**、`if`・ループ・`switch`・`foreach` の中の `await`、`await` をまたぐローカル変数（[コルーチン](coroutines.ja.md)と同じ）

## CancellationToken

`CancellationTokenSource.Cancel()` で、トークンつきの待ちを止められます。使えるのは、次のものだけです。

- `new CancellationTokenSource()`・`cts.Token`・`cts.Cancel()`・`cts.IsCancellationRequested`・`cts.Dispose()`（何もしません）
- **タイムアウト**：`cts.CancelAfter(ミリ秒)`・`cts.CancelAfter(TimeSpan)`・`new CancellationTokenSource(ミリ秒)`・`new CancellationTokenSource(TimeSpan)`。時間が過ぎると、`Cancel()` したのと同じになります。時間は、本物と同じく実時間（`Time.timeScale` に左右されません）です。`CancelAfter` をもう一度呼ぶと、あとの時間で上書きします（もう止まったものは、そのまま）。`-1`（`Timeout.Infinite`）は期限なしです。`TimeSpan` は、`Delay` と同じく `TimeSpan.FromSeconds(x)`・`FromMilliseconds(x)`・`FromMinutes(x)` の形で書いてください
- `CancellationTokenSource.CreateLinkedTokenSource(token1, token2, …)`：つないだトークンのどれかが止まると（`Cancel()`・`CancelAfter` の時間切れ）、作ったものも止まります。作ったものの `Cancel()`・`CancelAfter` は、つないだトークンに伝わりません（本物と同じ）。親の親も見ます。引数で受け取ったトークンにタイムアウトを足す書き方（`var cts = CancellationTokenSource.CreateLinkedTokenSource(token); cts.CancelAfter(5000);`）も書けます。止まらないトークン（下の `destroyCancellationToken` など）は、つないでも何もしません
  - つないだトークンは、止まったかを見るたびに、つないだものの状態も見ます（つないだ数に比例して重くなります）。`Dispose()` は今までどおり何もしません（つないだものは、使わなくなると一緒に消えます）
- `CancellationToken` の値：`private` のフィールド（`public`・`[SerializeField]`・`[UdonSynced]` はエラー）・ローカル変数・`async` メソッドの引数（`CancellationToken token = default` も）。`List`・配列・タプルに入れる書き方はエラーです。`token.IsCancellationRequested`・`token.ThrowIfCancellationRequested()`（`async` メソッドの中）
- トークンを渡せる待ち：`UniTask.Delay`・`Yield`・`NextFrame`・`DelayFrame`・`WaitUntil`・`WaitWhile`（`cancellationToken: token`、または位置引数）と、`X.ToUniTask(token)`・`this.LoadStringAsync(url, token)`・`this.RequestSerializationAsync(token)`（下の「Udon の非同期の機能を待つ」。トークンを渡すと、完了のイベントではなく、終わったか・止まったかを毎フレーム見る待ちになります。トークンがもう止まっていたら、読み込み・同期を頼みません）
- `destroyCancellationToken`・`GetCancellationTokenOnDestroy()`：止まらないトークンとして扱います（`GameObject` を破棄すると、Udon がコルーチンを全部止めるため）。`default`・`CancellationToken.None` も同じです。そのまま渡してください（変数に入れて渡しても止まりませんが、毎フレーム見る待ちになります）

```csharp
private CancellationTokenSource _cts = new CancellationTokenSource();

public override void Interact()
{
    _cts.Cancel();                                  // 動いている Run を止める
    _cts = new CancellationTokenSource();
    Run(_cts.Token);
}

private async UniTask Run(CancellationToken token)
{
    await UniTask.Delay(5000, cancellationToken: token);   // キャンセルされたら、ここで止まる
    await Step(token);                                      // Step の中でキャンセルされたら、Run も止まる
    // ここから先は、キャンセルされなかったときだけ動く
}

private async UniTask Step(CancellationToken token) { await UniTask.Yield(token); }
```

キャンセルされた待ちは、そこで止まり、続きは動きません（例外は出ません）。その待ちを `await` している `async` メソッドも止まります（止まったかを受け取るには、下の `SuppressCancellationThrow()` か `try` / `catch`）。止まるのは、`Cancel()` の次のフレームです（`CancelAfter` は、時間が過ぎた次のフレーム）。
上の一覧にないもの（`Register`・`CancelAsync` など）は、コンパイルエラーです。

破棄とタイムアウトを組み合わせる例（完了が届かないかもしれない読み込みを、10 秒であきらめる）：

```csharp
public VRCUrl url;
public string text;

private async UniTask LoadWithTimeout()
{
    var cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
    cts.CancelAfter(TimeSpan.FromSeconds(10));
    var d = await this.LoadStringAsync(url, cts.Token);   // 10 秒で終わらなければ、ここで止まる
    text = d.Result;
}
```

### キャンセルされたかを受け取る（SuppressCancellationThrow）

止まった待ちは、続きが動かないので、呼んだ側は、終わったのか止まったのかを見分けられません。`await` する待ちに `.SuppressCancellationThrow()` を付けると、止まっても続きが動き、止まったかを値で受け取れます（UniTask と同じ書き方です。本物の UniTask では `OperationCanceledException` を投げないようにするものです）。

```csharp
private async UniTask LoadWithTimeout()
{
    var cts = new CancellationTokenSource();
    cts.CancelAfter(10000);
    var (canceled, d) = await this.LoadStringAsync(url, cts.Token).SuppressCancellationThrow();
    if (canceled)
        Debug.Log("timeout");
    else
        text = d.Result;
}
```

- **値**：値を返さない待ち（`UniTask.Delay` など・VRCTween の `ToUniTask()`・値を返さない async メソッド）は `bool`（止まったら `true`）。値を返すもの（`LoadStringAsync`・GPU の読み出しの `ToUniTask()`・`UniTask<T>` の async メソッドなど）は `(bool IsCanceled, T Result)` で、止まったときの `Result` は既定の値（`null`・`0` など）です。`var (canceled, d) = ...`・`var r = ...; r.IsCanceled; r.Result` のどちらでも受け取れます
- **付けられるもの**：トークンを渡せる待ち（`UniTask.Delay`・`Yield`・`NextFrame`・`DelayFrame`・`WaitUntil`・`WaitWhile`・`X.ToUniTask(token)`・`this.LoadStringAsync(url, token)`・`this.RequestSerializationAsync(token)`）と、async メソッドの呼び出し（`await Foo(token).SuppressCancellationThrow()`）。async メソッドの中のどこで止まっても（孫の中でも）、その子は止まり、受け止めた親は `true` を受け取って続きます
- 文の `await` の形（`bool c = await ...;`・`c = await ...;`・`var (c, r) = await ...;`・`await ...;`）だけで書けます。`UniTask` の変数・フィールドと、`WhenAll`・`WhenAny` に付ける書き方は、まだ未対応です（コンパイルエラー）
- 受け止めるのは、その `await` 1 回だけです。そのあとの、付けていない待ちが止まると、今までどおり続きは動きません

### キャンセルを catch で受け止める（try / catch）

async メソッドの中では、C# と同じく、`try { } catch (OperationCanceledException) { }` でキャンセルを受け止められます。`try` の中の待ちが止まると、その場で `catch` に移り、`catch` のあとの続きが動きます。

```csharp
private async UniTask LoadWithTimeout()
{
    var cts = new CancellationTokenSource();
    cts.CancelAfter(10000);
    try
    {
        var d = await this.LoadStringAsync(url, cts.Token);
        text = d.Result;
    }
    catch (OperationCanceledException)
    {
        Debug.Log("timeout");
    }
}
```

- **受け止めるもの**：`try` の中の、トークンを渡した待ち・async メソッドの呼び出し（その中のどこで、孫の中で止まっても）・`token.ThrowIfCancellationRequested()`。入れ子のループの奥で止まっても、ループを抜けて `catch` に移ります
- `catch` の中の `throw;` は、外の `try` の `catch` に移ります。外に `try` がなければ、ほかのキャンセルと同じく、そこで止まります（その async メソッドを `await` している親にも伝わり、親の `try` で受け止められます）
- `catch` の中でも `await` できます
- 書けるのは `catch (OperationCanceledException)` 1 つだけです。Udon には例外がなく、起きるのはキャンセルだけなので、`catch (Exception)`・型のない `catch`・ほかの例外の型・`when`・`finally` はコンパイルエラーです。`catch (OperationCanceledException e)` の `e` も、使うとコンパイルエラーです（例外のオブジェクトは作れません）
- async でないメソッドの中の `try` / `catch` は使えません（そこではキャンセルが起きません）
- `try` の中で、`UniTask` の変数・`WhenAll`・`WhenAny` を `await` するのは、まだ未対応です（コンパイルエラー）

## Udon の非同期の機能を待つ（ToUniTask）

完了がイベントで届く Udon の機能は、戻り値に `ToUniTask()` を付けて `await` できます。完了のイベントが届くと、そのフレームのうちに続きが動きます。値は、待ったものそのもの（同じ要求）です。

| 書き方 | 完了のイベント | 値 |
|---|---|---|
| `await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();` | `OnAsyncGpuReadbackComplete` | `VRCAsyncGPUReadbackRequest`（失敗は `hasError` で分かります。例外にはなりません） |
| `await loader.DownloadImage(url, material, this, textureInfo).ToUniTask();` | `OnImageLoadSuccess`・`OnImageLoadError` | `IVRCImageDownload`（成功は `State == VRCImageDownloadState.Complete`、失敗は `Error`・`ErrorMessage` で分かります。例外にはなりません） |

```csharp
public Texture source;

private async UniTask<Color32> ReadFirstPixel()
{
    var request = await VRCAsyncGPUReadback.Request(source, 0, this).ToUniTask();
    var pixels = new Color32[request.width * request.height];
    if (request.hasError || !request.TryGetData(pixels, 0))
        return default;
    return pixels[0];
}
```

- **完了の知らせを受けるビヘイビアには、`this` を渡してください。** ほかのビヘイビアに知らせると、完了のイベントがそちらに届くので、この `await` は再開しません（その場で呼んだ `Request(..., other)`・`DownloadImage(url, material, other, textureInfo)` は、エラーにします。変数に入れたものは確かめられません）。`ToUniTask()` を付けない今までの書き方は、これまでどおり、ほかのビヘイビアに知らせてかまいません
- 画像の読み込み（`VRCImageDownloader`）は、成功と失敗のどちらのイベントでも再開します。待っている途中で `Dispose()` した読み込みは、次のフレームに届く失敗のイベントで再開します。読み込みは VRChat の決まりで順番待ちがある（実機でも ClientSim でも、前の読み込みを始めてから 5 秒ごとに 1 つ。頼んだ順とは限りません）ので、完了までかなりかかることがあります。ローダー（`VRCImageDownloader`）をいつ `Dispose()` するか（読み込んだテクスチャも消えます）は、これまでどおり使う側で決めてください
- 画像の読み込みの `ToUniTask(token)` のトークンが止まると、待ちが止まるだけでなく、まだ読み込み中なら、その読み込み（`IVRCImageDownload`）を `Dispose()` して、読み込みもやめます（UniTask の `UnityWebRequest` の待ちが、キャンセルで `Abort()` するのと同じ）。待ち始めにトークンがもう止まっていたときも、`DownloadImage` で頼んだ直後に `Dispose()` します。`WhenAll`・`WhenAny` では、トークンが止まった子の読み込みを全部 `Dispose()` し、トークンを渡していない子は止めません
  - **`Dispose()` した読み込みも、次のフレームに、自分で書いた `OnImageLoadError` に届きます**（`result.State` が `VRCImageDownloadState.Unloaded`）。本当の失敗と分けたいときは、`State` を見てください。テクスチャはマテリアルに入りません
  - 順番待ちのまま `Dispose()` した読み込みは、順番から外れ、ほかの読み込みが早く始まります。もう始まった読み込みは、`Dispose()` しても 5 秒の決まりに数えられたままで、次の読み込みは早くなりません（実機で確かめました）
- 自分で完了のイベント（`OnAsyncGpuReadbackComplete` など）を書いていても使えます。そのイベントの先頭で、待っているものが再開し、そのあとで自分の処理が動きます。書いていなければ、イベントを足します
- もう終わったもの（変数に入れて、あとで `await` する形）は、待たずに続きます。`null` も待たずに続きます
- 書けるのは、文の `await`（`await X.ToUniTask();`・`var r = await X.ToUniTask();`・`r = await X.ToUniTask();`）と、`UniTask.WhenAll`・`WhenAny` の引数です：
  - `var (ra, rb) = await UniTask.WhenAll(qa.ToUniTask(), qb.ToUniTask());`：順に、まだ終わっていなければ完了のイベントで再開します。`async` メソッドと混ぜて並べられます
  - `var (i, ra, rb) = await UniTask.WhenAny(qa.ToUniTask(), qb.ToUniTask());`：ほかの `WhenAny` と同じく、終わったかを 1 フレームごとに見ます（完了のイベントでは起きません）。終わったもの以外の値は `null` です
- 変数・フィールドにも入れられます：`var t = q.ToUniTask();`・`UniTask<VRCAsyncGPUReadbackRequest> _t;` に `_t = q.ToUniTask();`。あとで `await t`・`WhenAll(t, …)` で待ち、`t.Forget()` は何もしません。中身は要求そのもの（`X`）なので、同じ変数を何度 `await` してもかまいません（本物の UniTask は 2 回目が例外です）
  - 1 つの変数に入れられるのは、同じ種類の `ToUniTask()` だけです（`async` メソッドの呼び出しと混ぜるのはコンパイルエラー）
- 引数に渡す・戻す・`X.ToUniTask().Forget()` は未対応です（コンパイルエラー）
- `CancellationToken` を渡せます：`X.ToUniTask(token)`・`this.LoadStringAsync(url, token)`・`this.RequestSerializationAsync(token)`（上の「CancellationToken」の節。タイムアウトは `CancelAfter`）。止まると、続きは動きません。止まるのは待ちだけで、GPU の読み出し・文字列の読み込み・同期は止まりません（VRCTween は tween も `Kill()` し、画像の読み込みは読み込みも `Dispose()` します。上の画像の読み込みの項と、下の「VRCTween を待つ」）。トークンを渡すと、完了のイベントではなく、終わったか・止まったかを毎フレーム見る待ちになります（`WhenAll`・`WhenAny`・変数に入れた形も同じ。`WhenAll`・`WhenAny` は、まだ終わっていない子のトークンが止まったら、ほかを待たずに止まります）。`destroyCancellationToken`・`CancellationToken.None` などの止まらないトークンは、渡さないのと同じです。止まったかは、まだ終わっていないときだけ見ます。終わったのと止まったのが同じフレームなら、終わったほうが先で、続きが動きます。変数に入れて、もう終わったものは、あとでトークンが止まっても、`await` で続きます（UniTask と同じ）
- 待っている途中で `GameObject` を非アクティブにすると、ほかの `await` と同じく止まり、あとで完了しても、もう一度アクティブにしても再開しません（もう一度 `await` すれば、最後まで動きます）。ビヘイビアを無効にしただけなら止まらず、完了で続きます。待っているビヘイビアを破棄しても、ほかのビヘイビアの待ちは、そのまま続きます
- `using Cysharp.Threading.Tasks;` だけで使えます（宣言は `UdonSharpPlus.Runtime` の `Cysharp.Threading.Tasks.UdonSharpPlusUniTaskExtensions`）。Udon の外の普通の C# で呼ぶと、完了まで毎フレーム確かめて待ちます

### VRCTween を待つ

`VRCTween` の tween（`VRCTweenHandle`）も、`ToUniTask()` を付けて `await` できます。tween が終わる（最後まで進む・`Complete()`・`Kill()`）と、続きが動きます。値は返しません（`UniTask`）。

```csharp
public GameObject door;

private async UniTask OpenDoor()
{
    await VRCTween.TweenLocalPosition(door, new Vector3(0, 2, 0), 1f, VRCTweenEase.OutQuad).ToUniTask();
    Debug.Log("opened");
}
```

- **毎フレームは確かめません。** 終わるはずの時刻（`Duration - Elapsed` 秒後）に 1 回確かめ、まだ動いていれば（`SetDelay` の遅れ・一時停止・あとから足したループなど）、その時刻で確かめ直します。一時停止中は、0.25 秒より短い間隔では確かめません
- **再開するのは、tween が終わった次のフレームです**（普通の `Update` の tween は、`Update` のあとに終わるため。`OnComplete` のイベントより 1 フレーム遅くなります）
- **`OnComplete` には触りません。** 自分で付けた `OnComplete` も、そのまま届きます（`VRCTween` の `OnComplete` は 1 つの tween に 1 つしか付けられず、引数もないので、待つのには使いません）
- **このクラス（と、継承でつながったクラス）の中で** tween を止めたとき（`h.Kill()`・`h.Complete()`・`VRCTween.KillAll()`・`VRCTween.KillAllTweens(x)`・`x.KillAllTweens()`）は、終わるはずの時刻を待たずに、次のフレームに再開します。**ほかのビヘイビアが止めたときは、終わるはずの時刻に気づいて再開します**（それまで待ちます）
- もう終わった tween は、待たずに続きます（終わった tween は、`Restart()` しても動き出しません）
- **無限ループ（`SetLoops(-1)`）の tween は終わらないので、`await` も終わりません**（`Kill()` すれば続きます）
- **`h.ToUniTask(token)` のトークンが止まると、待ちが止まるだけでなく、tween も `Kill()` します**（まだ動いていれば。その位置で止まり、最後までは進みません）。待ち始めにトークンがもう止まっていたときも、その場で `Kill()` します。`catch (OperationCanceledException)` で位置を戻すなど、止めたあとに tween に上書きされずに済みます。`WhenAll`・`WhenAny` では、トークンが止まった子の tween を全部 `Kill()` し、トークンを渡していない子は止めません
  - UniTask の DOTween の `ToUniTask` も、既定（`TweenCancelBehaviour.Kill`）で tween を Kill します。ただし UniTask の既定では、待ちの途中で止まったとき、`await` は例外にならずに続きが動き、次のトークンつきの待ちで初めて止まります。UdonSharp Plus は、ほかの待ちと同じく、その `await` で止まります（UniTask の `TweenCancelBehaviour.KillAndCancelAwait` と同じ）。キャンセルしたときの扱いを選ぶ引数（`TweenCancelBehaviour`）は未対応です
- `WhenAll`・`WhenAny` の引数（`await UniTask.WhenAll(a.ToUniTask(), b.ToUniTask());`・`int i = await UniTask.WhenAny(...)`）、`UniTask` の変数・フィールド（`UniTask t = h.ToUniTask();`）にも、GPU の読み出しと同じく使えます。`WhenAny` に並べたものは、ほかの `WhenAny` と同じく 1 フレームごとに `IsActive` を見ます

### 文字列を読み込む（LoadStringAsync）

文字列の読み込み（`VRCStringDownloader.LoadUrl`）は、戻り値がないので `ToUniTask()` は付けられません。代わりに `this.LoadStringAsync(url)` を `await` します。読み込みが終わる（成功・失敗）と続きが動き、値は読み込みそのもの（`IVRCStringDownload`）です。

```csharp
public VRCUrl url;

private async UniTask<string> LoadText()
{
    var d = await this.LoadStringAsync(url);
    return d.Error == null ? d.Result : null;
}
```

- **`this.` を付けて書いてください**（`LoadStringAsync` は `UdonSharpBehaviour` の拡張メソッドで、完了は `this` に届きます）。ほかのビヘイビアの `other.LoadStringAsync(url)` はコンパイルエラーです
- 失敗は、例外にならず、`Error`・`ErrorCode`（HTTP の状態。ないファイルは `404`）で分かります（成功のときは `Error` が `null`、失敗のときは `Result` が `null`）。成功と失敗のどちらのイベントでも再開します
- **どの読み込みが終わったかは、`Url` で見分けます。** 読み込みは VRChat の決まりで順番待ちがあり（実機でも ClientSim でも 5 秒ごとに 1 つ）、**頼んだ順に終わるとは限りません**。渡した `VRCUrl` そのものを先に探し、なければ同じ文字列の URL の読み込みを、頼んだ順に再開します。同じ URL をいくつか並べて待つと、どれがどの値を受け取るかは決まりません（中身は同じです）
- 自分で `OnStringLoadSuccess`・`OnStringLoadError` を書いていても使えます。そのイベントの先頭で、待っているものが再開し、そのあとで自分の処理が動きます。書いていなければ、イベントを足します
- `ToUniTask()` と同じく、`WhenAll`・`WhenAny` の引数（`var (a, b) = await UniTask.WhenAll(this.LoadStringAsync(u1), this.LoadStringAsync(u2));`）、`UniTask<IVRCStringDownload>` の変数・フィールドへの代入にも使えます。`LoadStringAsync` を呼んだ時点で読み込みは始まります（`await` しなくても）
- `this.LoadStringAsync(url).Forget()`・引数に渡す・戻す書き方はコンパイルエラーです。待たずに読み込むときは、今までどおり `VRCStringDownloader.LoadUrl(url, this)` を使ってください
- 自分のクラスに `LoadStringAsync` という名前のメソッドがあれば、そちらを呼びます（書き換えません）

### 同期を待つ（RequestSerializationAsync）

`RequestSerialization()` も戻り値がないので、`this.RequestSerializationAsync()` を `await` します。同期を頼み、同期が終わる（`OnPostSerialization` が届く）と続きが動きます。値は同期の結果（`SerializationResult`。`success`・`byteCount`）です。

```csharp
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class Score : UdonSharpBehaviour
{
    [UdonSynced] public int score;

    public async UniTask AddScore(int n)
    {
        score += n;
        var r = await this.RequestSerializationAsync();
        if (!r.success)
            Debug.Log("sync failed");
    }
}
```

- **`[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]` のクラス（または基底クラスが Manual）だけで使えます**（Continuous は勝手に同期し、None は同期しないので、コンパイルエラーにします）。`this.` を付けて書いてください
- **オーナーでないときは、同期は起きないので、待たずに続き、`success` が `false`（`byteCount` は `0`）の結果を返します**（`RequestSerialization()` は呼びません）。`WhenAll`・`WhenAny` に並べても、同じフレームのうちに終わります。自分で書いた `OnPreSerialization`・`OnPostSerialization` も呼ばれません。先に `Networking.SetOwner` してください
- **同じフレームに何回か頼んだものは、1 回の同期にまとまり、一緒に再開します**（VRChat の `RequestSerialization` と同じです。`OnPostSerialization` には、どの頼みの結果かが分からないので、そのとき待っているものを全部再開します）。再開した続きの中でもう一度 `await this.RequestSerializationAsync()` すると、次の同期を待ちます
- **ClientSim（エディタの Play）では、再開しません。** ClientSim は、プレイヤーオブジェクトでない UdonBehaviour の `OnPreSerialization`・`OnPostSerialization` を呼ばないためです（[ClientSim の説明](https://creators.vrchat.com/worlds/clientsim/)。`RequestSerialization` しても同期のイベントが来ません）。エディタで確かめるときは、Play の間だけ、`RequestSerialization` が呼ばれたら（`UdonBehaviour.RequestSerializationHook`）次のフレームに `UdonBehaviour.OnPreSerialization()`・`OnPostSerialization(new SerializationResult(true, n))` を呼ぶエディタのスクリプトを書いてください（このリポジトリの `Assets/FeatureTests/Editor/SerializationSim.cs` が例です。`EditorOnly` のタグの GameObject は、Play に入るときに消えるので、シーンには置けません）
- 自分で `OnPostSerialization` を書いていても使えます。そのイベントの先頭で、待っているものが再開し、そのあとで自分の処理が動きます。書いていなければ、イベントを足します。`OnPreSerialization` には触りません
- `ToUniTask()` と同じく、`WhenAll`・`WhenAny` の引数、`UniTask<SerializationResult>` の変数・フィールドへの代入にも使えます。呼んだ時点で同期を頼みます（`await` しなくても）
- `this.RequestSerializationAsync().Forget()`・引数に渡す・戻す書き方はコンパイルエラーです。待たないときは、今までどおり `RequestSerialization()` を使ってください

## UniTask との違い

- **`UniTask.Yield()` は、次のフレームに再開します。** UniTask は、`Update` より前（`Start` など）で呼ぶと、同じフレームのうちに再開することがあります（`NextFrame()` は必ず次のフレーム）。ここでは、どちらも次のフレームです
- **待つ時間・フレーム数が負のとき（`DelayFrame(-1)`・`Delay(-5)`）は、例外にならず、1 フレーム待ちます。** UniTask は `ArgumentOutOfRangeException` を投げます（Udon では、例外でビヘイビアが止まります）。`DelayFrame(0)` は 1 フレーム待ちます（UniTask と同じ）
- **`PlayerLoopTiming` は無視します。** 再開するのは、Udon の遅れのイベントが届くときです（コルーチンと同じ）
- **`WhenAll`**：子を全部始めてから、順に待ちます。同期的に終わる（`await` がない）子を待つと、次のフレームに再開します（コルーチンの「終わったものを待つ」と同じ）。UniTask は、その場で続きます。`UniTask.Delay` などの待ちを並べたものは、全部が終わるまで 1 フレームごとに見ます（待ちの子はコルーチンにならないため）
- **`WhenAny`**：どれかが終わったかを、1 フレームごとに見ます。終わったフレームのうちには再開せず、次の見るときに続きます（UniTask は、終わったらすぐ続きます）。同じフレームに複数が終わったときは、並べた順で先のものを、終わったものとします
- **例外**：`await` のあとで例外が起きると、そのビヘイビアが止まります（Udon は例外でビヘイビアが止まります）。例外を投げる・`try` / `catch` で受けることはできません（キャンセルだけは `catch (OperationCanceledException)` で受け止められます）
- **止め方**：`async` のメソッドには、`StopCoroutine` に渡す値がありません。GameObject を非アクティブにすると、すべて止まります（コルーチンと同じ。Udon の `Start` が済む前に非アクティブにしたときは止まらないのも同じ）。ビヘイビアを無効にしても止まりません
- **同時に動かせる数**：同じメソッドを、何度でも並行して始められます（コルーチンと同じ）。ただし、動いている途中の async メソッドが、自分自身を `await` なしで呼ぶ（`Foo();`）形は、コルーチンと同じく、コンパイルエラー（コンパイル時にたどれないものは、実行時に止めます）です。`await Foo();` の形なら呼べます

## 未対応の書き方（コンパイルエラー）

エラーは、`await`・メソッドの宣言の行に出ます。

- `ToUniTask()`・`this.LoadStringAsync(url)`・`this.RequestSerializationAsync()` を、文の `await`・`WhenAll`・`WhenAny` の引数・`UniTask` の変数への代入以外で使う書き方（引数に渡す・戻す・`X.ToUniTask().Forget()`）
- 配列・List に入れた `UniTask` を渡す `WhenAll`・`WhenAny`、`Run`・`SwitchToThreadPool`・`WaitUntilValueChanged`・`UniTaskCompletionSource` など、上の表にない `await`
- `UniTask` の値を、引数・戻り値・配列・List に入れる書き方（変数・フィールドに入れるのは使えます）、`UniTask.CompletedTask` を変数に入れる書き方
- 式の途中の `await`（`n += await Foo();` のような複合代入も同じです。`+=` は、`await` の前に左の値を読むので、`var d = await Foo(); n += d;` と書いてください）
- `catch (OperationCanceledException)` 以外の `try`（`finally`・ほかの例外・`when`）の中の `await`、`using`・`lock` の中の `await`
- `CancellationToken` のうち、上の「CancellationToken」の節にないもの（`CancelAsync`・`Register`・配列を渡す `CreateLinkedTokenSource`・別のビヘイビアとトークンを共有する書き方・UniTask の `Timeout`・`TimeoutWithoutException` など）
- `static` の async メソッド、ジェネリックの async メソッド（`async UniTask Foo<T>()`）、`abstract` の async メソッド（`abstract UniTask Foo();` のように、`async` を付けない `UniTask` を返す宣言）、`Task`・`ValueTask` を返す async メソッド、ref・out・in の引数がある async メソッド
- ほかのビヘイビアの async メソッドを呼ぶ（`other.Foo();`）。そのビヘイビアに、async を始める public メソッドを作って呼んでください
- `async` のラムダ・匿名メソッド・ローカル関数（`async () => { ... }`・`async delegate { ... }`・`UniTask.Void(async () => { ... })`）。`async` のメソッドを書いて、`Foo();` で呼んでください
- UdonSharpBehaviour でないクラスの async メソッド・async のラムダ・async のローカル関数

## 負荷

`async` の呼び出し・`await` の負荷は、同じことをコルーチンで書いたときと同じです（[負荷の目安](cost.ja.md)の「コルーチン」）。値を返す async（`UniTask<T>`）は、呼ぶたびに戻り値の置き場の `object[]`（要素 1 つ）を 1 つ作り、値の型（`int` など）の戻り値は、ボックス化で 1 回確保します。

`await X.ToUniTask()` は、待っているあいだは何も動きません（毎フレーム確かめません）。VRCTween は、終わるはずの時刻に確かめるイベントが、1 つの tween で普通 1〜2 回届きます（一時停止中は 0.25 秒より短い間隔では確かめません）。`WhenAny` に並べたものだけは、ほかの `WhenAny` と同じく 1 フレームごとに `done` を見ます。待っているものの一覧は、ビヘイビアごとに 1 つ（最初は 4 つ分）で、満杯になると、止めたものを詰めてから、足りなければ 2 倍に広げます。

## 仕組み

書き換えの段（`AsyncLowering`）が、コルーチンの段より前に、`async` のメソッドを `IEnumerator` を返すメソッドにします。

```csharp
async UniTask Foo(int n) { A(); await UniTask.Delay(500); B(); }
// →
IEnumerator Foo(int n) { A(); yield return new WaitForSeconds((500) / 1000f); B(); yield break; }
Foo(3);   // → StartCoroutine(Foo(3));
```

値を返す async は、戻り値の置き場を、呼ぶ側が開始ごとに作って、最後の引数で渡します（コルーチンの状態は、終わると使い回されるので、状態の中には置きません。並行して同じメソッドを動かしても、値は混ざりません）。

```csharp
async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; }
var x = await Add(1, 2);
// →
IEnumerator Add(int a, int b, object[] __ar) { yield return null; { __ar[0] = (object)(a + b); yield break; } }
object[] __ar0 = new object[1]; yield return Add(1, 2, __ar: __ar0); var x = ((int)__ar0[0]);
```

`await X.ToUniTask()` は、まだ終わっていなければコルーチンを止め、待っているものの一覧に（`X`, コルーチンの番号）を入れます。完了のイベントの先頭で、一覧から同じ `X` を待っているものを探して、待ち始めた順に再開します。

```csharp
var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
// →
VRCAsyncGPUReadbackRequest __xw0 = VRCAsyncGPUReadback.Request(tex, 0, this);
if (__xw0 != null && !__xw0.done) /* 止めて、一覧に入れる */;
var r = __xw0;
public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request) { /* request を待っているものを再開 */ }
```

`this.LoadStringAsync(url)` は、受け取り券（`object[]`。URL と、届いた読み込み）を作って、まだ届いていない券の一覧に入れ、`LoadUrl(url, this)` を呼びます。完了のイベントの先頭で、届いた読み込みの `Url` と同じ券（同じ `VRCUrl` を先に、なければ同じ文字列のもの）を一覧から外して読み込みを入れ、その券を待っているものを再開します。

```csharp
var r = await this.LoadStringAsync(url);
// →
object[] __xw0 = __co_sl(url);   // 券を作って LoadUrl(url, this)
if (__xw0[1] == null) /* 止めて、一覧に入れる */;
var r = (IVRCStringDownload)__xw0[1];
```

`this.RequestSerializationAsync()` も同じく受け取り券を作り（オーナーなら一覧に入れて `RequestSerialization()` を呼び、オーナーでなければ失敗の結果を入れてすぐ返す）、`OnPostSerialization` の先頭で、そのとき一覧にある券の全部に結果を入れて再開します。

VRCTween は、完了のイベントの代わりに、終わるはずの時刻に届く遅れのイベント（`SendCustomEventDelayedSeconds`）で確かめます。待っているものの一覧（tween, コルーチンの番号, 確かめる時刻）を見て、`IsActive` が `false` のものを待ち始めた順に再開し、確かめる時刻を過ぎてまだ動いているものは、残りの時間で予約し直します。このクラスの中の `h.Kill()` などは、`h.Kill()` のあとに次のフレームの確かめを予約するメソッド（`__co_twkill(h)` など）の呼び出しにします。

```csharp
await h.ToUniTask();
// →
VRCTweenHandle __xw0 = h;
if (__xw0.IsActive) /* 止めて、一覧に入れ、Duration - Elapsed 秒後の確かめを予約する */;
```

行は増やしません。コルーチンの状態機械・デバッグ情報（実行時例外の位置）も、コルーチンと同じです。
