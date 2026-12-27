# UniTask async / await (experimental)

English | [日本語](unitask.ja.md)

You can write UniTask `async` / `await` in UdonSharpBehaviours (UdonSharp itself does not support it). The rewrite turns `async` methods into [coroutines](coroutines.md), so waiting, the conditions under which they stop, and the frames they run in are the same as for coroutines.

UniTask (Cysharp, MIT License) ships with the VRChat SDK, so you don't need to install it separately. This package does not include UniTask. Scripts in `Assets` can use `using Cysharp.Threading.Tasks;` as is. If you have your own asmdef, add `UniTask` to its references (and `UdonSharpPlus.Runtime` too if you use [`ToUniTask()`](#waiting-for-udon-async-features-tounitask)).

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
        await UniTask.Delay(5000);      // 5 seconds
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

## What you can use

UniTask ships with the VRChat SDK (`Plugins/UniTask` in `com.vrchat.base`, 2.5.x). The rewrite recognizes it by type names (`Cysharp.Threading.Tasks.UniTask`, etc.). Only the assembly that holds the `ToUniTask()` declarations (`UdonSharpPlus.Runtime`) references UniTask, and since UniTask is in the VRChat SDK, there is nothing extra to install. Scripts that don't use UniTask are unaffected.

- **Where you can write it**: instance methods of UdonSharpBehaviours that are `async UniTask`, `async UniTaskVoid`, `async void`, or value-returning `async UniTask<T>`. `virtual`/`override` and methods with parameters work too. Write a `{ }` body (expression bodies with `=>` are not supported yet)
- **Events**: Unity messages such as `Start`, `Update` and `OnEnable`, and overridden events (`Interact`, `OnPlayerJoined`, etc.) can be `async` too. Udon calls them by name, so a `void` method with the same name starts the coroutine. The same goes for `public` `async void` / `UniTaskVoid` methods: you can call them by name from a UI `Button`, `SendCustomEvent("name")`, `SendCustomNetworkEvent` and `SendCustomEventDelayedSeconds("name", seconds)` (methods that return `UniTask` are meant to be `await`ed and cannot be called by name; write an `async void` method and call them from it)
- **How to write `await`** (as a statement):

  | Form | How it waits |
  |---|---|
  | `await UniTask.Yield();`, `await UniTask.NextFrame();` | Next frame |
  | `await UniTask.Delay(ms);`, `await UniTask.Delay(TimeSpan.FromSeconds(x));` | The given time (`Time.time`). `TimeSpan` only in the forms `FromSeconds`, `FromMilliseconds`, `FromMinutes` |
  | `await UniTask.Delay(ms, ignoreTimeScale: true);`, `DelayType.UnscaledDeltaTime`/`Realtime` | Time unaffected by `Time.timeScale` (`Time.realtimeSinceStartup`) |
  | `await UniTask.DelayFrame(n);` | `n` frames (`0` is the same as `Yield`, one frame) |
  | `await UniTask.WaitUntil(() => condition);`, `WaitWhile` | Until the condition holds (stops holding). The condition is an expression lambda or a method name |
  | `await Foo();` (`Foo` is also async) | Until the child `Foo` finishes. When it finishes, the caller resumes in the same frame |
  | `await X.ToUniTask();` (`X` is an Udon async feature; section below) | Until the completion event of `X` arrives |
  | `await h.ToUniTask();` (`h` is a `VRCTweenHandle`; section below) | Until the tween ends (completes or is `Kill`ed) |
  | `var r = await this.LoadStringAsync(url);` (string loading; section below) | Until the load finishes (success or failure) |
  | `var r = await this.RequestSerializationAsync();` (sync; section below) | Until the sync finishes (`OnPostSerialization`) |

- **Calling without waiting**: `Foo();`, `Foo().Forget();`, `_ = Foo();` (the form that silences the warning). They run concurrently. Up to the first `await`, they run at the call site
- **Value-returning async** (`UniTask<T>`): `async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; }` can be received in these forms. `T` is an ordinary value such as a number, string or class
  - `var x = await Add(1, 2);`, `int x = await Add(1, 2);`
  - `x = await Add(1, 2);` (the left side is a variable, field or element)
  - `return await Add(1, 2);` (inside a value-returning async)
  - Not using the value: `await Add(1, 2);`, `Add(1, 2);`, `Add(1, 2).Forget();`, `_ = Add(1, 2);`, `_ = await Add(1, 2);` (wait and discard the value)
  - `await` in the middle of an expression (`n = 1 + await Add(1, 2);`, `if (await Check())`) is not supported, because it would change the evaluation order of what comes before it. Receive it in a `var` first, then use it
