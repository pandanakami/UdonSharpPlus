# Cost guide

English | [日本語](cost.ja.md)

This page lists, for each UdonSharp Plus feature, whether the rewritten code performs operations that are considered expensive in Udon (`new`, `SendCustomEvent`, `GetProgramVariable`, `SetProgramVariable`) **every time it runs**. It is not a speed benchmark. Use it to decide whether a feature is fine in code that runs every frame.

What is counted:

- **Send**: `SendCustomEvent`
- **Get**: `GetProgramVariable`
- **Set**: `SetProgramVariable`
- **new**: instructions that allocate GC-managed memory. `object[]` (plain classes, tuples, anonymous types, capture arrays, delegates), `DataList` and `DataDictionary`, other arrays (`DataToken[]`, `int[]`, etc.), and string concatenation

A capture array is the `object[]` that holds the outer variables a lambda uses (captures). `DataToken` is a struct, so creating one is not an allocation (not counted).

How it was counted: in the rewritten UASM (Udon assembly), starting at the entry of the method that contains the operation, we followed the instructions executed at run time (including those inside called methods). Code that does not run on every operation, such as initialization (field initializers) and the helper methods for `+=`/`-=`, is not counted. "Per group" means something inside a loop that repeats that many times.

"Actual allocations" is a rough measurement of the number of GC allocations and bytes for one run in the editor's Play mode (not measured in the VRChat client; some values change with the number of elements or groups). It includes allocations that do not appear as `new` instructions, such as boxing (putting a value type into a box so it can be treated as `object`).

## Compared with plain UdonSharp

UdonSharp Plus features are rewritten into code you could have written in UdonSharp. This is a rough guide to what each feature corresponds to in UdonSharp. Detailed numbers are in "Tables" below.

| Feature | In UdonSharp terms |
|---|---|
| Calling a plain class method, reading a field | Same as calling a method on the same UdonSharpBehaviour, or reading an element of an `object[]` (cheap) |
| `new` of a plain class, creating a tuple or anonymous type | One `new object[]`, plus boxing of value-type fields |
| Calling through an interface or a delegate (target is an UdonSharpBehaviour) | **Same as calling a method with arguments on another UdonSharpBehaviour once** (even when the target is itself) |
| Calling through an interface (target is a plain class) | A type comparison, then a call to a method on the same UdonSharpBehaviour |
| Creating a lambda | One `new object[]` (three if it captures outer variables) |
| List, Dictionary | Same as using `DataList` / `DataDictionary` directly (elements are just wrapped in `DataToken`) |
| LINQ, lambdas written directly in List methods | Same as a hand-written `for` loop (`ToList()` adds one `DataList` for the result) |
| `GroupBy` | The above, plus boxing of the key per group (when a group leaves the chain, also a `new object[]` and a `new DataList()` per group) |
| Operator overloads, generic methods | Same as calling a static method on the same UdonSharpBehaviour |
| UniTask async / await | Same as coroutines (`async` methods are rewritten into coroutines; see [UniTask](unitask.md)). A `UniTask<T>` that returns a value creates an `object[]` for the return value on every call, which adds allocations. `WhenAny` and `DelayFrame` allocate every frame while waiting (see "UniTask async / await" below) |
| Coroutines | One delayed-event schedule per frame per behaviour that has something waiting for the next frame, and one per `WaitForSeconds` wait. State is reused, so an `object[]` is created only when the number running at the same time grows (see "Coroutines" below) |

For the cost of calling methods on other UdonSharpBehaviours, see "Boxing and communication with other UdonSharpBehaviours" below.

## Tables

"—" means "does not". Send, Get and Set are written in this order, e.g. "1, 1, per argument". Actual allocations are for element type `int` and a List with 10 elements.

### Plain classes, interfaces

| Operation | Send, Get, Set | new | Actual allocations |
|---|---|---|---|
| `new` of a plain class | — | `object[]` 1 | 4 allocs, 116 B *1 |
| Calling a plain class method, reading or writing a field | — | — | — *1 |
| Calling through an interface (target is an UdonSharpBehaviour) | 1, 0–1, per argument *2 | — | 1 alloc, 20 B *2 |
| Calling through an interface (target is a plain class) | — | — | — |

