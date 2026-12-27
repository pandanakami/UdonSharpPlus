# Compile-time notices

English | [日本語](notices.ja.md)

When your code uses something that compiles but behaves differently from C# or is easy to miss, an Info log is written to the Console on every UdonSharp compile.

```
[UdonSharpPlus] Assets/Scripts/Enemy.cs(42,21): USP001: A LINQ result is kept in a variable. … (see collections.md; you can turn this off in Project Settings > Udon Sharp Plus)
```

- Each notice has an ID (`USP001` and so on)
- A notice with the same ID is reported only once per compile, at the first place it is used (in order of file path, then position in the file)
- Clicking the location (`Enemy.cs(42,21)`) opens that line of that file
- Notices are not reported while there are compile errors. They are also not reported for scripts in packages (under `Packages/`) or inside plain classes that no UdonSharpBehaviour uses

## Settings

Messages are in English by default (you can switch them to Japanese with "Language / 言語" in Project Settings > Udon Sharp Plus). The log example above is the English one.

In **Project Settings > Udon Sharp Plus** you can turn each notice on or off. Unchecking "Show notices" turns them all off. The settings are saved in `ProjectSettings/UdonSharpPlusSettings.json`, so you can share them with your team by putting the file in your repository (only changes from the defaults are recorded).

## List of notices

Four notices that are easy to run into without noticing are on by default (USP001, USP003, USP005, USP007). The others can be turned on in the settings.