- **`UniTask.WhenAll`** (listing async method calls, variables, `X.ToUniTask()`, and waits such as `UniTask.Delay`): starts all of them and waits until all finish. Value-returning ones can be received as `var (a, b) = await UniTask.WhenAll(A(), B());` (a tuple, as in the real `UniTask`; with 2–15 arguments). Mixing value-returning and non-value-returning ones gives a `WhenAll` that returns no value (as in the real `UniTask`)
- **`UniTask.WhenAny`** (listing async method calls, variables, `X.ToUniTask()`, and waits such as `UniTask.Delay`): starts all of them and waits until any one finishes (the rest keep running). `int i = await UniTask.WhenAny(A(), B());` gives the index of the one that finished. Value-returning ones can be received in the same form as the real `UniTask`: `var (i, r1, r2) = await UniTask.WhenAny(A(), B());` (2–15; `i` is the index of the one that finished, `r1` and `r2` are their values; those that did not finish get default values)
- **Waits listed in `WhenAll` / `WhenAny`**: `UniTask.Delay(...)`, `DelayFrame(n)`, `NextFrame()`, `WaitUntil(...)` and `WaitWhile(...)` (a `CancellationToken` can be passed too) can be listed directly without wrapping them in async methods. `await UniTask.WhenAll(A(), B(), UniTask.DelayFrame(1));` (until all finish and at least one frame has passed), `int i = await UniTask.WhenAny(Load(), UniTask.Delay(3000));` (a 3-second timeout)
  - They behave like statement `await`s. Each waits at least one frame, and `WaitUntil` finishes in the next frame even if its condition already holds when the wait starts. Frame-count and time arguments are evaluated once, in the listed order, when the wait starts
  - Write `WaitUntil` / `WaitWhile` conditions as expression lambdas (`() => condition`) or method names, as for statement `await`s with a token. Conditions are checked every frame, so a condition that holds for only one frame is not missed
  - `UniTask.Yield()` (no arguments) returns a `YieldAwaitable`, not a `UniTask`, so even in real C# it cannot be listed in `WhenAll` / `WhenAny`. Use `UniTask.NextFrame()` (`Yield(token)` can be listed)
- **`UniTask` stored in variables and fields**: `UniTask t = Foo();`, `var t = Foo();`, `_t = Foo();` (declare the field as `UniTask _t;`) start right there, and you can later pass them to `await t;`, `var x = await t;` (`UniTask<T>`), `UniTask.WhenAll(t1, t2)` and `UniTask.WhenAny(t1, t2)`. `t.Forget();` works too. What you can store is an async method call and the waits below (for `ToUniTask()` etc., see "Waiting for Udon async features" below). Awaiting the same `UniTask` twice is not possible
  - `UniTask.Delay(...)`, `DelayFrame(n)`, `NextFrame()`, `Yield(token)`, `WaitUntil(...)` and `WaitWhile(...)` can be stored too: `var t = UniTask.Delay(1000); await A(); await t;`, `_t = UniTask.WaitUntil(() => _ready);`. They start waiting when stored, so the `Delay` time and the `DelayFrame` frame count are counted from that point, and `WaitUntil` / `WaitWhile` check the condition every frame from that point (a condition that holds for only one frame before the `await` is not missed, as in real UniTask). A `CancellationToken` can be passed too. Internally, an `async` method that only waits (with a name starting with `__uw_`) is generated and called
- **`return;`**, `await` inside `if`, loops, `switch` and `foreach`, and local variables that live across `await` (same as [coroutines](coroutines.md))

## CancellationToken

`CancellationTokenSource.Cancel()` stops waits that were given a token. Only the following are supported.

