# Tuples (experimental)

English | [日本語](tuples.ja.md)

You can use tuples (`(int, string)`, `(1, "a")`) inside UdonSharpBehaviours and plain classes (UdonSharp itself does not support them).

```csharp
(int min, int max) Range(List<int> l) { ... return (lo, hi); }   // return value
var r = Range(_scores);
int span = r.max - r.min;                                        // read by name (Item1 and Item2 also work)
var (lo, hi) = Range(_scores);                                   // deconstruction
(a, b) = (b, a);                                                 // swap
var best = _players.Select(p => (p.name, p.score)).OrderByDescending(t => t.score).First();
Debug.Log(best.ToString());                                      // (bob, 90)
```

What you can write:

- Creating them (`(1, "a")`, named `(x: 1, y: 2)`, names taken from variables `(cnt, list.Count)`, `new ValueTuple<int, int>(1, 2)`) and writing them as types (`(int, string)`, `(int x, int y)`, `ValueTuple<int, string>`). They can be the type of fields, local variables, parameters, return values, arrays, `List` elements and delegates (`Func<int, (int, int)>`)
- Reading elements (`t.Item1`, `t.min`). Nesting (`t.Item2.Item1`); up to 7 elements
- Deconstruction (`var (x, y) = t;`, `(int x, var y) = t;`, `(a, b) = t;`, `(a, b) = (b, a);`, the discard `_`, nested `var (a, (b, c)) = t;`) and `foreach (var (k, v) in list)`. The right side is evaluated once, and everything is taken out before anything is assigned (so swaps work as in C#)
- `==` and `!=` (comparing element by element with `==`), `Equals` (comparing element by element by value), `ToString()`, string concatenation and interpolation (the same `(1, a)` form as C#). Tuples that differ only in names (`(int a, int b)` and `(int c, int d)`) are the same type
- The default value is "a tuple whose elements are all default values", as in C# (`default`, fields without an initializer, elements of `new (int, string)[n]`, fields of type `T` in a generic class, LINQ's `FirstOrDefault` and so on when there is no element). It is never null
- Passing them to, and getting them back from, methods of another UdonSharpBehaviour; using them as parameters and return values of interface methods; and as parameters and return values of `Action`, `Func` and your own delegates
- Assigning a whole tuple (`t = (t.x + 1, t.y);`). As in C#, tuples put in other variables, Lists or arrays, and tuples passed to another method, do not change (when an element is a reference such as a plain class, changes inside it are visible, as in C#)
- `==` is `==` on each element and `Equals` is `Equals` on each element, as in C# (`(float.NaN, 1) == (float.NaN, 1)` is false, and `Equals` is true)
- `List`'s `Contains`, `IndexOf`, `LastIndexOf` and `Remove`, and LINQ's `Contains` and `Distinct`, compare by value, as in C#
- LINQ (`Select(x => (x, x * 2))`, indexed `Select((x, i) => (x, i))`, `OrderBy(t => t.score)` and so on), members of anonymous types (`new { Pos = (1, 2) }`) and anonymous types as tuple elements, and inside generic classes and generic methods (`(T, int)`)

What you cannot write (compile errors):

| Form | Instead |
|---|---|
| Assigning to an element (`t.Item1 = 5;`, `t.x++;`, the receiving side of a deconstruction `(t.x, t.y) = (t.y, t.x);`) | Create the tuple again (`t = (5, t.Item2);`). In C#, tuples are value types and are copied on every assignment and every pass as an argument, but here they are references, so changing an element would also change what should have been a copy |
| Using one as `object` or an interface (`Debug.Log(t)`, `object o = t;`) | Pass `ToString()` or the elements, as in `Debug.Log(t.ToString())` |
| `GetHashCode`, `CompareTo`, and `List`'s `Sort()` (without a comparison) | Pass a comparison, as in `list.Sort((a, b) => a.Item1 - b.Item1)` |
| A `Dictionary` with tuple keys (`Dictionary<(int, int), V>`, `ToDictionary(x => (x, x))`) | Use numbers, strings and so on as keys |
| Conversions that change element types (`(long, long) u = t;`), nullable tuples (`(int, int)?`) | Take the elements out and create the tuple again |
| Tuples with 8 or more elements | Use a class |
| `switch` and patterns (`t is (1, 2)`) | Compare element by element with `if` |
| Deconstruction outside a statement (inside an expression, in the initializer of `for`) | Write it as a statement of its own |
| Deconstructing things other than tuples (`foreach (var (k, v) in dict)`, `Deconstruct` methods) | Use `foreach (var kv in dict)` with `kv.Key` / `kv.Value` |
| `ToString` or string concatenation with tuples whose elements are plain classes, interfaces, arrays, `enum`s or delegates | Turn the elements into strings one by one |

Notes:

- When the values of a `Dictionary` are tuples, the `out` value of `TryGetValue` is null when the key is not found (in C# it is a tuple of default values). Use it only when the key is found

How it works:

- Each list of element types becomes a plain class (`__Tuple_0` and so on). `(1, "a")` becomes `new __Tuple_0(1, "a")`, element names (`t.min`) become `Item1` and so on, and from there it is handled like a [plain class](class.md) (instances are `object[]`). The class is placed on one line at the end of the first file that uses it
- Deconstruction becomes statements placed on the same line (`var (x, y) = t;` → `__Tuple_0 __td0 = t; int x = __td0.Item1; int y = __td0.Item2;`)
- Tuples are rewritten after the generic copies are made, so `(T, int)` becomes a different class for each type argument
- The rewritten source can be seen in `Library/UdonSharpPlus/`
