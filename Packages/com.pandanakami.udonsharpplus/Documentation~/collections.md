# List / Dictionary, lambdas and LINQ (experimental)

English | [日本語](collections.ja.md)

`List<T>` and `Dictionary<TKey, TValue>`, and the lambdas and LINQ that use them.

## List / Dictionary

When you write `List<T>` and `Dictionary<TKey, TValue>`, they run on Udon's `DataList` / `DataDictionary` internally. Elements are converted to and from `DataToken` with the declared type.

```csharp
private List<int> _scores = new List<int> { 1, 2, 3 };
private Dictionary<string, Bullet> _bullets = new Dictionary<string, Bullet>();
private List<Bullet> _bulletList = new List<Bullet>();

_scores.Add(4);
_scores[0] += 10;
foreach (int s in _scores) { ... }

if (_bullets.TryGetValue("a", out Bullet b)) { ... }
foreach (var kv in _bullets) Debug.Log(kv.Key + kv.Value.damage);
```

What you can write:

- Element types: numeric types, `bool`, `string`, enums, value types such as `Vector3`, UnityEngine.Object, plain classes, interfaces, nested Lists / Dictionaries
- Creating them: `new List<T>()`, collection initializers (`{ 1, 2 }`, `{ { "a", 1 } }`, `{ ["a"] = 1 }`), copies from a List or array, copies from a Dictionary (`new Dictionary<K, V>(other)`). A capacity (`new List<int>(10)`) can be written but is ignored. Comparers (`StringComparer.Ordinal` and so on) are not supported
- List: the indexer (reading and writing, `+=`, `++`), `Count`, `Add`, `Insert`, `Remove`, `RemoveAt`, `RemoveRange`, `Contains`, `IndexOf`, `LastIndexOf`, `Clear`, `Sort()`, `Reverse()`, `AddRange`, `InsertRange`, `GetRange`, `ToArray`
- Dictionary: the indexer (reading and writing, `+=`, `++`), `Count`, `Add`, `Remove`, `ContainsKey`, `ContainsValue`, `TryGetValue`, `Clear`
- `foreach`: over a List, a Dictionary (`kv.Key` / `kv.Value`), `dict.Keys` and `dict.Values`. `kv` can also be put in a variable, passed to a method, used inside a lambda and so on ("KeyValuePair" below)
- `KeyValuePair<K, V>` (variables, parameters, return values, List elements, `new KeyValuePair<K, V>(k, v)`, `.Key` / `.Value`)
- Field initializers, and method parameters and return values (including interface methods)
- `using` aliases (write `using IntList = List<int>;` and then `IntList xs = new IntList();`)
- List methods that take lambdas: `Find`, `FindLast`, `FindIndex`, `FindLastIndex` (both including the forms with a start and count), `FindAll`, `ConvertAll`, `Exists`, `TrueForAll`, `RemoveAll`, `ForEach`, `Sort(Comparison)` ("Lambdas" below)

What you cannot write (compile errors):

- Serializing and syncing fields of List / Dictionary types (public, `[SerializeField]`, `[UdonSynced]`). Make them private
- LINQ methods that are not supported ("LINQ" below)
- Treating them as `IEnumerable<T>` and so on (`IEnumerable<int> a = list;` and so on; "IEnumerable" below), `GetEnumerator()`, `?.`
- Deconstruction in `foreach (var (k, v) in dict)` (deconstructing `KeyValuePair` is not supported. Deconstructing [tuples](tuples.md) works. Use `kv.Key` / `kv.Value`)
- Using `Keys` / `Values` for anything other than `foreach`, `.Count` and LINQ
- Using the value of an assignment to an element as an expression (`x = list[0] = 1`). Writing anything other than a variable, field or constant as the target or index of compound assignment and increment (`Get()[0] += 1`, nested `nested[0][1] += 1`). Put it in a variable first (`List<int> row = nested[0]; row[1] += 1;`). A plain assignment to a nested element (`nested[0][1] = 1`) can be written
- Using `TryGetValue` in the condition of a loop

Notes:

- When you write `DataList` / `DataDictionary` directly, they stay as UdonSharp handles them (`foreach` cannot be used)
- Do not change a List / Dictionary in the middle of a `foreach` over it (in C# this throws `InvalidOperationException`). Udon does not detect it, and the loop runs as many times as there were elements at the start. Elements added to a List are not visited, and Remove / Clear reads out of range and causes an Udon runtime exception
- Reading a key that does not exist with the indexer causes an Udon runtime exception, not C#'s `KeyNotFoundException`
- The order of `foreach` and LINQ over a `Dictionary` is the order of `DataDictionary`'s `GetKeys()` (it is not always the same as a C# `Dictionary`)

### Lambdas

You can write lambdas directly as arguments of the List methods above and of LINQ. The loop and the body of the lambda go into a method generated for each call. You can also put a lambda in a variable of `Func`, `Predicate` and so on first and pass that ([Delegates](delegates.md)).

```csharp
int limit = 4;
Bullet hit = _bulletList.Find(b => b.damage > limit);
int total = 0;
_scores.ForEach(s => total += s);
_scores.Sort((a, b) => b - a);
```

- Lambdas can read and write local variables and parameters (a lambda using a variable from outside is called capturing). As in C#, writes are visible in the captured variable right after the call. Fields can be read and written as they are
- The body can be an expression (`x => x > 0`) or a block (`x => { ... }`). You can also pass a method name (`_scores.Exists(IsOdd)`)
- Variables, fields and parameters of `Func`, `Predicate`, `Comparison` and `Action` can be passed too (`_scores.Exists(isOdd)`, `_scores.Sort(compare)`; [Delegates](delegates.md))
- The expression body of a lambda with no return value (`ForEach` and so on) can assign to or increment fields and properties of plain classes and elements of Lists / Dictionaries (`_enemies.ForEach(e => e.hp -= 1)`, `_names.ForEach(n => _counts[n]++)`)
- `Sort(Comparison)` is a stable sort (merge sort) (C#'s `List.Sort` is not guaranteed to be stable). The working array is a field for each call site that is reused (16 elements at first, made larger only when it is not enough). Inside methods of plain classes (UdonSharp cannot use static fields), it is created each time
- An out-of-range argument to `FindIndex(start, count, match)` and so on causes an Udon runtime exception or a not-found result (-1), not C#'s `ArgumentOutOfRangeException`
- Compile errors and runtime exceptions inside a lambda are shown at the location of the original lambda

What you cannot write (compile errors):

- Lambdas as arguments of other .NET methods (`Array.Exists(arr, x => x > 0)` and so on)
- Passing a `Converter` variable to `ConvertAll` (write a lambda or method name directly)
- Calling List methods that take lambdas inside field initializers
- Lambdas that capture and write local variables and parameters inside a method marked `[RecursiveMethod]`. Captured variables are passed to the generated method as `ref` parameters, but UdonSharp does not support calling methods with `ref` parameters inside `[RecursiveMethod]`, so this is an UdonSharp error (`U# does not yet support calling user methods with ref/out parameters from methods marked with RecursiveMethod`). Lambdas that only read work

### KeyValuePair

`KeyValuePair<K, V>` becomes an `object[]` in the same shape as a plain class (the type name first, then the key and value). `Key` / `Value` are read-only, so it can be used the same way as the value-type `KeyValuePair`.

```csharp
foreach (var kv in _scoreTable)  // Dictionary<string, int>
{
    if (IsHigh(kv))            // pass it to a method that takes a KeyValuePair<string, int>
        _picked.Add(kv);       // put it in a List<KeyValuePair<string, int>>
}
var best = _scoreTable.OrderByDescending(kv => kv.Value).First();   // take it out of LINQ
Debug.Log(best.Key + best.Value);
```

- In `foreach (var kv in dict)` and in LINQ, no `object[]` is created as long as only `kv.Key` / `kv.Value` are used (they are rewritten to the key and `dict[key]`). It is created only where `kv` itself is used, such as putting it in a variable or passing it to a method
- Each use of `kv` itself creates a new `object[]`, so comparing with `Equals` compares whether they are the same instance (compare with `.Key` / `.Value`)

## LINQ

You can use LINQ methods on Lists, arrays and Dictionaries (including `dict.Keys` / `dict.Values`) (`using System.Linq;`). A chain of calls is merged into one generated method with a single loop.

```csharp
List<string> alive = _enemies.Where(e => e.hp > 0).Select(e => e.name).ToList();
int total = _scores.Sum();
bool any = _items.Any(i => i.price > limit);
var big = _scores.Where(s => s >= 50);   // received with var, it is a DataList (holding the resulting list)
foreach (int s in big) { ... }
```

What you can write:

- `Where`, `Select`, `SelectMany`, `OrderBy` / `OrderByDescending` / `ThenBy` / `ThenByDescending`, `Distinct`, `Skip`, `Take`, `SkipWhile`, `TakeWhile`, `Reverse`, `Concat`, `Append`, `Prepend` (they can be chained)
- `ToList`, `ToArray`, `ToDictionary`, `Any`, `All`, `Count`, `First`, `FirstOrDefault`, `Last`, `LastOrDefault`, `Single`, `SingleOrDefault`, `ElementAt`, `ElementAtOrDefault`, `Contains`
- `Sum`, `Min`, `Max`, `Average` (`int`, `long`, `float`, `double`), `Aggregate` (`Aggregate((a, b) => ...)` and the form with a seed, `Aggregate(seed, (a, x) => ...)`)
- Lambdas with an index (`Select((x, i) => ...)`, `Where((x, i) => ...)`, and `SelectMany`, `TakeWhile` and `SkipWhile` too). The index is the position of the element as it arrives at that method
- `SelectMany`: the lambda that returns a collection returns a List, an array or a LINQ result (`SelectMany(b => b.items)`, `SelectMany(b => b.items.Where(...))`, a method name). The form with a lambda that builds the result (`SelectMany(b => b.items, (b, i) => ...)`) works too
- Starting from `Enumerable.Range(start, count)`, `Enumerable.Repeat(value, count)` and `Enumerable.Empty<T>()` (they can also be received with `var` and iterated with `foreach`)
- Passing Lists and LINQ results directly to `IEnumerable<T>` parameters of external methods (`string.Join(",", list.Select(...))`, `string.Join(",", list)`, `string.Concat(...)`). They are turned into an array internally before being passed. The elements of `string.Join` and `string.Concat` can be strings and value types such as numbers (not `enum`s). Arrays of numbers and so on can be passed too (`string.Join(",", intArray)`). Passing a null List causes a runtime exception at the line where it is passed, as in C#
- Conditions and conversions can be passed as lambdas or method names (`Any(x => x > 0)`, `Where(IsOdd)`). Lambdas can read and write captured variables (the same as "Lambdas" above)
- Receiving the result with `var`, and continuing it with `foreach` or more LINQ
- Elements of a Dictionary (`KeyValuePair`): lambdas can use `kv.Key` / `kv.Value`. A `KeyValuePair` can also be taken out with `First()` or `ToList()` ("KeyValuePair" above). `ToDictionary(kv => kv.Key, kv => kv.Value)` turns them back into a Dictionary
- The static form `Enumerable.Where(list, f)`
- `GroupBy(x => key)` and `GroupBy(x => key, x => element)`: a group supports `g.Key`, LINQ on the group (`g.Count()`, `g.Sum(...)`, `g.Select(...)`, `g.ToList()` and so on), `foreach (var x in g)`, `string.Join(",", g)`, and `SelectMany(g => g)`. The order of the groups and the order within a group are the order of first appearance, as in C#. Aggregates can be received in anonymous types (`list.GroupBy(x => x.team).Select(g => new { g.Key, N = g.Count(), Total = g.Sum(x => x.score) })`). Keys can be numbers, strings (including null), bool, char, enums, and class references (compared by whether they are the same instance, as in C#). For float and double keys, as in C#, NaN forms one group and +0 and -0 are the same group. You can also write the type `IGrouping<K, T>` and put groups in variables, parameters, return values and fields. LINQ can follow a group taken out with `First()` and so on (`list.GroupBy(x => x % 2).First().Sum()`). When the groups do not leave the chain (for example, when `Select` aggregates them into values that are not groups), the containers for the groups are fields for each call site that are reused (inside methods of plain classes they are created each time; which forms reuse them is in [cost.md](cost.md))

LINQ is not deferred. The result is built when it is called:

- `Where` / `Select` / `Distinct` / `Skip` / `Take` pass elements one at a time to the next step, so no intermediate lists are created. `First` / `Any` / `Take` and so on stop as soon as they have what they need, as in C#, and lambdas are called the same number of times as in C#
- `Reverse`, `Concat`, `Append` and `Prepend` collect the values so far before passing them on. What differs from C# is only how many times lambdas are called, in forms that stop early after them (`list.Select(f).Concat(other).First()` and so on): C# calls only as many as needed, and here the earlier methods are called for every element
- `OrderBy` collects the values so far and their keys, then sorts. The place where they are collected (and the values `Distinct` has seen) is a field for each call site that is reused. Inside methods of plain classes (UdonSharp cannot use static fields), it is created each time
- Sorting is stable (as with C#'s `OrderBy`). Keys are computed once per element. String keys are compared with `string.Compare` (a culture-sensitive comparison, the same as C#'s default)
- When the result is received with `var`, `ToList()` and `ToArray()` create a new list or array every time
- Results differ from C# only when you keep a query in a variable and use it later. If you write it in one expression and use it right away, there is no difference
  - Changes made to the source List between putting the query in a variable and using it are not included in the result (in C# they are)
  - When the same query is used twice, the second use still gives the first result (in C# it is computed again each time it is used)

```csharp
var big = list.Where(x => x > 1);
list.Add(10);
int n = big.Count();   // C# counts the 10 too. Here it counts the result from when Where was called
```

What you cannot write (compile errors):

- Methods other than the ones above, such as `Join`, `Zip`, `Union` / `Except` / `Intersect` and `ToLookup`
- The forms of `GroupBy` with a lambda that builds the result (`GroupBy(x => k, (k, xs) => ...)`) or with a comparer. Anonymous types, tuples and structs (`Vector3` and so on) as keys (C# compares keys by value, but here it would be a reference comparison); use a member such as a number as the key. Treating a group as a type such as `IEnumerable<T>`, and methods of groups such as `GetEnumerator()` and `ToString()` (use `Key`, `foreach`, LINQ and `ToList()`)
- Query syntax (`from x in list where x > 0 select x`). Write it in method form (`list.Where(x => x > 0)`)
- Forms that take a comparer (`IComparer` / `IEqualityComparer`), and sorting by keys other than numbers, strings, bool, char and enums
- A comparer for `Contains`, `Sum` / `Min` / `Max` / `Average` on anything other than numbers, and `Aggregate` with a lambda that converts the result (3 arguments)
- `SelectMany` where the collection is a string or an external `IEnumerable`, or where a lambda with a `{ ... }` body returns an array. `Concat`, `Append` and `Prepend` on elements of a Dictionary (`KeyValuePair`)
- `Contains` on elements of a Dictionary (`KeyValuePair`) (use `ContainsKey` and so on)
- Putting LINQ results in variables, fields, parameters and return values of type `IEnumerable<T>`, and passing them directly to `IEnumerable<T>` parameters of methods you wrote. Receive them with `var`, or use `ToList()` / `ToArray()` ("IEnumerable" below)
- LINQ inside field initializers

Notes:

- `First` / `Last` / `Single` / `Min` / `Max` / `Average` / `Aggregate` (without a seed) with no elements, `Single` / `SingleOrDefault` with two or more elements, `ElementAt` out of range, `Enumerable.Range` / `Repeat` with a negative count, `Enumerable.Range` whose last value exceeds the range of `int`, and `ToDictionary` with duplicate keys log an error instead of the C# exception, and cause an Udon runtime exception
- `Distinct` compares references such as plain classes by whether they are the same instance (the same as C#'s default). For elements of a Dictionary, the keys never overlap, so it does nothing
- `Contains` compares with `==`

## IEnumerable

`IEnumerable<T>` is not supported. Udon has no way to iterate an `IEnumerable` (`GetEnumerator` / `MoveNext` / `Current`), and Lists and Dictionaries become `DataList` / `DataDictionary` internally. `IEnumerator` (the non-generic one) can only be used for [coroutines](coroutines.md).

- Treating Lists, Dictionaries and LINQ results as interface types such as `IEnumerable<T>` is a compile error (initializing variables and fields, assignments, arguments, return values). Receive them with `var`, or use `ToList()` / `ToArray()`

  ```csharp
  IEnumerable<int> a = new List<int>();          // error
  IEnumerable<int> b = list.Where(x => x > 0);   // error (var b = ... works)
  void Show(IEnumerable<int> xs) { ... }
  Show(list);                                    // error (an IEnumerable<T> parameter of a method you wrote)
  ```

- Variables, fields, parameters and return values of an `IEnumerable<T>` type that Udon does not have (`IEnumerable<int>` and so on) give the error "`'IEnumerable<int>' : This IEnumerable<T> is not a type in Udon, so it cannot be the type of a variable, field, parameter or return value. Use a List or an array, or receive the result of LINQ with var`" as soon as they are declared, even when they are not used (left to UdonSharp, it is a `TypeResolverException` that does not say where the declaration is). `Show` above gives this error just by being declared. If one of the errors above is already reported for the same method or field, only that one is reported. `IEnumerable<string>`, `IEnumerable<Toggle>` and others that Udon has can be declared, as described below

- Lists and LINQ results can be passed directly to `IEnumerable<T>` parameters of external (.NET and Unity) methods (`string.Join(",", list)`, `string.Join(",", list.Select(...))`). They are turned into an array internally before being passed

- `GetEnumerator()` on a List or Dictionary is a compile error
- An `IEnumerable` returned by an external function (`PlayerData.GetKeys()`, `ToggleGroup.ActiveToggles()` and so on) can be passed around as variables, fields, parameters and return values, and passed to `string.Join` / `string.Concat`, as in UdonSharp. It cannot be used with `foreach` or LINQ; that is a compile error ("An IEnumerable returned by an external function cannot be iterated in Udon")