- `new CancellationTokenSource()`, `cts.Token`, `cts.Cancel()`, `cts.IsCancellationRequested`, `cts.Dispose()` (does nothing)
- **Timeouts**: `cts.CancelAfter(milliseconds)`, `cts.CancelAfter(TimeSpan)`, `new CancellationTokenSource(milliseconds)`, `new CancellationTokenSource(TimeSpan)`. When the time passes, it is the same as calling `Cancel()`. As in the real thing, the time is real time (unaffected by `Time.timeScale`). Calling `CancelAfter` again overwrites the time with the later call (one that has already stopped stays stopped). `-1` (`Timeout.Infinite`) means no deadline. Write `TimeSpan` as `TimeSpan.FromSeconds(x)`, `FromMilliseconds(x)` or `FromMinutes(x)`, as for `Delay`
- `CancellationTokenSource.CreateLinkedTokenSource(token1, token2, …)`: when any of the linked tokens stops (`Cancel()` or a `CancelAfter` timeout), the created one stops too. `Cancel()` and `CancelAfter` on the created one do not propagate to the linked tokens (as in the real thing). Parents of parents are checked as well. You can also add a timeout to a token received as an argument (`var cts = CancellationTokenSource.CreateLinkedTokenSource(token); cts.CancelAfter(5000);`). Tokens that never cancel (such as `destroyCancellationToken` below) do nothing when linked
  - A linked token checks the states of what it is linked to every time it checks whether it has stopped (the cost grows with the number of links). `Dispose()` still does nothing (linked sources go away together once no longer used)
- `CancellationToken` values: `private` fields (`public`, `[SerializeField]` and `[UdonSynced]` are errors), local variables, and parameters of `async` methods (including `CancellationToken token = default`). Putting them in a `List`, array or tuple is an error. `token.IsCancellationRequested`, `token.ThrowIfCancellationRequested()` (inside `async` methods)
- Waits that accept a token: `UniTask.Delay`, `Yield`, `NextFrame`, `DelayFrame`, `WaitUntil`, `WaitWhile` (`cancellationToken: token` or positional), plus `X.ToUniTask(token)`, `this.LoadStringAsync(url, token)` and `this.RequestSerializationAsync(token)` (see "Waiting for Udon async features" below. With a token, they become waits that check every frame whether they finished or were stopped, instead of waiting for the completion event. If the token has already stopped, the load or sync is not requested)
- `destroyCancellationToken`, `GetCancellationTokenOnDestroy()`: treated as tokens that never cancel (because Udon stops all coroutines when the `GameObject` is destroyed). `default` and `CancellationToken.None` are the same. Pass them directly (passing them through a variable still never cancels, but it becomes a wait that checks every frame)

```csharp
private CancellationTokenSource _cts = new CancellationTokenSource();

public override void Interact()
{
    _cts.Cancel();                                  // stop the running Run
    _cts = new CancellationTokenSource();
    Run(_cts.Token);
}

private async UniTask Run(CancellationToken token)
{
    await UniTask.Delay(5000, cancellationToken: token);   // stops here when canceled
    await Step(token);                                      // if canceled inside Step, Run stops too
    // from here on, runs only when not canceled
}

private async UniTask Step(CancellationToken token) { await UniTask.Yield(token); }
```

A canceled wait stops there and the rest does not run (no exception is thrown). `async` methods that `await` that wait stop too (to find out whether it stopped, use `SuppressCancellationThrow()` or `try` / `catch` below). It stops in the frame after `Cancel()` (for `CancelAfter`, the frame after the time passes).
Anything not listed above (`Register`, `CancelAsync`, etc.) is a compile error.

Example combining destruction and a timeout (giving up after 10 seconds on a load whose completion may never arrive):

```csharp
public VRCUrl url;
public string text;

private async UniTask LoadWithTimeout()
{
    var cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
    cts.CancelAfter(TimeSpan.FromSeconds(10));
    var d = await this.LoadStringAsync(url, cts.Token);   // stops here if not finished in 10 seconds
    text = d.Result;
}
```

### Receiving whether it was canceled (SuppressCancellationThrow)

A stopped wait does not run what follows, so the caller cannot tell whether it finished or was stopped. Adding `.SuppressCancellationThrow()` to an awaited wait makes the rest run even when it stops, and gives you whether it stopped as a value (the same form as UniTask; in real UniTask it prevents `OperationCanceledException` from being thrown).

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

- **Value**: waits that return no value (`UniTask.Delay` etc., VRCTween `ToUniTask()`, async methods that return no value) give a `bool` (`true` if stopped). Value-returning ones (`LoadStringAsync`, GPU readback `ToUniTask()`, `UniTask<T>` async methods, etc.) give `(bool IsCanceled, T Result)`, and `Result` is the default value (`null`, `0`, etc.) when stopped. You can receive it either as `var (canceled, d) = ...` or as `var r = ...; r.IsCanceled; r.Result`
- **What it can be added to**: waits that accept a token (`UniTask.Delay`, `Yield`, `NextFrame`, `DelayFrame`, `WaitUntil`, `WaitWhile`, `X.ToUniTask(token)`, `this.LoadStringAsync(url, token)`, `this.RequestSerializationAsync(token)`) and async method calls (`await Foo(token).SuppressCancellationThrow()`). Wherever the async method stops (even inside a grandchild), that child stops, and the parent that catches it receives `true` and continues
- It can only be written in statement `await` forms (`bool c = await ...;`, `c = await ...;`, `var (c, r) = await ...;`, `await ...;`). Adding it to `UniTask` variables and fields, or inside `WhenAll` / `WhenAny`, is not supported yet (compile error)
- It catches only that one `await`. If a later wait without it stops, the rest does not run, as before

