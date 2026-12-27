# Coroutines (experimental)

English | [日本語](coroutines.ja.md)

In an UdonSharpBehaviour, you can write `yield return` in methods that return `IEnumerator` and run them with `StartCoroutine` (UdonSharp itself does not support this). The order they run in and the frame they resume on match regular Unity coroutines (only the order of resuming across behaviours can differ; see "Notes" below).

```csharp
public class Door : UdonSharpBehaviour
{
    public Transform panel;
    private Coroutine _moving;
    private bool _locked;

    public override void Interact()
    {
        if (_moving != null)
            StopCoroutine(_moving);
        _moving = StartCoroutine(Open(2f));
    }

    private IEnumerator Open(float seconds)
    {
        yield return new WaitUntil(() => !_locked);
        float t = 0f;
        while (t < seconds)
        {
            t += Time.deltaTime;
            panel.localPosition = Vector3.up * (t / seconds);
            yield return null;
        }
        yield return new WaitForSeconds(5f);
        yield return StartCoroutine(Close());
        _moving = null;
    }

    private IEnumerator Close() { /* ... */ yield break; }
}
```

What you can write:

- **Where**: instance methods of an UdonSharpBehaviour that return `IEnumerator`. Ones written in a base class, `virtual` / `override`, and generic methods also work
- **How to wait** (the value of `yield return`):
  - `null`: the next frame
  - `new WaitForSeconds(t)`: `t` seconds (`Time.time`). `new WaitForSecondsRealtime(t)`: `t` seconds (`Time.realtimeSinceStartup`)
  - `new WaitUntil(() => condition)`, `new WaitWhile(() => condition)`: write the condition as an expression lambda or a method name (`new WaitUntil(IsReady)`)
  - Child coroutines: `yield return StartCoroutine(Child())`, `yield return Child()`, or the value of a `Coroutine` that has already started. When the child finishes, the parent resumes within the same frame
  - Numbers, `bool` and strings (the next frame, as in Unity)
  - `yield break`
- Creating `WaitForSeconds` and `WaitForSecondsRealtime` in a variable or field and reusing them (`private WaitForSeconds _wait = new WaitForSeconds(0.5f);`)
- **Starting and stopping**: `StartCoroutine(Foo(a, b))`; putting the returned `Coroutine` in a variable or field and `StopCoroutine(c)`; creating one first with `IEnumerator e = Foo();` and then `StartCoroutine(e)` / `StopCoroutine(e)`; `StopAllCoroutines()`; comparing a `Coroutine` with `null`. The same coroutine can be started any number of times, separately, before it finishes
- **Starting and stopping by string**: `StartCoroutine("Foo")`, `StartCoroutine(nameof(Foo))`, `StartCoroutine("Foo", value)` (when `Foo` has one parameter; an `object` value can be passed too), `StopCoroutine("Foo")`. As in Unity, `StopCoroutine("Foo")` stops every coroutine with that name that was started by string (not ones started with `StartCoroutine(Foo())`). Write the name to start as a constant (the name to stop can be a variable). A name with no method, several methods with the same name, a wrong number of arguments, or a generic method is a compile error (a runtime error in Unity)
- **Syntax that can span a yield**: `if` / `else`, `for`, `while`, `do` (including `break` and `continue`), `foreach` (over a List, Dictionary, array or string), `switch` statements
- **Values that can span a yield**: local variables, parameters, `out var` variables, variables captured by lambdas, anonymous types, tuples, plain classes, Lists, LINQ results and so on
- Putting `Coroutine` and `IEnumerator` values in arrays, Lists, Dictionaries and fields of plain classes (`Contains`, `IndexOf` and `Remove` work too)
- `??` and `??=` on `Coroutine` and `IEnumerator` (`_c = _c ?? StartCoroutine(Foo());`, `_e ??= Foo();`), and the conditional operator for how to wait (`yield return fast ? null : new WaitForSeconds(1f);`)
- Delegates that return coroutines (`Func<IEnumerator> f = Foo; StartCoroutine(f());`), and methods that only return a coroutine value (`IEnumerator Make() => Foo(3);`)
- Default parameter values, named arguments, `params`, overloads, `[RecursiveMethod]`, and coroutines written in another file of a `partial` class
- **Coroutines in local functions** (`void Start() { IEnumerator Blink() { ... yield return null; ... } StartCoroutine(Blink()); }`). Variables from outside are shared with the outside, as in C# (even across `yield return`). `static` local functions and local functions inside `static` methods are not supported. They cannot be started by string with `StartCoroutine("Blink")` (as in Unity)
- **The state of the behaviour and GameObject** (as in Unity):
  - Disabling the behaviour (`enabled = false`) does not stop them
  - Deactivating the GameObject (including deactivating a parent) stops all of them. Activating it again does not resume them. However, if it is deactivated before Udon's `Start` has run (about 2 frames after `Instantiate` or activation), Udon does not send `OnDisable` (it drops events before `Start`), so they do not stop
  - On an inactive GameObject, a coroutine is not started; `null` is returned and the same error as Unity's is logged (the same goes for `StartCoroutine` inside `OnDisable`)
  - `Destroy` stops them
