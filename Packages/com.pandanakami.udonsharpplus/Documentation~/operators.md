# Operator overloading (experimental)

English | [日本語](operators.ja.md)

You can declare and use operators (`operator +` and so on) and conversions (`implicit operator` / `explicit operator`) in plain classes and UdonSharpBehaviours (UdonSharp itself does not support them, and declaring one in an UdonSharpBehaviour alone causes an internal exception).

```csharp
public class Vec
{
    public int x, y;
    public Vec(int x, int y) { this.x = x; this.y = y; }

    public static Vec operator +(Vec a, Vec b) => new Vec(a.x + b.x, a.y + b.y);
    public static Vec operator *(Vec a, int k) => new Vec(a.x * k, a.y * k);
    public static Vec operator -(Vec a) => new Vec(-a.x, -a.y);
    public static Vec operator ++(Vec a) => new Vec(a.x + 1, a.y + 1);
    public static bool operator ==(Vec a, Vec b) => (object)a == null ? (object)b == null : (object)b != null && a.x == b.x && a.y == b.y;
    public static bool operator !=(Vec a, Vec b) => !(a == b);
    public static implicit operator Vec(int v) => new Vec(v, v);
    public static explicit operator int(Vec v) => v.x + v.y;
}

// inside an UdonSharpBehaviour
Vec p = new Vec(1, 2) + new Vec(3, 4);   // (4, 6)
p += 1;                                  // adds (1, 1) through the implicit conversion → (5, 7)
p *= 2;                                  // (10, 14)
++p;                                     // (11, 15)
bool same = p == new Vec(11, 15);
int n = (int)p;
```

What you can write:

- Binary operators (`+` `-` `*` `/` `%` `&` `|` `^` `<<` `>>` `==` `!=` `<` `>` `<=` `>=`), unary operators (`+` `-` `!` `~` `++` `--`), and implicit and explicit conversions. Operands of different types (`Vec * int` and `int * Vec`) and overloads work too
- Where they can be used: inside expressions, arguments, return values and initializers (`Vec v = 3;`, `Vec[] vs = { 1, 2 };`), conditional operators, conversion to the type of a `foreach` variable (`foreach (Vec v in ints)`), compound assignment (`a += b`), prefix and postfix `++` / `--` (postfix when written as a statement), lambdas and LINQ (`list.Aggregate((p, q) => p + q)`), tuple `==` (used for the `==` of the elements), and members of anonymous types
- Targets of compound assignment and `++` / `--`: local variables, parameters, fields and properties (including those of plain classes), and elements of arrays and `List`s (with a variable or constant index)
- Operators and conversions of generic classes (`OpBox<T>`; they can be used inside the copy made for each type argument)
- Operators and conversions of UdonSharpBehaviours. They can be used from other UdonSharpBehaviours too (`peer + 1`, `(int)peer`). UdonSharpBehaviours cannot be created with `new`, so the return value is a value or an existing reference

What you cannot write (compile errors):

| Form | Instead |
|---|---|
| The `true` / `false` operators, and `&&` / `||` that use them (combined with user-defined `&` / `|`) | Use a method or property that returns `bool` |
| Using the value of a postfix `++` / `--` (`var y = x++;`) | Use the prefix form (`var y = ++x;`) or write it as a statement |
| A method call or similar as the target of compound assignment or `++` / `--` (`arr[Next()] += v`, `Get().pos += v`) | Put it in a variable first |
| `==` / `!=` on an UdonSharpBehaviour | Use a comparison method (it would replace the UnityEngine.Object comparison, which treats destroyed objects as null) |
| Conversions to an UdonSharpBehaviour type (`explicit operator Peer(int v)`) | Use a static method (it cannot be told apart from a cast of an UdonSharpBehaviour) |

Notes:

- Even if you declare `==`, `List`'s `Contains`, `IndexOf` and `Remove` compare with `Equals`, as in C# (overriding `Equals` in plain classes is not supported, so it is a reference comparison)
- Writing `a == null` inside `==` calls your own `==`, as in C#. Compare with null by writing `(object)a == null`
- Using the names of the rewritten methods (`op_Addition__Vec__Vec` and so on) for other members of the same class is an error
- Compile errors and runtime exceptions inside an operator are reported at the original operator declaration. Compile errors inside operators of plain classes get a note like " (in operator + of class Vec)"

How it works:

- Operator declarations become regular static methods with names (`operator +(Vec a, Vec b)` → `op_Addition__Vec__Vec`, `implicit operator Vec(int v)` → `op_Implicit__int__to_Vec`). The expressions that use them (`a + b`, the `3` of an implicit conversion and so on) become calls to those methods (`Vec.op_Addition__Vec__Vec(a, b)`), and `a += b` becomes `a = Vec.op_Addition__Vec__Vec(a, b)`
- Which operator or conversion is used is decided by the same rules as the C# compiler (Roslyn's semantic analysis)
- After that, for plain classes they are handled like the static methods of [plain classes](class.md) (copied into each UdonSharpBehaviour that uses them), and for UdonSharpBehaviours as calls to static methods
- The rewritten source can be seen in `Library/UdonSharpPlus/`
