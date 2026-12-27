# Plain classes (experimental)

English | [日本語](class.ja.md)

You can use classes that do not inherit from UdonSharpBehaviour (called "plain classes" in this documentation) inside an UdonSharpBehaviour.

```csharp
public class Bullet
{
    public Vector3 pos;
    public int damage = 10;
    public string Name { get; set; } = "bullet";

    public Bullet(Vector3 p) { pos = p; }

    public bool IsAlive => damage > 0;

    public void Move(Vector3 d) { pos += d; }
}

// inside an UdonSharpBehaviour
Bullet b = new Bullet(Vector3.zero);
b.Move(Vector3.up);
Bullet[] pool = new Bullet[8];
```

An instance becomes an `object[]` (the type name first, then the type number, then the fields), and the constructors and methods are copied into each UdonSharpBehaviour that uses the class. The state lives in the `object[]`, so an instance passed to another UdonSharpBehaviour is still the same instance.

You can write any number of plain classes in any file, including the same file as an UdonSharpBehaviour. Only UdonSharpBehaviours have rules about files: as in UdonSharp, one per file, with the class named after the file (interfaces, like plain classes, can be written anywhere).

What you can write:

- Instance fields (including initializers), constructors (including overloads and `this(...)`), and instance methods
- Properties (auto-implemented, and get/set with bodies)
- Static methods, extension methods, static classes, and const. A static method can be passed to List methods by its name alone (`list.Find(IsOdd)`; see [List / Dictionary](collections.md))
- Arrays of classes, `foreach`
- `is`, `as`, casts, `nameof`
- Recursion (methods marked `[RecursiveMethod]`)
- Implementing [interfaces](interface.md). A call through an interface looks at the type name and calls that class's copy of the method. An UdonSharpBehaviour that uses an interface gets copies of the methods of every implementing class that UdonSharpBehaviours use (create instances of)
  - With 4 or more implementing plain classes, the call is dispatched with a `switch` on the instance's type number. UdonSharp turns this `switch` into a jump table (a table that looks up the jump target directly from the number), so every class is called equally fast however many implementing classes there are. Type numbers are assigned so that they do not overlap among classes implementing the same interface, so in most cases they fit in 0 to 256 (the range a jump table can cover). When they do not fit, and when there are 3 or fewer implementing classes, the type names are compared one by one

What you cannot write (compile errors when an UdonSharpBehaviour uses the class):

- Static fields and static auto-implemented properties (not supported, as in UdonSharp), static constructors, finalizers (`~Bullet()`)
- Inheritance, abstract classes, nested classes. A class derived from ScriptableObject, MonoBehaviour, Exception and so on gives the error "`'Settings' : A class derived from ScriptableObject cannot be used in an UdonSharpBehaviour`" when used from an UdonSharpBehaviour (UdonSharp does not support it either, and left as is it causes an internal exception)
- User-defined structs. UdonSharp does not support them either. Used from an UdonSharpBehaviour, they give the error "`'Point' : User-defined structs are not supported`" (left to UdonSharp, they cause an internal exception whose cause is hard to see)
- Records. UdonSharp does not support them either. Used from an UdonSharpBehaviour, they give the error "`'Point' : Records are not supported. Use a class instead`". If no UdonSharpBehaviour uses them, you can write anything inside them, as with structs
- Indexers, events, and overrides such as `ToString` (operator overloading works; see [Operator overloading](operators.md))
- Partial methods (`partial void OnHit();` with its implementation in another declaration). UdonSharp does not support them either. They give the error "`'Item.OnHit' : Partial methods are not supported (UdonSharp does not support them either). Use a normal method`". Partial classes (splitting a declaration into several parts) work
- Passing an instance method by its name alone (`list.Find(b.IsHit)`). Write a lambda instead (`list.Find(x => b.IsHit(x))`)
- Object initializers (`new Bullet { damage = 1 }`), `?.`, type patterns (`x is Bullet b`), `typeof(Bullet)`
- `GetComponent<Bullet>()` and the other GetComponent methods (plain classes are not components, and the rewritten code would stop with an exception at run time)
- Serializing and syncing fields of plain class types (`[SerializeField]`, `[UdonSynced]`). Public fields are not serialized either
- Public fields of an UdonSharpBehaviour whose type is a plain class marked `[Serializable]` (or an array of one) (`public Settings settings = new Settings();`). On the C# side Unity serializes them, so they appear in the Inspector and can be edited, but Udon does not use the Inspector value; it gets the initializer's value. They give the error "`'settings' : A public field of the [Serializable] plain class type Settings can be set in the Inspector, but Udon does not use that value (it gets the initializer's value). Add [NonSerialized], or remove [Serializable] from Settings`". Ones marked `[NonSerialized]` or `[HideInInspector]` (they do not appear in the Inspector, so they cannot be edited), and private ones, are fine
- Using the value of an assignment to a field or property as an expression (`x = b.damage = 1`). Writing a method call as the target of compound assignment or increment (`Get().damage += 1`)

Notes:

- A method of a value-type field that changes the field itself (`b.pos.Normalize()` and so on) is called on a copy, so the change is lost. Assign instead, as in `b.pos = b.pos.normalized;`
- A compile error inside a method of a plain class is shown at the location in the original class's source (the expression that caused it), followed by which member of which class it is. The expression in the message is the rewritten one (the field `path` becomes `((string)(__this)[2])`, type names are fully qualified with `global::`, and so on). Even when several UdonSharpBehaviours use the same class, the same error is reported once

  ```
  Saver.cs(10,42): Method is not exposed to Udon: 'global::System.IO.File.Exists(((string)(__this)[2]))' (in method Exists of class Saver)
  ```

- Runtime exceptions (`Udon runtime exception detected!`) inside methods of a plain class are also shown at the location in the original class's source (per statement). The display is UdonSharp's own mechanism, so when you check on the client, start it with `--enable-udon-debug-logging`, as with UdonSharp
- Using a field, method or property of a variable that is null stops with a runtime exception, as in C#. Where it stops:
  - Reading or writing a field: the line where it is used
  - Methods and properties with bodies that always read a field of the instance first (`=> v + 1` and so on): the line in that method that reads the field
  - Other methods and properties (ones that do not use `this`, use it only inside an `if`, use it after other work, and so on): the calling line. The value is checked for null before the call (one more comparison per call). When the receiver is the result of a method call or similar (`Get().Pure()`), it is the line of the class's closing brace
  - When called through a variable of an interface type: the line of the class's closing brace ([Interfaces](interface.md))
- Classes that no UdonSharpBehaviour uses are neither rewritten nor checked (their contents are emptied before they are handed to UdonSharp, so you can also use C# that UdonSharp does not support; see "Code unrelated to U#" in [General notes](README.md#general-notes)). However, classes that implement an interface also used in UdonSharp are part of the dispatch of interface calls, so they are handled like classes in use