### Lambdas, delegates

| Operation | Send, Get, Set | new | Actual allocations |
|---|---|---|---|
| Creating a lambda | — | `object[]` 1 | 1 alloc, 56 B |
| Creating a lambda (with captures) | — | `object[]` 3 | 4 allocs, 156 B |
| Calling a delegate | 1, 1, per argument *3 | — | 2 allocs, 40 B *3 |

### Tuples, anonymous types

| Operation | Send, Get, Set | new | Actual allocations |
|---|---|---|---|
| Creating a tuple | — | `object[]` 1 | 6 allocs, 164 B *1 |
| Creating an anonymous type | — | `object[]` 1 | 4 allocs, 116 B *1 |

### List, Dictionary

| Operation | Send, Get, Set | new | Actual allocations |
|---|---|---|---|
| `new List<T>()` | — | `DataList` 1 | 2 allocs, 72 B |
| List initializer (`{ 1, 2, 3 }`) | — | `DataList` 1, array 1 | 4 allocs, 280 B |
| Dictionary initializer (`{ { k, v } }`) | — | `DataDictionary` 1, arrays 2 | 6 allocs, 484 B |
| Reading and writing List / Dictionary, `foreach` over a List | — | — | — |
| `foreach` over a list of tuples (with deconstruction too) | — | — | — |
| `List.Sort((a, b) => ...)` | — | — *4 | — *4 |
| `ToArray()` | — | array 1 *4 | 1 alloc, 72 B |
| Passing a List to `string.Join` etc. | — | array 1, string 1 *4 | 12 allocs, 413 B *5 |

### LINQ, others

| Operation | Send, Get, Set | new | Actual allocations |
|---|---|---|---|
| LINQ `Where(...).ToList()` | — | `DataList` 1 *6 | 4 allocs, 424 B |
| LINQ `Select(...).Sum()` | — | — | — |
| LINQ `OrderBy(...).ToList()` | — | `DataList` 1 *6 | 5 allocs, 840 B |
| LINQ `OrderBy(...).First()` | — | — | — |
| LINQ `GroupBy(...).Count()` | — | — *7 | 3 allocs, 59 B *7 |
| Operator overloads | — | — *8 | — *8 |
| Generic methods | — | — | — |
| String concatenation (`"a" + n`) | — | string 1 | 3 allocs, 77 B *9 |

### Notes

- *1 Plain classes, tuples and anonymous types box value-type fields (`int`, etc.) when created and every time they are written (because values are stored in an `object[]`). Writing a value-type field costs 1 alloc, 20 B. Reading fields and calling methods do not allocate
- *2 Get only when there is a return value. One allocation per value-type argument or return value (measured with a method that takes no arguments and returns `int`)
- *3 Set increases by one when the lambda captures. Allocations are boxing for passing arguments and the return value (see "Calling delegates" below). A delegate combined with `+=` repeats Send, Get and Set for each combined method, but allocates about 5 times per call (see "Calling delegates" below)
- *4 The array has the size of the element count (`int[]` etc. for `ToArray()`, `string[]` for `string.Join`). The work arrays of `List.Sort` (two `DataToken[]`) are reused per call site. They start with 16 slots and are recreated at double size only when more elements are sorted. Inside a plain class method (UdonSharp cannot use static fields), two arrays of the element count are created on every call (2 allocs, 544 B for 10 elements)
- *5 Includes turning each element into a string
- *6 The result List. Work `DataList`s for sorting etc. are reused, so they are not created on every call. Actual allocations include the growth of the result List
- *7 With 3 groups. Allocations are boxing of value-type (`int`, etc.) keys and grow with the number of groups. The group containers (`object[]` and the element `DataList`) are reused per call site when groups do not leave the chain (when they are only aggregated). When groups leave the chain (`ToList()`, `First()`, receiving groups in `foreach`, storing a group in a variable or passing it to another method inside a lambda, etc.) and inside plain class methods, they are created per group on every call (30 allocs, 1268 B with 3 groups)
- *8 When the operator method does `new` (e.g. `a + b` creates a new class value), that cost (same as `new` of a plain class) is added
- *9 Includes boxing of `n`