| ID | Default | Reported when | What happens | Details |
|---|---|---|---|---|
| USP001 | On | A LINQ result (`Where`, `Select` and so on) is put in a variable or field | LINQ is not deferred, so changing the source List later does not change the result, and using it twice gives the same result | [LINQ](collections.md#linq) |
| USP002 | - | LINQ that stops early (`First`, `Any` and so on) after `Concat`, `Append` or `Prepend`, with a method taking a lambda before them | The result is the same, but the lambdas of the earlier methods are called for every element | [LINQ](collections.md#linq) |
| USP003 | On | The List / Dictionary being iterated by `foreach` is changed inside the loop (`Add`, `Remove`, `Clear`, assigning to a Dictionary index and so on) | There is no `InvalidOperationException` as in C#. Added elements are not visited, and Remove / Clear stops with an out-of-range read | [List / Dictionary](collections.md#list--dictionary) |
| USP004 | - | `foreach` and LINQ over a Dictionary | The order is DataDictionary's, which is not always the same as C# | [List / Dictionary](collections.md#list--dictionary) |
| USP005 | On | An interface value is compared with `null` (`==`, `!=`) | It is a reference comparison, so a destroyed UdonSharpBehaviour is not null | [Interfaces](interface.md) |
| USP006 | - | A method with no return value is called on a value-type field of a plain class (`b.pos.Normalize()`) | It is called on a copy of the field, so a method that changes the value itself has no effect | [Plain classes](class.md) |
| USP007 | On | A method of an UdonSharpBehaviour, or a lambda or similar created in one, is made into a delegate (except ones written directly as arguments of List and LINQ methods) | Calling it after that UdonSharpBehaviour is destroyed stops with a runtime exception | [Delegates](delegates.md) |
| USP008 | - | A delegate of a static method is removed with `-=` inside an UdonSharpBehaviour | One created in another UdonSharpBehaviour is not removed | [Delegates](delegates.md) |
| USP009 | - | `TryGetValue` on a Dictionary whose values are tuples | When the key is not found, the `out` value is null | [Tuples](tuples.md) |
| USP010 | - | `Contains`, `IndexOf`, `LastIndexOf` and `Remove` on a List of a type that declares `==` | As in C#, they compare with `Equals` (a reference comparison); `==` is not used | [Operator overloading](operators.md) |
| USP011 | - | `First`, `Last`, `Single`, `Min`, `Max`, `Average`, `Aggregate` (without a seed), `ElementAt`, `ToDictionary`, `Enumerable.Range`, `Repeat` | Where C# would throw, an error is logged instead and the behaviour stops with an Udon runtime exception (it cannot be caught with try / catch) | [LINQ](collections.md#linq) |
| USP012 | - | A method is called on an interface value | When the value is null, the runtime exception points at the line of the class's closing brace | [Interfaces](interface.md) |
| USP013 | - | A method of a plain class is called on the result of a method call (`Get().M()`) | When the value is null, the runtime exception can point at the line of the class's closing brace | [Plain classes](class.md) |
| USP014 | - | A .NET delegate (`Action`, `Func`, `Predicate`, `Comparison`) is created | A runtime exception that stops at the declaration points at the last line of the first file that used that type | [Delegates](delegates.md) |
| USP015 | - | A file that UdonSharp Plus rewrote (reported at the first rewritten line) | On rewritten lines, the column of compile errors and runtime exceptions can be off (the line is right) | [General notes](README.md#general-notes) |
| USP016 | - | Delegates of an UdonSharpBehaviour (the same as USP007) and lambdas that capture variables | Calling a delegate is slower than calling a regular method | [Delegates](delegates.md) |

Whether to report a notice is decided from how the code is written, as far as that shows. For example, USP006 does not check whether the method really changes the field, so it is reported even for methods that do not.

## Each notice

The "?" next to each notice on the settings page (Project Settings > Udon Sharp Plus) jumps straight to its heading here, such as `#usp001`.

### USP001

- Default: On
- Reported when: A LINQ result (`Where`, `Select` and so on) is put in a variable or field
- What happens: LINQ is not deferred, so changing the source List later does not change the result, and using it twice gives the same result
- Details: [LINQ](collections.md#linq)

### USP002

- Default: -
- Reported when: LINQ that stops early (`First`, `Any` and so on) after `Concat`, `Append` or `Prepend`, with a method taking a lambda before them
- What happens: The result is the same, but the lambdas of the earlier methods are called for every element
- Details: [LINQ](collections.md#linq)

### USP003

- Default: On
- Reported when: The List / Dictionary being iterated by `foreach` is changed inside the loop (`Add`, `Remove`, `Clear`, assigning to a Dictionary index and so on)
- What happens: There is no `InvalidOperationException` as in C#. Added elements are not visited, and Remove / Clear stops with an out-of-range read
- Details: [List / Dictionary](collections.md#list--dictionary)

### USP004

- Default: -
- Reported when: `foreach` and LINQ over a Dictionary
- What happens: The order is DataDictionary's, which is not always the same as C#
- Details: [List / Dictionary](collections.md#list--dictionary)

### USP005

- Default: On
- Reported when: An interface value is compared with `null` (`==`, `!=`; `is null` is an error because UdonSharp cannot handle it)
- What happens: It is a reference comparison, so a destroyed UdonSharpBehaviour is not null
- Details: [Interfaces](interface.md)

### USP006

- Default: -
- Reported when: A method with no return value is called on a value-type field of a plain class (`b.pos.Normalize()`)
- What happens: It is called on a copy of the field, so a method that changes the value itself has no effect
- Details: [Plain classes](class.md)

### USP007

- Default: On
- Reported when: A method of an UdonSharpBehaviour, or a lambda or similar created in one, is made into a delegate (except ones written directly as arguments of List and LINQ methods)
- What happens: Calling it after that UdonSharpBehaviour is destroyed stops with a runtime exception
- Details: [Delegates](delegates.md)

### USP008

- Default: -
- Reported when: A delegate of a static method is removed with `-=` inside an UdonSharpBehaviour
- What happens: One created in another UdonSharpBehaviour is not removed
- Details: [Delegates](delegates.md)

### USP009

- Default: -
- Reported when: `TryGetValue` on a Dictionary whose values are tuples
- What happens: When the key is not found, the `out` value is null
- Details: [Tuples](tuples.md)

### USP010

- Default: -
- Reported when: `Contains`, `IndexOf`, `LastIndexOf` and `Remove` on a List of a type that declares `==`
- What happens: As in C#, they compare with `Equals` (a reference comparison); `==` is not used
- Details: [Operator overloading](operators.md)

### USP011

- Default: -
- Reported when: `First`, `Last`, `Single`, `Min`, `Max`, `Average`, `Aggregate` (without a seed), `ElementAt`, `ToDictionary`, `Enumerable.Range`, `Repeat`
- What happens: Where C# would throw, an error is logged instead and the behaviour stops with an Udon runtime exception (it cannot be caught with try / catch)
- Details: [LINQ](collections.md#linq)

### USP012

- Default: -
- Reported when: A method is called on an interface value
- What happens: When the value is null, the runtime exception points at the line of the class's closing brace
- Details: [Interfaces](interface.md)

### USP013

- Default: -
- Reported when: A method of a plain class is called on the result of a method call (`Get().M()`)
- What happens: When the value is null, the runtime exception can point at the line of the class's closing brace
- Details: [Plain classes](class.md)

### USP014

- Default: -
- Reported when: A .NET delegate (`Action`, `Func`, `Predicate`, `Comparison`) is created
- What happens: A runtime exception that stops at the declaration points at the last line of the first file that used that type
- Details: [Delegates](delegates.md)

### USP015

- Default: -
- Reported when: A file that UdonSharp Plus rewrote (reported at the first rewritten line)
- What happens: On rewritten lines, the column of compile errors and runtime exceptions can be off (the line is right)
- Details: [General notes](README.md#general-notes)

### USP016

- Default: -
- Reported when: Delegates of an UdonSharpBehaviour (the same as USP007) and lambdas that capture variables
- What happens: Calling a delegate is slower than calling a regular method
- Details: [Delegates](delegates.md)