- **Timing** (as in Unity): the code up to the first `yield return` runs inside `StartCoroutine`. Within the same behaviour, coroutines that resume in the same frame resume in the order they started waiting (for the order across behaviours, see "Notes" below). Every kind of wait waits at least 1 frame

What you cannot write (compile errors):

| Form | Instead |
|---|---|
| `yield return new WaitForEndOfFrame()` | If the next frame is fine, `yield return null`. To run at the end of that frame, write it in `PostLateUpdate()` (Udon's delayed events cannot resume after rendering) |
| `yield return new WaitForFixedUpdate()` | Write work that follows physics in `FixedUpdate()` |
| `yield return` of other values (`AsyncOperation`, `CustomYieldInstruction` and so on) | Use one of the waits above |
| Putting `WaitUntil` / `WaitWhile` in a variable, or writing the condition as a block lambda (`() => { ... }`) | Write it as `yield return new WaitUntil(() => condition)` |
| Starting by a string in a variable (`StartCoroutine(name)`) | Write the name as a constant (`"Foo"`, `nameof(Foo)`), or write `StartCoroutine(Foo())` |
| Coroutines of other behaviours (`other.StartCoroutine(...)`, `StartCoroutine(other.Foo())`) | Give that behaviour a public method that starts the coroutine, and call it |
| `yield return` inside `try` / `catch` / `finally`, `using` or `lock` | Move the `yield return` outside |
| A `foreach` containing `yield return` over something other than a List, Dictionary, array or string (`foreach (Transform t in transform)`) | Put the items in an array or similar first |
| A method call or similar on the left of `??` / `??=` with `Coroutine` and `IEnumerator` (`_cs[Next()] ??= ...`) | Put it in a variable first (the left side is read twice) |
| `yield` in methods returning `IEnumerator<T>`, `IEnumerable` or `IEnumerable<T>` (`yield` for enumeration) | Return a List or similar (`IEnumerator` can only be used for coroutines) |
| `MoveNext`, `Current` and `Reset` on `IEnumerator`, and `IEnumerator`s returned by external methods (`transform.GetEnumerator()` and so on) | `IEnumerator` can only be used for coroutines |
| Coroutines in static methods, in methods of classes that are not UdonSharpBehaviours, in local functions (see above for what works), in interface methods, and in properties | Make it an instance method of an UdonSharpBehaviour |
| Entering a running coroutine again with `StartCoroutine` outside `yield return` ("Re-entering the same coroutine" below) | Write it as `yield return StartCoroutine(Foo())` |

## Re-entering the same coroutine

In UdonSharp, each method has only one set of local variables (except methods marked `[RecursiveMethod]`). Because of this, if the same coroutine is started with `StartCoroutine` while it is running (starting one runs it right away up to its first `yield return`), the outer parameters and local variables are overwritten.

```csharp
private IEnumerator Foo(int n)
{
    yield return null;
    StartCoroutine(Foo(n + 1));   // error: enters Foo while Foo is running (Foo → Foo)
    Debug.Log(n);                 // would read the overwritten n
}
```

- **At compile time**: calls within the same class (the `X` in `StartCoroutine(X())`, regular methods, and for `virtual` methods the candidate `override`s too) are followed, and if they can lead back to starting the same coroutine without going through a `yield return`, that is an error. The error message shows the path it followed (`Foo → Bar → Foo`)
- **At run time**: paths through delegates, `SendCustomEvent` or other behaviours cannot be followed at compile time. When one is found at run time, the inner start does not happen, and the error `[UdonSharpPlus] Foo : the same coroutine was started with StartCoroutine while it was running, so it was stopped (…)` is logged (in Unity the inner one runs too)
- `yield return StartCoroutine(Foo(n + 1))` and `yield return Foo(n + 1)` are safe: the parent's variables are written to its state before the child starts, and the parent returns right away. Recursive coroutines can be written in this form

## Notes

- **Order of resuming across behaviours**: waits for the next frame (`yield return null`, `WaitUntil`, `WaitWhile` and so on) are resumed together per behaviour, to reduce the delayed events that are scheduled. The order within the same behaviour is the same as Unity's, but across behaviours it can differ from Unity. For example, when A's a1 → B's b1 → A's a2 start waiting in that order in the same frame, Unity resumes a1 → b1 → a2, and this package a1 → a2 → b1 (behaviours are ordered by when each one first started waiting in the previous frame). On the VRChat client, the order of behaviours that resume in the same frame can also change from launch to launch (#230). Unity does not document the order across behaviours either
- **Order of resuming within the same frame**: the frame on which a coroutine resumes is the same as in Unity, but when a wait in seconds and a `yield return null` both resume in the same frame, the order can differ. Unity puts both waits in seconds and `yield return null` in one queue, ordered by their deadline. Also, in very rare cases, such as waiting for a finished `Coroutine` much later, the frame on which the code continues can be one frame off from Unity
  - `WaitForSeconds(0)`: the same order as `yield return null` (the same as Unity)
  - Negative values (`WaitForSeconds(-1)`; this can happen when you compute the remaining time and wait for it): Unity resumes it at the start of that frame. Here it is in the same order as `yield return null`
  - Positive values shorter than a frame (`WaitForSeconds(0.000001f)`): Unity resumes it after `yield return null`. Here it is before
- **Waits that never end** (as in Unity): NaN in `WaitForSeconds` (the same warning as Unity's is logged) and positive infinity, positive infinity in `WaitForSecondsRealtime`, waiting for your own `Coroutine`, waiting for each other, and waiting for something another coroutine is already waiting for (the same error as Unity's is logged) never resume. They keep their state until they are stopped. Note that Unity has a bug where using NaN and negative values in `WaitForSeconds` in the same play session stops every coroutine; that bug is not reproduced
- **`IEnumerator`s that are created and never started**: the state created by `IEnumerator e = Foo();` stays in the table until it is started or stopped (there is no way to know that nothing uses it any more). If you keep creating them in `Update` and so on, the table keeps growing. `StopCoroutine(Foo())` (stopping one that was just created; nothing happens in Unity either) leaves no state behind
- **`Coroutine` and `IEnumerator` values** are numbers (`int`) within that behaviour. Passing them to another behaviour means nothing. Fields of these types are not serialized, as in Unity (even public ones do not appear in the Inspector, and arrays start as `null`). `[SerializeField]` and `[UdonSynced]` on them are compile errors. Handled as `object`, they behave as numbers, so `ReferenceEquals(c, null)` and `Equals(c, null)` are false even when `c` is null, and `Debug.Log(c)` and `ToString()` print the number (use `c == null`)
- **Generated events**: `__co_frame` and `__co_sec`, used for resuming, are public because they are called by delayed events. Do not call them from outside with `SendCustomEvent` (`__co_frame` does nothing within the frame where the wait started, but `__co_sec` can resume before the deadline)
- **`OnDisable`**: to stop coroutines when the GameObject is deactivated, an `OnDisable` is generated in behaviours that use coroutines. If you wrote `OnDisable` yourself, they are stopped at its start. In classes connected by inheritance, `OnDisable` can be made `public override` (or `public virtual`) in the rewritten code (your original source is not changed)
- **Type patterns** (`x is Bullet b`) are not supported by UdonSharp or UdonSharp Plus, so they cannot be used inside coroutines either
- **Location of runtime exceptions**: runtime exceptions after a `yield return`, inside loops, in child coroutines and inside `WaitUntil` conditions are also shown at the location in your original source
- Names starting with `__co_` are used for generated members. Do not use them for your own members

## How it works

- A coroutine method becomes a state-machine method split at the points where it resumes (`while (true) { switch (__pc) { case 0: ... } }`). UdonSharp does not support `goto`, so loops containing `yield return` become moves between states. Parts without `yield return` stay as they are
- The state of each start is an `object[]` (an `int[]` header, the parameters, and the local variables that span a `yield return`). `Coroutine` and `IEnumerator` values become the number (`int`) of the state. Finished and stopped states stay in the table and are reused by the next start of the same method. Old numbers stop being found because the generation number is advanced
- Waiting becomes delayed events: `yield return null` uses `SendCustomEventDelayedFrames` (one per frame per behaviour; when it arrives, everything that started waiting by the previous frame resumes), and `WaitForSeconds` uses `SendCustomEventDelayedSeconds`. `WaitUntil`, `WaitWhile` and `WaitForSecondsRealtime` become loops that check the condition and repeat `yield return null`
- No lines are added (the head of the method stays on its line, each `yield return` is replaced on its own line, and generated members are placed on the line of the class's closing brace). The rewritten source can be seen in `Library/UdonSharpPlus/`