## What is already optimized

The following are rewritten to be cheap without anything on your side. You don't need to avoid LINQ or lambdas more than necessary.

- **Lambdas written directly in LINQ or List methods are not turned into delegates.** Lambdas written in `Where(x => ...)`, `Select`, `Any`, `Count`, `First`, `List.ForEach`, `List.Exists`, etc. are embedded as-is in the loop of the rewritten method. No delegate value and no `SendCustomEvent`. The same holds for block lambdas (`{ ... return ...; }`) and passing a method name (`Where(IsBig)`) (Send, Get and Set are 0, and no extra allocations).
- **Even when a LINQ lambda captures variables, no capture array (`object[]`) is created.** Captured variables are received as arguments of the rewritten method (`ref` for those that are written). A delegate lambda that captures creates three `object[]`, but a lambda written in LINQ creates none.
- **LINQ chains are merged into one loop.** `Where(...).Select(...).ToList()` does not create intermediate Lists per method; there is only the single result List (and DataTokens).
- **LINQ that reduces to a single value does not allocate.** `Any`, `Count`, `First` and `Sum` create neither Lists nor DataTokens (verified by tests).
- **`foreach` over a List does not create an enumerator.** It becomes an index loop. Iterating a list of tuples (including deconstruction with `foreach (var (a, b) in list)`) only reads elements and does not allocate (a tuple creates one `object[]` when it is created).
- **Lambdas written directly in `List.Sort` are not turned into delegates either.** They are embedded in the comparison of the generated sort (a stable merge sort), so there are no allocations per comparison (unless the lambda body creates something).
- **Calls through an interface with 4 or more implementing plain classes are dispatched with a `switch` on the type number (a jump table, which looks up the target directly from the number).** Type names are not compared one by one, so the call cost does not grow with the number of classes.
- **Plain class method calls, field reads and writes, operators and generics use neither `SendCustomEvent` nor dynamic allocation.**

### Expensive patterns and cheaper alternatives

- **Passing a delegate variable such as a `Func` to LINQ (`Select(f)`) becomes a delegate call.** Send 1, Get 1, Set 2, with 2 allocs, 40 B per call (see "Calling delegates" under "Actual allocations" below). This is because a passed variable is rewritten into a lambda `x => call the delegate(x)`, and that lambda is embedded in the loop. **A delegate call happens for every element of the loop.** The numbers are for one call, so 100 elements mean 100 times that (100–200 each of Send, Get and Set). Writing a lambda or a method name directly as the LINQ argument removes the delegate call and makes it cheap.
- **A delegate lambda that captures variables creates three `object[]`.** In code that runs every frame, passing the values as arguments is cheaper.
- **The work arrays for `List.Sort` are reused.** Inside `UdonSharpBehaviour` methods there are no per-call allocations. Inside plain class methods, two arrays (`DataToken[]`) of the element count are created on every call.
- **Passing a `Comparison` variable to `List.Sort` (`list.Sort(cmp)`) makes every comparison a delegate call.** Each costs Send 1, Get 1, Set 3 and about the same allocations as a delegate call, and there are about n log n comparisons for n elements. Writing a lambda or a method name directly removes the delegate calls.
- **`GroupBy` creates an `object[]` and a `DataList` per group on every call when groups leave the chain.** These are the group containers. If you only aggregate groups and turn the result into non-group values, as in `list.GroupBy(...).Select(g => new { g.Key, N = g.Count() })`, the containers are reused and it is cheaper. Inside the lambda, use the group only for `g.Key`, LINQ on `g` (`g.Count()`, `g.Sum(...)`, `g.ToList()`, etc.) and arguments of `string.Join`. The work `DataList` for `OrderBy` sorting is reused, so `OrderBy` adds only the result List of `ToList()`.

## Actual allocations

### Boxing and communication with other UdonSharpBehaviours

