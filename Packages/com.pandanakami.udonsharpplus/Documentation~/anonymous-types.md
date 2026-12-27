# Anonymous types (experimental)

English | [日本語](anonymous-types.ja.md)

You can use anonymous types (`new { Name = "a", Score = 1 }`) inside UdonSharpBehaviours and plain classes (UdonSharp itself does not support them).

```csharp
var p = new { Name = "bob", Score = 3 };
int s = p.Score + 1;
var q = new { item.Name, item.Hp };                  // member names inferred
var n = new { A = 1, Inner = new { B = "x" } };      // nested
var top = _scores.Select(x => new { Id = x, Sq = x * x }).Where(a => a.Sq > 4).ToList();   // LINQ projection
Debug.Log(p.ToString());                              // { Name = bob, Score = 3 }
```

What you can write:

- Receiving `new { ... }` with `var`, reading members, returning one from a lambda, nesting, and inferred member names (`new { x.Name }`, and fields and variables too). The same names, types and order make the same type, so you can mix them, as in `cond ? new { A = 1 } : new { A = 2 }`
- Arrays of anonymous types (`new[] { new { K = "a" }, new { K = "b" } }`), LINQ projections (`Select(x => new { ... })`), and `List`s of anonymous types (received with `var`)
- Lists of anonymous types (a `List` received with `var`): `foreach`, `for`, `Add`, `Insert`, `RemoveAt`, `RemoveAll`, `Sort`, `Reverse`, `GetRange`, the indexer, `Find`, `FindIndex`, `Exists`, and LINQ (`Where`, `Select`, `OrderBy`, `ThenBy`, `Skip`, `Take`, `First`, `Last`, `Any`, `Count`, `Sum`, `Max`, `ToArray`, `ToDictionary` and so on) work the same as on lists of plain classes. Put the result of `ToList()` in a `var` (it cannot be written as the type of a field or parameter; the same is true in C#)
- `Contains`, `IndexOf`, `LastIndexOf` and `Remove` on lists of anonymous types, and LINQ's `Contains` and `Distinct`, compare by value (`Equals`), as in C# (two nulls are equal). LINQ's `Contains` and `Distinct` advance the earlier methods only as far as needed, as in C#. `IndexOf` and `LastIndexOf` with an out-of-range range throw a runtime exception at the calling line, as in C#
- Use inside lambdas, anonymous methods, local functions and closures (putting one in a captured variable and reading it). They can also be created and used inside plain classes
- Using one as the type argument of a generic method (`Id(new { A = 1 })`), and making a type parameter a member inside a generic class (`new { value }`; each type argument gives a different type)
- `ToString()`, string concatenation (`"x" + p`, `s += p`) and interpolation (`$"{p}"`): they give the same `{ Name = bob, Score = 3 }` form as C#. This works only when the members are numbers, bool, char, string, external structs (`Vector3` and so on) or anonymous types
- `Equals`: compares member by member by value, as in C# (members that are plain classes are compared by reference). `==` and `!=` are reference comparisons, as in C#
- Initializers are evaluated once each, from left to right, as in C# (`new { A = Next(), B = Next() }`). The object holds the values from when it was created (changing a value-type local variable later does not change the anonymous object), and for members of reference types such as plain classes and arrays, changes made after creation are visible
- Member names can be keywords (`@class`) or Japanese (`名前`). `ToString` shows the original name
- Type identity is the same as in C#. If any of the names, types or order differ, it is a different type, and `Equals` is false even when the values are the same
- With a null anonymous object (`cond ? new { A = 1 } : null`), reading a member, `ToString()` and `Equals` stop with a runtime exception at the calling line, as in C#. In string concatenation and interpolation it becomes an empty string

What you cannot write (compile errors):

| Form | Instead |
|---|---|
| Using one as `object` or an interface (`Debug.Log(p)`, `object o = p;`, `string.Format("{0}", p)`) | Pass `ToString()` or the members, as in `Debug.Log(p.ToString())` |
| `GetHashCode()`, `GetType()` | — |
| `list.Contains(x)`, `IndexOf`, `Remove`, `Distinct` and so on inside a generic method whose type argument is an anonymous type (they would become reference comparisons), and `Contains` and so on for lists of anonymous types whose members are delegates | Call them on the list of the anonymous type directly, or compare in a lambda with `Exists`, `FindIndex`, `Any` and so on |
| `ToDictionary` with an anonymous type as the key (`ToDictionary(e => e)`; C# compares keys by value, but here it would be a reference comparison). An anonymous type as the value is fine (`ToDictionary(e => e.Id)`) | Use a member such as a number or string as the key |
| `ToString` or string concatenation with anonymous types whose members are plain classes, interfaces, arrays, `enum`s or delegates | Make the members numbers, strings and so on, or turn the members into strings one by one |
| `Equals` with anonymous types whose members are delegates | — |
| Anonymous types that use a type parameter, in places where the type argument is not decided (unused generics and so on) | — |

How it works:

- Each list of members (names and types) becomes a plain class (`__Anon_0` and so on). `new { Name = "a", Score = 1 }` becomes `new __Anon_0("a", 1)`, and from there it is handled like a [plain class](class.md) (instances are `object[]`, and methods are copied into each UdonSharpBehaviour that uses them). The class is placed on one line at the end of the first file that uses it
- Plain classes cannot override `ToString` and `Equals`, so `p.ToString()` is rewritten to `p.__ToString()`, `p.Equals(q)` to `p.__Equals(q)`, and `"x" + p` to `__Anon_0.__Str(p)`
- `Contains` and so on for lists of anonymous types become calls to static methods of the generated class (`list.Contains(x)` → `__Anon_0.__Contains(list, x)`, which compares the same way as `Equals`). Only the ones in use are generated. LINQ's `Contains` and `Distinct` stay LINQ methods and call the value comparison
- Anonymous types are rewritten twice: before generics (for `Id(new { A = 1 })`) and after the generic copies are made (for ones that use type parameters)
- The rewritten source can be seen in `Library/UdonSharpPlus/`