### Catching cancellation (try / catch)

Inside async methods, you can catch cancellation with `try { } catch (OperationCanceledException) { }`, as in C#. When a wait inside the `try` stops, control moves to the `catch` immediately, and what follows the `catch` runs.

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

- **What it catches**: waits given a token inside the `try`, async method calls (wherever they stop inside, even in a grandchild), and `token.ThrowIfCancellationRequested()`. Even if it stops deep inside nested loops, control leaves the loops and moves to the `catch`
- `throw;` inside the `catch` moves to the `catch` of an outer `try`. With no outer `try`, it stops there like any other cancellation (and propagates to the parent that `await`s that async method, where the parent's `try` can catch it)
- You can `await` inside the `catch` too
- Only a single `catch (OperationCanceledException)` can be written. Udon has no exceptions and the only thing that can happen is cancellation, so `catch (Exception)`, a `catch` without a type, other exception types, `when` and `finally` are compile errors. Using the `e` in `catch (OperationCanceledException e)` is also a compile error (no exception object can be created)
- `try` / `catch` inside non-async methods cannot be used (cancellation does not happen there)
- Awaiting `UniTask` variables, `WhenAll` or `WhenAny` inside a `try` is not supported yet (compile error)

## Waiting for Udon async features (ToUniTask)

Udon features whose completion arrives as an event can be `await`ed by adding `ToUniTask()` to their return value. When the completion event arrives, the rest runs within that frame. The value is the awaited thing itself (the same request).

| Form | Completion event | Value |
|---|---|---|
| `await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();` | `OnAsyncGpuReadbackComplete` | `VRCAsyncGPUReadbackRequest` (failure is indicated by `hasError`; not an exception) |
| `await loader.DownloadImage(url, material, this, textureInfo).ToUniTask();` | `OnImageLoadSuccess`, `OnImageLoadError` | `IVRCImageDownload` (success is `State == VRCImageDownloadState.Complete`, failure is indicated by `Error` / `ErrorMessage`; not an exception) |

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

- **Pass `this` as the behaviour that receives the completion.** If you notify another behaviour, the completion event goes there, and this `await` never resumes (`Request(..., other)` and `DownloadImage(url, material, other, textureInfo)` called in place are errors; values stored in variables cannot be checked). The existing forms without `ToUniTask()` can still notify other behaviours, as before
- Image loading (`VRCImageDownloader`) resumes on either the success or the failure event. A load `Dispose()`d while waiting resumes on the failure event that arrives in the next frame. VRChat queues loads (both on the client and in ClientSim, one every 5 seconds from the start of the previous load; not necessarily in request order), so completion can take quite a while. When to `Dispose()` the loader (`VRCImageDownloader`) (which also destroys the loaded textures) is still up to you
- When the token of an image load's `ToUniTask(token)` stops, not only does the wait stop, but if the load is still in progress, the load (`IVRCImageDownload`) is `Dispose()`d to stop it as well (as UniTask's `UnityWebRequest` wait does `Abort()` on cancellation). If the token has already stopped when the wait starts, it is `Dispose()`d right after `DownloadImage` requests it. In `WhenAll` / `WhenAny`, all children whose token stopped have their loads `Dispose()`d, and children without a token are not stopped
  - **A `Dispose()`d load also reaches your own `OnImageLoadError` in the next frame** (`result.State` is `VRCImageDownloadState.Unloaded`). Check `State` if you want to tell it apart from a real failure. The texture is not set on the material
  - A load `Dispose()`d while still queued leaves the queue, so other loads start sooner. A load that has already started still counts toward the 5-second rule even if `Dispose()`d, and the next load does not start sooner (verified on a real client)