Treating a value type such as `int`, `float`, `bool` or `Vector3` as `object` creates a container (box) on the heap for one value and copies the value into it (boxing). The box becomes garbage as soon as it is no longer used. Reference types such as `string`, arrays, `object[]` (plain classes, tuples, anonymous types) and `DataList` just point at the same thing when treated as `object`, so there is no allocation.

`SetProgramVariable` and `GetProgramVariable`, which read and write variables of other UdonSharpBehaviours, can only pass values as `object`. So every value-type value passed or received is boxed once.

- **This is not specific to UdonSharp Plus; UdonSharp is the same.** When UdonSharp calls a method with arguments on another UdonSharpBehaviour (`other.Add(5)`), it passes each argument with `SetProgramVariable`, calls with `SendCustomEvent`, and reads the return value with `GetProgramVariable`. For `int Add(int)`, each call allocates twice
- `SendCustomEvent` itself does not allocate
- Method calls within the same UdonSharpBehaviour copy directly into variables, so no boxing
- UdonSharp Plus calls through interfaces and delegate calls do this passing too when the target is an UdonSharpBehaviour (see "Calling delegates" below)

### Known facts

- **Creating a `DataToken` is not an allocation.** Even though LINQ creates a `DataToken` per element, allocations do not increase (`OrderBy(...).First()` is 0)
- **LINQ work `DataList`s (sorting for `OrderBy`, the group list for `GroupBy`) are reused rather than created on every call.** What remains is the result List (`ToList()`), boxing of `GroupBy` keys, and per-group containers when groups leave the chain
- **Plain classes, tuples and anonymous types box value-type (`int`, etc.) fields when created and every time they are written.** This is because values are stored in an `object[]`. Reading fields and calling methods allocate 0

### Calling delegates

Calling a delegate once does not pass through any `new` instruction, but allocates 2 times, 40 B. This is boxing for passing arguments and the return value (`SetProgramVariable`, `GetProgramVariable`).

- So that calling a delegate of the same type from inside a callback (a nested call) does not break, some of the call helper methods have `[RecursiveMethod]`. Each time such a method calls another method, UdonSharp pushes local variables onto an `object[]` for saving, boxing value types. When there is one target (the usual case), the code is rewritten so that only references are saved, so there is no such allocation. When nesting gets deep and the save `object[]` runs out, it is recreated (`new object[]`)
- Lambdas created inside plain classes and delegates to plain class methods are dispatched and called directly without Send, Get or Set. No allocations (0 for `Func<int, int>`)
- A delegate that combines several methods with `+=` repeats Send and Set for each combined method (Get only for the return value of the last method). Allocations were 5 times, 171 B per call regardless of the number of combined methods (`Func<int, int>`; 4 times without a return value). This is for bundling the arguments and the loop index into an `object[]` and an `int[]` once per call, so that nested calls do not break them

In code that runs every frame, writing a lambda or a method name directly in LINQ or `List` methods (not making it a delegate) removes the delegate calls.

### Coroutines

Operations on coroutines (see [Coroutines](coroutines.md)). Send, Get and Set are not used (waiting is done by scheduling delayed events). Actual allocations are measured the same way as above, with the state table and wait queues already large enough (after running the same operation once).

| Operation | new | Actual allocations |
|---|---|---|
| Starting one that finishes before the first `yield return` (no arguments) | — | — |
| Same (two `int` arguments) | — | 2 allocs, 40 B (boxing of arguments) |
| Starting one that waits with `yield return null` | — | — (only the "next-frame schedule" below) |
| Its resumption | — | — |
| Has an `int` variable that lives across `yield return` (and one `int` argument) | — | 2 allocs, 40 B (boxing of argument and variable) |
| Starting a `WaitForSeconds` wait | — | 1 alloc, 72 B (delayed-event schedule) |
| Starting a `WaitUntil` wait, frames that recheck the condition | — | — (only the "next-frame schedule" below) |
| Starting a wait on a child coroutine (the child does `yield return null`) | — | — (same) |
| **Next-frame schedule**: the behaviour has one or more things waiting for the next frame (`yield return null`, `WaitUntil`, `WaitWhile`, etc.) | — | Once per frame per behaviour, 72 B (regardless of the number of waiting coroutines) |
| Start that uses the return value (`c = StartCoroutine(...)`) | — | Same as a start that doesn't use it |
| `StopCoroutine`, `StopCoroutine(Foo())` | — | — |
| Start with no reusable state (when more instances of that method run at the same time than ever before) | `object[]`, `int[]` 1 each | 2 allocs, 146 B more than above |

