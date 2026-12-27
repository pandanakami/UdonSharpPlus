# Delegates and local functions (experimental)

English | [日本語](delegates.ja.md)

You can use delegates you declare yourself, and .NET's `Action`, `Func`, `Predicate` and `Comparison`, inside UdonSharpBehaviours and plain classes.

```csharp
public delegate int Calc(int x);

public class Turret : UdonSharpBehaviour
{
    private Calc _damage;

    private static int Double(int x) => x * 2;
    private int AddBonus(int x) => x + bonus;

    private void Start()
    {
        _damage = Double;          // a static method
        _damage = AddBonus;        // a method of this UdonSharpBehaviour
        int k = 3;
        _damage = x => x * k;      // a lambda (it can capture local variables and parameters)
        int d = _damage(10);       // a call (_damage.Invoke(10) is the same)
        other.SetFilter(_damage);  // passing it as an argument (another UdonSharpBehaviour can call it too)

        Func<int, bool> isBig = x => x > 10;   // Action, Func, Predicate and Comparison work the same way
        int n = _scores.Where(isBig).Count();  // a delegate variable can be passed to LINQ and List methods
    }
}
```

What you can write:

- `delegate` declarations. They can be written directly in a namespace, inside an UdonSharpBehaviour, or inside a plain class
- .NET's `Action` (including the one without parameters), `Func`, `Predicate` and `Comparison`. They work the same as delegates you declare yourself (each set of type arguments is treated as a separate type)
- Passing delegates to LINQ and List methods (`list.Where(isBig)`, `list.ForEach(log)`, `list.Sort(compare)`, `list.Exists(MakeMatch())`). As in C#, the expression you pass is evaluated once, and even if the original variable is changed while it is being called, the delegate you passed is called to the end. You can still write lambdas and method names directly, as before. Instance methods of plain classes (`list.Select(box.Get)` cannot be written) can also be passed once you put them in a variable (`Func<int, int> get = box.Get; list.Select(get)`)
- Variables, fields, parameters, return values and arrays of delegate types, and fields of plain classes
- What can be put in them: static methods (of any class), methods of that UdonSharpBehaviour (`this`) and of `base`, instance methods of other UdonSharpBehaviours (`enemy.Hit`), instance methods of plain classes and interfaces (`item.IsHit`, `shape.Area`), lambdas, anonymous methods (`delegate (int x) { ... }`, and `delegate { ... }` without parameters), local functions, `null`, `new Calc(F)`
- They can also be created inside plain classes (method names, methods of `this` (private ones too), lambdas, anonymous methods, local functions). Lambdas can use fields of `this` and capture variables
- Creating one from a method of a null instance (`d = item.IsHit;` when `item` is null) stops with a runtime exception when it is created, as in C#. It stops at the line of the delegate declaration
- Lambdas: expression bodies (`x => x * 2`), block bodies (`x => { ... }`) and discard parameters (`(_, _) => ...`) can be used. Fields, properties and methods can be used in them. Errors and runtime exceptions inside a lambda are shown at the line of the original lambda. A lambda that calls a delegate is treated like `[RecursiveMethod]`, so that recursion does not break it (attributes cannot be written on lambdas)
- Lambdas that capture local variables and parameters (closures; a lambda using a variable from outside is called capturing): as in C#, the lambda and the original method read and write the same variable. A lambda created inside a loop uses the variable of that iteration, and keeps holding it even when called after the method has returned (`Calc MakeAdder(int k) => x => x + k;`). What can be captured: local variables declared inside a block, `foreach` variables, and parameters of methods and lambdas
- Calls: `d(x)`, `d.Invoke(x)`. Calling a null delegate stops with a runtime exception, as in C#. It stops at the calling line when you call a variable, field or property, and at the line of the delegate declaration when you call an array element (`ds[0](x)`) or a method's return value (`Get()(x)`)
- Combining and removing: `d += F;`, `d -= F;`, `d1 + d2`, `d1 - d2`. A combined delegate calls them in the order they were combined, and returns the last one's value. `-=` removes the last occurrence, as in C#, and becomes `null` when everything is removed. A lambda, anonymous method or local function is removed if it is the same value (put in a variable), or was created at the same place within the same scope (`d += F; d -= F;` and so on). The same expression written in another place, or one created in another iteration of a loop (with different captured variables), is not removed (as in C#)
- Runtime exceptions inside the called method are shown at that method's line
- Parameter and return types can be value types (`Vector3` and so on), arrays, `GameObject`, UdonSharpBehaviours, plain classes, interfaces, generic classes, `List` / `Dictionary`, or other delegates
- They can be used inside other features: called inside methods of plain classes and generic classes, used as parameters of interface methods, called inside lambdas and LINQ (`list.ForEach(x => d(x))`), called inside `[RecursiveMethod]` methods, and used for recursion through a delegate
- When you put in a virtual method, the override is called, as in C#
- Public fields of delegate types start as null (they are not serialized)
- Comparison with `null` (`d == null`, `d != null`)
- Passing one to another UdonSharpBehaviour and calling it there. Methods of an UdonSharpBehaviour, and lambdas and so on created in one, run on the UdonSharpBehaviour of that method (`enemy` for `enemy.Hit`)