- It works even if you write your own completion event (`OnAsyncGpuReadbackComplete`, etc.). At the top of that event, the waiters resume, and then your own code runs. If you don't write it, the event is added
- Something that has already finished (stored in a variable and `await`ed later) continues without waiting. `null` also continues without waiting
- It can be written as a statement `await` (`await X.ToUniTask();`, `var r = await X.ToUniTask();`, `r = await X.ToUniTask();`) and as arguments of `UniTask.WhenAll` / `WhenAny`:
  - `var (ra, rb) = await UniTask.WhenAll(qa.ToUniTask(), qb.ToUniTask());`: in order, if not finished yet, resumes on the completion event. Can be mixed with `async` methods
  - `var (i, ra, rb) = await UniTask.WhenAny(qa.ToUniTask(), qb.ToUniTask());`: like other `WhenAny`s, checks every frame whether one has finished (it is not woken by the completion event). Values of those that did not finish are `null`
- It can be stored in variables and fields too: `var t = q.ToUniTask();`, `_t = q.ToUniTask();` into `UniTask<VRCAsyncGPUReadbackRequest> _t;`. Wait on it later with `await t` or `WhenAll(t, …)`; `t.Forget()` does nothing. The content is the request itself (`X`), so you can `await` the same variable any number of times (real UniTask throws on the second time)
  - A single variable can only hold `ToUniTask()` of the same kind (mixing it with async method calls is a compile error)
- Passing it as an argument, returning it, and `X.ToUniTask().Forget()` are not supported (compile error)
- You can pass a `CancellationToken`: `X.ToUniTask(token)`, `this.LoadStringAsync(url, token)`, `this.RequestSerializationAsync(token)` (see the "CancellationToken" section above; use `CancelAfter` for timeouts). When it stops, the rest does not run. Only the wait stops; the GPU readback, string load and sync do not (VRCTween also `Kill()`s the tween, and image loading also `Dispose()`s the load; see the image loading item above and "Waiting for VRCTween" below). With a token, it becomes a wait that checks every frame whether it finished or was stopped, instead of waiting for the completion event (the same for `WhenAll`, `WhenAny` and stored forms; `WhenAll` / `WhenAny` stop without waiting for the others when the token of an unfinished child stops). Tokens that never cancel, such as `destroyCancellationToken` and `CancellationToken.None`, are the same as passing none. Whether it stopped is checked only while it has not finished yet. If it finishes and stops in the same frame, finishing wins and the rest runs. Something stored in a variable that has already finished continues on `await` even if the token stops later (as in UniTask)
- If the `GameObject` is deactivated while waiting, it stops like any other `await`, and it does not resume even if it completes later or the object is reactivated (`await` it again to run it to the end). Merely disabling the behaviour does not stop it; it continues on completion. Destroying a waiting behaviour does not affect the waits of other behaviours
- `using Cysharp.Threading.Tasks;` is all you need (the declarations are in `Cysharp.Threading.Tasks.UdonSharpPlusUniTaskExtensions` in `UdonSharpPlus.Runtime`). When called from ordinary C# outside Udon, it waits by checking every frame until completion

### Waiting for VRCTween

`VRCTween` tweens (`VRCTweenHandle`) can also be `await`ed with `ToUniTask()`. When the tween ends (runs to the end, `Complete()`, `Kill()`), the rest runs. It returns no value (`UniTask`).

```csharp
public GameObject door;

private async UniTask OpenDoor()
{
    await VRCTween.TweenLocalPosition(door, new Vector3(0, 2, 0), 1f, VRCTweenEase.OutQuad).ToUniTask();
    Debug.Log("opened");
}
```