- **Scheduling delayed events** (`SendCustomEventDelayedFrames`, `SendCustomEventDelayedSeconds`) allocates once per schedule in Udon. The next-frame schedule is merged into once per frame per behaviour (in exchange, the resume order across behaviours can differ from Unity; see "Caveats" in [Coroutines](coroutines.md)). Seconds are scheduled once per `WaitForSeconds` wait
- **Stops that scan all states**: `StopAllCoroutines()`, `StopCoroutine("name")` (string) and stopping when the `GameObject` becomes inactive scan all states up to the maximum number that behaviour has ever run at once (the state table never shrinks, so it stays at that size after they finish). No allocations. The time per call is proportional to that maximum (measured in Play mode in the Unity editor; per call: about 10 µs for 10, about 0.1 ms for 100, about 1 ms for 1000; `StopCoroutine("name")` is about 10% more). Up to a few dozen running at once, it is not a problem. If one behaviour runs hundreds or more at once, watch how often you call these stops
- Reading value types back out of an `object[]` (restoring arguments and variables on resume) does not allocate. Putting them in (boxing) costs 1 alloc, 20 B per `int`
- The state table and wait queue arrays are doubled only when they run out

### UniTask async / await

Operations on [UniTask](unitask.md). These are rewritten into coroutines, so they are measured the same way as "Coroutines" above (values after running the same operation once, the total of 1000 runs converted to per run). The waiting side resumes in the next frame, so allocations are split between "the calling frame" and "the resume frame".

| Operation | Actual allocations |
|---|---|
| Calling an `async` that returns no value (`Foo();`), `await Foo();`, `await UniTask.Yield();` | — (same as coroutines; only the "next-frame schedule" above) |
| `int v = await Zero();` (`UniTask<int>`, no arguments), `await Zero();` (discarding the value) | 2–3 allocs in total, about 90 B (the return-value slot `object[1]`, boxing of the return value) |
| `int v = await Add(1, 2);` (`UniTask<int>`, two `int` arguments) | 4 allocs in total, about 105 B (the above plus 2 allocs, 40 B for boxing the arguments) |
| `await UniTask.WhenAll(A(), B());` (children wait once on `Yield`) | 3 allocs in total, about 65 B (including starting and resuming the children) |
| **Every frame while waiting**: `UniTask.DelayFrame(n)`, `UniTask.Delay(...)` | 1 alloc, about 20 B per waiter (boxing of the countdown variable) |
| **Every frame while waiting**: `UniTask.WhenAny(A(), B())` | 2 allocs, about 40 B per waiting `WhenAny` (boxing of the index that watches the children; children such as `DelayFrame` above are counted separately) |
| **`CancellationToken`**: `new CancellationTokenSource()`, `new CancellationTokenSource(time)` | 2 allocs (its own state `int[2]` (the cancel flag and the `CancelAfter` deadline) and the `int[][]` holding it (lists parent states when linked)). About 32 B back when it was a single `int[1]`. `Cancel()` and `CancelAfter()` do not allocate |
| **`CancellationToken`**: `CreateLinkedTokenSource(…)` | The 2 allocs above, plus 1 for each token you created that is linked (a re-built `int[][]`). Tokens that never cancel (`destroyCancellationToken`, etc.) cost nothing. Each check for cancellation also looks at the linked states (one helper call and a loop over the linked count) |
| **Every frame while waiting**: `Delay`, `Yield`, `DelayFrame`, `WaitUntil`, `WaitWhile` with a token | About 1 alloc, about 26 B per waiter (to check for cancellation every frame; with 1000, about 1100 allocs, about 26 KB per frame. `Delay` without a token has no per-frame allocations) |
| **Every frame while waiting**: `X.ToUniTask(token)`, `LoadStringAsync(url, token)`, `RequestSerializationAsync(token)` with a token | Same shape as `Yield` with a token (checks completion and cancellation every frame). Without a token, or with a token that never cancels, they resume on the completion event, so no per-frame allocations |