What you cannot write (compile errors):

| Form | Instead |
|---|---|
| In a lambda, using variables declared in a `for`, inside a `switch`, with `out var`, in a pattern or in a `catch`, parameters of lambdas passed to List and LINQ methods, or the `value` of a property | Put them in another local variable inside the block first |
| Passing a variable used in a lambda with `ref` / `out` / `in`, or assigning to a field of a struct variable (`pos.y = 0;`) | Assign the whole variable (`pos = new Vector3(...)`) |
| Generic local functions, `async` local functions, and local functions written directly under a `switch` label | Make it a method, or wrap it in `{ }` |
| Using a local function that captures variables in ways other than calling it or putting it in a delegate (passing it directly to List and LINQ methods and so on) | Wrap it in a lambda or put it in a delegate variable (`list.ForEach(x => F(x))`) |
| `+=` / `-=` whose result would change if the target were evaluated twice, as in `arr[Next()] += F` | Put it in a variable first |
| Instance methods of UdonSharp, Unity and .NET classes (`d = new System.Random().Next;`) | Wrap it in a lambda (`d = x => r.Next(x);`) |
| Putting a static method of an UdonSharpBehaviour in a delegate inside a plain class | Make it a static method of a plain class, or create the delegate inside the UdonSharpBehaviour |
| Creating a delegate inside a static method or static local function of an UdonSharpBehaviour, or inside a field initializer | Create it inside an instance method |
| Other .NET delegates (`Converter`, `EventHandler`, `UnityAction` and so on) | Use `Func`, `Action` or your own delegate |
| Conversions to a delegate of a different type (putting a `Func<string>` in a `Func<object>` and so on) | Wrap it in a lambda (`Func<object> o = () => s();`) |
| Passing lambdas and method names to .NET methods other than LINQ and List (`Array.Exists(arr, x => x > 0)`) | — |
| Using them as type arguments, as in `List<Calc>` and `List<Action>` | Use an array |
| `d?.Invoke(x)` | Write `if (d != null) d(x);` |
| `==` / `!=` between delegates, members such as `Method`, `Target`, `GetInvocationList` and `DynamicInvoke`, and `event` | — |
| Generic delegates (`delegate T Map<T>(T x)`), and delegates with `ref` / `out` / `in`, `params` or parameters with default values | — |
| Serializing and syncing fields of delegate types (`[SerializeField]`, `[UdonSynced]`). Public fields are not serialized either | — |
| Using them as parameters of `[NetworkCallable]` methods (they cannot be sent to other clients) | — |
| `typeof`, `nameof`, `is` and `as` on them as types | — |

Notes:

- Calls to methods of an UdonSharpBehaviour, and to lambdas and so on created in one, use `SetProgramVariable` / `SendCustomEvent` / `GetProgramVariable` (even inside the same UdonSharpBehaviour). They are slower than regular method calls, so be careful where you call them many times every frame. Ones created inside plain classes, and methods of plain classes and interfaces, are called directly without these, so they are faster
- Calling a delegate after the UdonSharpBehaviour it calls has been destroyed stops with a runtime exception (in C# the method is still called). It stops at the line of the delegate declaration
- While a delegate is being called, the called method can call a delegate of the same delegate type (recursion through a delegate, calling a delegate of another UdonSharpBehaviour, and so on). The values in the middle of the call are pushed onto a stack and restored with the same mechanism as `[RecursiveMethod]` (each call costs that much extra). Mark the recursive method itself with `[RecursiveMethod]`, as in UdonSharp
- An UdonSharpBehaviour that delegates are created from gets public methods and protected fields whose names start with `__dlg_` (these are names in Udon; your source does not change)
- A delegate of a static method created inside an UdonSharpBehaviour is a different delegate for each UdonSharpBehaviour that creates it. Removing, with `-=`, a delegate of the same static method created in another UdonSharpBehaviour does not remove it (in C# it does). Ones created in the same UdonSharpBehaviour, or inside a plain class, are removed
- A variable captured by a lambda becomes an element of an `object[]`, even inside the method. Reading and writing it is slower by the cost of an array access and a type conversion (C# uses the same mechanism, with fields of a class). Variables that lambdas do not use do not change
- Passing a null delegate to a LINQ or List method stops with a runtime exception when it is passed, even when there are no elements, as in C# (`ArgumentNullException` in C#). It stops at the line where it is passed when you pass a variable, field or property, and at the line of the delegate declaration for other expressions (`list.Where(Make())`)
- The error for unsupported .NET delegates such as `EventHandler` is an UdonSharp Plus error only in projects that use delegates (`delegate` declarations, `Action`, `Func`, `Predicate`, `Comparison`) or local functions. Otherwise it is an UdonSharp error
- .NET delegates (`Func` and so on) have no declaration line in your source. Where the text above says it stops "at the line of the delegate declaration", it stops at the last line of the first file that used that type (`Func<int, int>` and so on)

## Local functions

You can use methods written inside methods (local functions) inside UdonSharpBehaviours and plain classes (UdonSharp itself does not support them). They work without delegates too.

```csharp
private void Start()
{
    int hits = 0;
    void Hit(int damage) { hits++; hp -= damage; }   // can read and write captured variables and fields
    int Fact(int n) => n <= 1 ? 1 : n * Fact(n - 1); // recursion
    Hit(3);
    Calc c = Fact;                                    // can be put in a delegate too
}
```

- Calling one before its declaration, local functions inside local functions, `static` local functions, and attributes (`[RecursiveMethod]` and so on) also work
- They become private methods of the same class. Captured variables become elements of an `object[]`, as with lambdas, and the method receives that array as a parameter
- Local functions that call themselves (even through other local functions), and local functions that call delegates, get `[RecursiveMethod]` automatically
- Errors and runtime exceptions inside a local function are shown at the original line

## How it works

A delegate value becomes an `object[]` (the UdonSharpBehaviour to call, the name of the method to call, and the variables captured by a lambda).

- `d = F;` → `new object[] { this, "__dlg_…", null }`. A public method with no parameters that only calls `F` (a wrapper method) is added to the UdonSharpBehaviour that creates it
- `d(x)` → the arguments are set with `SetProgramVariable` into variables whose names are fixed for each delegate type, the wrapper method is run with `SendCustomEvent`, and the return value is read with `GetProgramVariable`
- `d = enemy.Hit;` → `new object[] { enemy, "__dlg_…", null }`. The wrapper method is placed in the class that declares `Hit`
- Ones created inside plain classes, and methods of plain classes and interfaces (`d = item.IsHit;`) → `new object[] { null, "__dlg_…", new object[] { item } }`. For a pair whose target is null, the dispatch inside the call (a static method) looks at the name and calls it directly. Methods of plain classes are copied into each UdonSharpBehaviour that uses them, so they work the same whichever UdonSharpBehaviour calls them
- Variables captured by a lambda become elements of an `object[]` (the capture array) created every time the scope where they are declared (a block, one iteration of `foreach`, or the body of a method or lambda) is entered. Both the original method and the lambda read and write those elements. The value of the lambda holds an array of the capture arrays of the scopes it uses
- .NET delegates such as `Func<int, int>` are handled, for each set of type arguments, the same as delegates you declare yourself. The static class for calls is placed at the end of the first file that uses that type (outside the namespace)
- `list.Where(isBig)` → `list.Where((__dp) => __dlg_….__invoke(__dlg_….__dlgarg(isBig), __dp))`. That lambda is embedded into the loop by the List / LINQ rewrite, like a lambda written directly. The `__dlgarg(…)` part becomes a parameter of the generated method and is evaluated once by the caller
