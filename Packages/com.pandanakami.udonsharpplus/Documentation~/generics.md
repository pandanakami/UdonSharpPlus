# Generics (experimental)

English | [日本語](generics.ja.md)

You can declare and use generic classes and generic methods.

```csharp
public class Pool<T>
{
    private List<T> _items = new List<T>();
    public void Add(T item) { _items.Add(item); }
    public T Get(int i) => _items[i];
    public T Empty() => default(T);
}

public static class Util
{
    public static T Max<T>(List<T> list) where T : IComparable<T> { ... }
}

// inside an UdonSharpBehaviour
var pool = new Pool<int>();
int max = Util.Max(scores);   // type argument inference works too
```

A copy is made for each set of type arguments used. `Pool<int>` becomes a plain class named `Pool__int`, and `Max<int>` becomes a method named `Max__int`; inside the copy, `T` is replaced with the concrete type (including inside `default(T)` and `new T()`). Because of this, [other features](collections.md) such as `List<T>` and LINQ work as they are. Instances are `object[]`, as with [plain classes](class.md).

What you can write:

- Generic classes (with one or more type parameters). Their contents can be written the same way as in plain classes
- Generic methods of plain classes and static classes (including extension methods), and generic methods inside generic classes
- Generic methods of an UdonSharpBehaviour (called from the same class or from classes derived from it). Ones visible from other classes (`public`, `internal`, `protected internal`) cannot be called from another UdonSharpBehaviour, so their declaration gets a warning. Make them `private` or `protected`
- Generics that call other generics
- Using a generic UdonSharpBehaviour as a type name and through its static methods (for example, libraries that use `DataList<T>` as a typed DataList). A copy is made for each set of type arguments (`DataList__int` and so on). As in UdonSharp, it cannot have a program asset or be placed as a component
- Constraints (`where T : IComparable<T>` and so on). `a.CompareTo(b)` and the like become calls to the method of the concrete type. In Udon, `CompareTo` is available on numeric types, `bool` and `string`; `Equals` and `GetHashCode` work on any type

What you cannot write (compile errors):

- Calling a generic method of another UdonSharpBehaviour (`other.Echo(1)`). Move it to a static class, or provide a method with fixed types
- Generic interfaces
- `partial` generic classes (splitting the declaration into several parts). `partial` on non-generic classes is fine
- Recursion that creates types without limit (calling `Nest<List<T>>` inside `Nest<T>` and so on)
- `EqualityComparer<T>.Default`, `Comparer<T>.Default`, and `typeof(Pool<>)` without type arguments
- Anything else plain classes do not support (static fields of generic classes, inheritance and so on)

Notes:

- Compile errors inside a copy are shown at the location in the original generic source, followed by which copy it is (" (in method Get of class Pool<int>)")
- Generic classes and methods that nothing uses get no copy and are not checked