- The allocations of `UniTask<T>` are only the return-value slot `object[1]` and boxing of the return value and arguments (they match the `new` and boxing in the rewritten UASM). Udon's variable copy (`UdonHeap.CopyHeapVariable`), when the source is `object`, `object[]`, etc., allocates a new box via reflection if the box type held by the destination variable differs from the source (2 allocs, about 64 B each time). If the variable for the return-value slot alternately receives the result of `new object[]` (an `object[]` box) and the result of a cast (an `object` box), it allocates every time, so the helper that creates the slot (`__co_h`) returns the value passed through a cast (an `object` box) to keep them the same. Initializing array locals at the top of a coroutine with `null` instead of `default(T)` is for the same reason. In code that calls a `UniTask<T>` hundreds of times per second or more, changing it to an `async` that returns no value and storing the result in a field is cheaper
- Per-frame allocations while waiting are proportional to the number of waiters (with 1000, about 1000 allocs, 20 KB per frame for `DelayFrame` and about 2000 allocs, 40 KB for `WhenAny`). `Delay` costs only the one schedule (about 76 B)
- **Resume order of seconds-waits, and allocations in heavy frames**: seconds-waits (`WaitForSeconds`, `Delay`) are kept in a binary heap ordered by deadline (equal deadlines in start order), so the instructions per resume are proportional to the logarithm of the number of waiters (#222. Previously the array was searched and compacted in proportion to the number of waiters, so with 1000 waiting at once the resume frame took about 690 ms and also allocated about 5300 times, about 330 KB. Now it takes about 37 ms and those allocations are gone. 300 went from about 80 ms to about 20 ms). Separately, when a frame runs a lot of Udon work, about 5000–5300 allocs, about 300–330 KB occasionally appear in one frame (measured in Play mode in the Unity editor). The measurement ran a loop of array reads and writes k times every frame (k = 1000 takes about 0.7 ms). With k of 1000 or less (100, 10 and 1 too), it never appeared over 3000 frames (up to 3 million in total). With 2000 it appeared once in 1600 frames, 3 times with 3000, 7 times with 5000, 10 times with 7000, and about every 79 frames with 10000. What matters is the amount per frame, not the total. With the same amount per frame, splitting heavy work with `await UniTask.Yield()` makes no difference (running 1 million at once and running 10000 at a time 100 times both trigger it if a frame does 10000). Keeping the amount per frame at about 1000 (about 1 ms) or less avoids it. Plain UdonSharp code without UdonSharp Plus features (calling itself again with `SendCustomEventDelayedSeconds` / `SendCustomEventDelayedFrames` and running the same loop each time) shows it at the same amount and interval (about every 80 frames with 10000). The cause is unknown (we believe it is on the Udon or editor side, unrelated to UdonSharp Plus code; not checked in the VRChat client)

#### Number of Udon instructions that cause GC

We inspected the rewritten UASM (Udon assembly) for each operation and counted the instructions that cause GC allocations. "Measured" uses the same method as the table above (Play mode in the editor, the second batch of 1000, per run).

Counted instructions:

- **new**: `new object[]`, `new int[]`, etc. (EXTERN `__ctor__`)
- **Boxing**: putting value types such as `int` into an `object[]` (to carry values across waits and resumes)
- **Event schedules**: `SendCustomEventDelayedFrames`, `SendCustomEventDelayedSeconds` (Udon allocates per schedule)
- **Box swaps**: allocations in Udon's variable copy because the destination box type differs from the source (explained above)
- `GetProgramVariable`, `SetProgramVariable` and `SendCustomEvent` (calls to itself) are not used by any operation (0). There are no copies from typed null constants either (verified by tests)

| Operation | new | Boxing | Event schedules | Measured |
|---|---|---|---|---|
| `await UniTask.Yield()`, `NextFrame()`, `WaitUntil`, `WaitWhile` | — | — | The behaviour's shared "next-frame schedule" for each waited frame | No allocations while waiting (1000 `WaitUntil`s waiting, 0 allocs every frame) |
| `await UniTask.DelayFrame(n)` | — | **1 per waited frame** (the countdown variable) | Same as above | 1 alloc, about 20 B per frame while waiting (per waiter) |
| `await UniTask.Delay(milliseconds)`, `Delay(TimeSpan)` | — | — | 1 `SendCustomEventDelayedSeconds` per wait | 1 schedule, about 76 B. Resuming (running `__co_sec`) has no per-waiter allocations (even with 1000 waiting at once; see the note below) |
| `await UniTask.WhenAll(A(), B())` (two without values) | — | 3 (2 at start, 1 at resume) | A next-frame schedule per child wait | 3 allocs in total, about 65 B |
| `await UniTask.WhenAny(A(), B())` (two without values) | — | **2 per frame until one finishes** (child indexes) | Same as above | 2 allocs, about 40 B per frame while waiting (per waiting `WhenAny`) |
| Calling an `async` that returns `UniTask<T>` once | 1 (the return-value slot `object[1]`) | 1 for the return value, 1 per argument such as `int` | Per child wait | About 87 B, 2.3 allocs for `await Zero()`; about 104 B, 4.0 allocs for `await Add(1, 2)` |
| `var (a, b) = await UniTask.WhenAll(Add(1, 2), Add(3, 4))` (two `UniTask<int>`) | Slots 2, tuple 1 | `WhenAll` itself 3, arguments 4, return values 2, tuple 5 | Per child wait | About 17 allocs, about 429 B |
| `var (i, r1, r2) = await UniTask.WhenAny(Add(1, 2), Add(3, 4))` (same) | Slots 2, tuple 1 | `WhenAny` itself 2 per frame, arguments 4, return values 2, tuple 7 | Per child wait | About 18 allocs, about 470 B (when the children finish in one frame) |

- For the forms that receive tuples too, the total of counted instructions (about 17 for `WhenAll`, about 18 for `WhenAny`) matches the measurement. The temporaries that receive tuples are not carried across `yield`, so they are initialized as `default(object[])` (the same `object[]` box as the result of `new` and constructors, so no box swap). Arrays carried across `yield` (such as return-value slots) are restored with a cast (an `object` box) on resume, so they are initialized with `null` (an `object` box)
- The runtime helpers (shared by all operations) also contain allocating instructions. Only when more run at the same time than ever before are `new object[]` and `new int[]` executed (`__co_alloc`, the state table). When the number of waiters grows, `new int[]` for the wait queues runs (things waiting for the next frame, and things waiting for seconds). The next-frame schedule is once per frame per behaviour

## How to read this

- **Numbers are the instructions executed when running the operation once.** Instructions in a loop ("per group") repeat that many times. Paths taken only on errors are not counted.
- **For delegate calls, Send, Get and Set inside helper methods are included.** A helper method appears only once per program, but its Send, Get and Set run on every call.
- **"—" means "does not".** Plain class method calls, field reads and writes, operators and generics only read and write `object[]` elements and use UdonSharp's own method calls (jumps), with no Send, Get, Set or `new`.
- **Difference from calls between UdonSharpBehaviours:** calls through interfaces and delegate calls use `SendCustomEvent`, `GetProgramVariable` and `SetProgramVariable` when the target is an UdonSharpBehaviour. This costs the same as calling a method on another UdonSharpBehaviour with `SendCustomEvent` in UdonSharp (when the target is a plain class, a type check and a method call are enough).
- The tests in `Tests/Editor/CostTests.cs` pin the number of instructions in the rewritten code (including code that does not run on every operation, such as the `+=`/`-=` helper methods). This table recounts only what runs on every operation (Redmine #169). When a rewrite change increases or decreases the numbers, update the tests and this table together.