- **It does not check every frame.** It checks once at the time the tween should end (`Duration - Elapsed` seconds later), and if it is still running (a `SetDelay` delay, a pause, loops added later, etc.), checks again at that new time. While paused, it does not check more often than every 0.25 seconds
- **It resumes in the frame after the tween ends** (ordinary `Update` tweens end after `Update`, so this is one frame later than the `OnComplete` event)
- **It does not touch `OnComplete`.** An `OnComplete` you attached yourself still arrives as is (`VRCTween` allows only one `OnComplete` per tween and it takes no arguments, so it is not used for waiting)
- **When the tween is stopped inside this class (and classes related by inheritance)** (`h.Kill()`, `h.Complete()`, `VRCTween.KillAll()`, `VRCTween.KillAllTweens(x)`, `x.KillAllTweens()`), it resumes in the next frame without waiting for the expected end time. **When another behaviour stops it, it notices at the expected end time and resumes** (it waits until then)
- A tween that has already ended continues without waiting (an ended tween does not start moving again even with `Restart()`)
- **A tween with infinite loops (`SetLoops(-1)`) never ends, so the `await` never ends either** (it continues if you `Kill()` it)
- **When the token of `h.ToUniTask(token)` stops, not only does the wait stop, but the tween is also `Kill()`ed** (if still running; it stops where it is and does not run to the end). If the token has already stopped when the wait starts, it is `Kill()`ed right there. This way, things like restoring the position in `catch (OperationCanceledException)` are not overwritten by the tween afterwards. In `WhenAll` / `WhenAny`, all children whose token stopped have their tweens `Kill()`ed, and children without a token are not stopped
  - UniTask's DOTween `ToUniTask` also kills the tween by default (`TweenCancelBehaviour.Kill`). However, with UniTask's default, when stopped mid-wait, the `await` does not throw and the rest runs, stopping only at the next wait with a token. UdonSharp Plus stops at that `await`, like other waits (the same as UniTask's `TweenCancelBehaviour.KillAndCancelAwait`). The argument that chooses the behaviour on cancellation (`TweenCancelBehaviour`) is not supported
- It can also be used as an argument of `WhenAll` / `WhenAny` (`await UniTask.WhenAll(a.ToUniTask(), b.ToUniTask());`, `int i = await UniTask.WhenAny(...)`) and in `UniTask` variables and fields (`UniTask t = h.ToUniTask();`), like GPU readback. Those listed in `WhenAny` check `IsActive` every frame, like other `WhenAny`s

### Loading strings (LoadStringAsync)

String loading (`VRCStringDownloader.LoadUrl`) has no return value, so `ToUniTask()` cannot be added. Instead, `await` `this.LoadStringAsync(url)`. When the load finishes (success or failure), the rest runs, and the value is the load itself (`IVRCStringDownload`).

```csharp
public VRCUrl url;

private async UniTask<string> LoadText()
{
    var d = await this.LoadStringAsync(url);
    return d.Error == null ? d.Result : null;
}
```

- **Write it with `this.`** (`LoadStringAsync` is an extension method on `UdonSharpBehaviour`, and completion arrives at `this`). `other.LoadStringAsync(url)` on another behaviour is a compile error
- Failure is not an exception; it is indicated by `Error` and `ErrorCode` (the HTTP status; `404` for a missing file) (`Error` is `null` on success, and `Result` is `null` on failure). It resumes on either the success or the failure event
- **Which load finished is determined by `Url`.** VRChat queues loads (one every 5 seconds, both on the client and in ClientSim), and **they do not necessarily finish in request order**. It first looks for the very `VRCUrl` you passed, and otherwise resumes loads with the same URL string in request order. If you wait on several loads of the same URL, which one receives which value is not determined (the contents are the same)
- It works even if you write your own `OnStringLoadSuccess` / `OnStringLoadError`. At the top of that event, the waiters resume, and then your own code runs. If you don't write them, the events are added
- Like `ToUniTask()`, it can be used as an argument of `WhenAll` / `WhenAny` (`var (a, b) = await UniTask.WhenAll(this.LoadStringAsync(u1), this.LoadStringAsync(u2));`) and assigned to `UniTask<IVRCStringDownload>` variables and fields. The load starts when `LoadStringAsync` is called (even without `await`)
- `this.LoadStringAsync(url).Forget()`, passing it as an argument and returning it are compile errors. To load without waiting, use `VRCStringDownloader.LoadUrl(url, this)` as before
- If your class has its own method named `LoadStringAsync`, that one is called (no rewrite)

### Waiting for sync (RequestSerializationAsync)

`RequestSerialization()` has no return value either, so `await` `this.RequestSerializationAsync()`. It requests a sync, and when the sync finishes (`OnPostSerialization` arrives), the rest runs. The value is the sync result (`SerializationResult`: `success`, `byteCount`).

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

- **It can only be used in `[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]` classes (or classes whose base class is Manual)** (Continuous syncs on its own and None never syncs, so they are compile errors). Write it with `this.`
- **When you are not the owner, no sync happens, so it continues without waiting and returns a result with `success` `false` (`byteCount` `0`)** (`RequestSerialization()` is not called). Even in `WhenAll` / `WhenAny`, it finishes within the same frame. Your own `OnPreSerialization` / `OnPostSerialization` are not called either. Call `Networking.SetOwner` first
- **Several requests in the same frame are merged into one sync and resume together** (the same as VRChat's `RequestSerialization`; `OnPostSerialization` does not tell which request the result is for, so it resumes everything waiting at that time). Calling `await this.RequestSerializationAsync()` again in the resumed code waits for the next sync
- **In ClientSim (Play in the editor), it does not resume.** ClientSim does not call `OnPreSerialization` / `OnPostSerialization` on UdonBehaviours that are not player objects ([ClientSim documentation](https://creators.vrchat.com/worlds/clientsim/); `RequestSerialization` produces no sync events). To check it in the editor, write an editor script that, only during Play, calls `UdonBehaviour.OnPreSerialization()` and `OnPostSerialization(new SerializationResult(true, n))` in the next frame when `RequestSerialization` is called (`UdonBehaviour.RequestSerializationHook`) (`Assets/FeatureTests/Editor/SerializationSim.cs` in this repository is an example; GameObjects tagged `EditorOnly` are removed when entering Play, so it cannot be placed in the scene)
- It works even if you write your own `OnPostSerialization`. At the top of that event, the waiters resume, and then your own code runs. If you don't write it, the event is added. `OnPreSerialization` is not touched
- Like `ToUniTask()`, it can be used as an argument of `WhenAll` / `WhenAny` and assigned to `UniTask<SerializationResult>` variables and fields. The sync is requested when it is called (even without `await`)
- `this.RequestSerializationAsync().Forget()`, passing it as an argument and returning it are compile errors. If you don't need to wait, use `RequestSerialization()` as before

## Differences from UniTask

- **`UniTask.Yield()` resumes in the next frame.** In UniTask, calling it before `Update` (in `Start`, etc.) can resume within the same frame (`NextFrame()` is always the next frame). Here, both resume in the next frame
- **When the wait time or frame count is negative (`DelayFrame(-1)`, `Delay(-5)`), it does not throw and waits one frame.** UniTask throws `ArgumentOutOfRangeException` (in Udon, an exception halts the behaviour). `DelayFrame(0)` waits one frame (same as UniTask)
- **`PlayerLoopTiming` is ignored.** Resumption happens when Udon's delayed events arrive (same as coroutines)
- **`WhenAll`**: starts all children, then waits on them in order. Waiting on a child that finishes synchronously (has no `await`) resumes in the next frame (same as "waiting on something that has finished" for coroutines). UniTask continues immediately. When waits such as `UniTask.Delay` are listed, it checks every frame until all finish (wait children are not coroutines)
- **`WhenAny`**: checks every frame whether any one has finished. It does not resume within the frame in which one finished; it continues at the next check (UniTask continues as soon as one finishes). When several finish in the same frame, the one listed first counts as the one that finished
- **Exceptions**: if an exception occurs after an `await`, the behaviour halts (Udon halts behaviours on exceptions). You cannot throw exceptions or catch them with `try` / `catch` (only cancellation can be caught with `catch (OperationCanceledException)`)
- **Stopping**: `async` methods have no value to pass to `StopCoroutine`. Deactivating the GameObject stops all of them (same as coroutines; also the same in that deactivating before Udon's `Start` has run does not stop them). Disabling the behaviour does not stop them
- **How many can run at once**: the same method can be started concurrently any number of times (same as coroutines). However, a running async method calling itself without `await` (`Foo();`) is a compile error, as with coroutines (what cannot be traced at compile time is stopped at run time). The `await Foo();` form can be called

## Unsupported forms (compile errors)

Errors are reported on the `await` line or the method declaration line.

- Using `ToUniTask()`, `this.LoadStringAsync(url)` or `this.RequestSerializationAsync()` anywhere other than a statement `await`, an argument of `WhenAll` / `WhenAny`, or an assignment to a `UniTask` variable (passing as an argument, returning, `X.ToUniTask().Forget()`)
- `WhenAll` / `WhenAny` given `UniTask`s in an array or List, and `await`s not in the table above, such as `Run`, `SwitchToThreadPool`, `WaitUntilValueChanged` and `UniTaskCompletionSource`
- Putting `UniTask` values in arguments, return values, arrays or Lists (storing them in variables and fields is supported), and storing `UniTask.CompletedTask` in a variable
- `await` in the middle of an expression (the same applies to compound assignments like `n += await Foo();`. `+=` reads the left value before the `await`, so write `var d = await Foo(); n += d;`)
- `await` inside a `try` other than `catch (OperationCanceledException)` (`finally`, other exceptions, `when`), and `await` inside `using` / `lock`
- `CancellationToken` features not in the "CancellationToken" section above (`CancelAsync`, `Register`, `CreateLinkedTokenSource` given an array, sharing tokens with another behaviour, UniTask's `Timeout` / `TimeoutWithoutException`, etc.)
- `static` async methods, generic async methods (`async UniTask Foo<T>()`), `abstract` async methods (declarations returning `UniTask` without `async`, like `abstract UniTask Foo();`), async methods returning `Task` / `ValueTask`, and async methods with ref, out or in parameters
- Calling another behaviour's async method (`other.Foo();`). Create a public method on that behaviour that starts the async, and call that
- `async` lambdas, anonymous methods and local functions (`async () => { ... }`, `async delegate { ... }`, `UniTask.Void(async () => { ... })`). Write an `async` method and call it with `Foo();`
- async methods, async lambdas and async local functions in classes that are not UdonSharpBehaviours

## Cost

The cost of `async` calls and `await` is the same as writing the same thing with coroutines ("Coroutines" in the [cost guide](cost.md)). A value-returning async (`UniTask<T>`) creates one `object[]` (with one element) for the return value on every call, and a value-type (`int`, etc.) return value is boxed, allocating once.

`await X.ToUniTask()` does nothing while waiting (it does not check every frame). For VRCTween, the event that checks at the expected end time usually arrives 1–2 times per tween (while paused, it does not check more often than every 0.25 seconds). Only those listed in `WhenAny` check `done` every frame, like other `WhenAny`s. There is one list of waiters per behaviour (initially 4 slots); when it is full, stopped entries are compacted first, and if still not enough, it is doubled.

## How it works

A rewrite stage (`AsyncLowering`) runs before the coroutine stage and turns `async` methods into methods that return `IEnumerator`.

```csharp
async UniTask Foo(int n) { A(); await UniTask.Delay(500); B(); }
// →
IEnumerator Foo(int n) { A(); yield return new WaitForSeconds((500) / 1000f); B(); yield break; }
Foo(3);   // → StartCoroutine(Foo(3));
```

For value-returning async methods, the caller creates the return-value slot for each start and passes it as the last argument (coroutine state is reused once finished, so the value is not kept in the state; running the same method concurrently does not mix up values).

```csharp
async UniTask<int> Add(int a, int b) { await UniTask.Yield(); return a + b; }
var x = await Add(1, 2);
// →
IEnumerator Add(int a, int b, object[] __ar) { yield return null; { __ar[0] = (object)(a + b); yield break; } }
object[] __ar0 = new object[1]; yield return Add(1, 2, __ar: __ar0); var x = ((int)__ar0[0]);
```

`await X.ToUniTask()` stops the coroutine if `X` has not finished yet and adds (`X`, coroutine number) to the list of waiters. At the top of the completion event, it looks up the waiters for the same `X` in the list and resumes them in the order they started waiting.

```csharp
var r = await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();
// →
VRCAsyncGPUReadbackRequest __xw0 = VRCAsyncGPUReadback.Request(tex, 0, this);
if (__xw0 != null && !__xw0.done) /* stop and add to the list */;
var r = __xw0;
public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request) { /* resume those waiting for request */ }
```

`this.LoadStringAsync(url)` creates a ticket (`object[]`: the URL and the arrived load), adds it to the list of tickets not yet delivered, and calls `LoadUrl(url, this)`. At the top of the completion event, it removes the ticket matching the arrived load's `Url` (the same `VRCUrl` first, otherwise one with the same string) from the list, stores the load in it, and resumes those waiting on that ticket.

```csharp
var r = await this.LoadStringAsync(url);
// →
object[] __xw0 = __co_sl(url);   // create the ticket and LoadUrl(url, this)
if (__xw0[1] == null) /* stop and add to the list */;
var r = (IVRCStringDownload)__xw0[1];
```

`this.RequestSerializationAsync()` likewise creates a ticket (if owner, adds it to the list and calls `RequestSerialization()`; if not owner, stores a failure result and returns immediately), and at the top of `OnPostSerialization`, stores the result in every ticket in the list at that time and resumes them.

VRCTween checks with a delayed event (`SendCustomEventDelayedSeconds`) that arrives at the expected end time, instead of a completion event. It looks at the list of waiters (tween, coroutine number, check time), resumes those whose `IsActive` is `false` in the order they started waiting, and reschedules those still running past their check time for the remaining time. Calls such as `h.Kill()` inside this class are rewritten into calls to methods (`__co_twkill(h)`, etc.) that schedule a check for the next frame after `h.Kill()`.

```csharp
await h.ToUniTask();
// →
VRCTweenHandle __xw0 = h;
if (__xw0.IsActive) /* stop, add to the list, and schedule a check Duration - Elapsed seconds later */;
```

No lines are added. The coroutine state machine and debug information (positions of run-time exceptions) are the same as for coroutines.
