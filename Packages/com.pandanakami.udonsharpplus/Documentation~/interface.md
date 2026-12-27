# Interfaces (experimental)

English | [日本語](interface.ja.md)

You can implement and use your own interfaces in UdonSharpBehaviours.

```csharp
public interface IDamageable
{
    int Damage(int amount, string attacker);
}

public class Enemy : UdonSharpBehaviour, IDamageable
{
    public int Damage(int amount, string attacker) { ... }
}

// caller
if (target is IDamageable)
{
    int remain = ((IDamageable)target).Damage(10, name);
}
```

What you can write:

- Parameters, local variables and arrays of interface types, `foreach`
- Method calls (with and without return values)
- `is`, `as`, casts
- `[NetworkCallable]` implementation methods (both local calls and calls over the network with `SendCustomNetworkEvent`)
- Implementation by [plain classes](class.md). They can be mixed with implementations by UdonSharpBehaviours in the same variable or array of the interface type
- Combination with UdonSharpBehaviour inheritance. An abstract base class can implement the interface, and instances of derived classes can be called through the interface. When a derived class overrides a virtual method of the base, calls through the interface reach the override as well. However, because of a limitation of UdonSharp, `[NetworkCallable]` methods cannot be virtual (`Network callable method 'Receive' cannot be virtual.`)
- Implementation by classes other than UdonSharpBehaviours and plain classes, such as MonoBehaviours. This package does not touch those classes, so they can be used as regular Unity C# (an UdonSharpBehaviour cannot call instances of such a class through the interface)

Variables of an interface type are handled as `object` (holding an UdonSharpBehaviour or an instance of a plain class). Because of this, `x != null` is a reference comparison, as with interfaces in regular C#, and not Unity's comparison (which treats destroyed objects as null).

Calling a method on an interface-type variable that is null stops with a runtime exception, as in C# (nothing else runs before it stops). However, the location of the exception (`Udon runtime exception detected!`) is not the calling line but the line of the closing brace of that UdonSharpBehaviour's class. The call goes through a dispatch method generated on the line of the closing brace, and stops inside it (pointing at the calling line would need a check on every call, so this is not done). When the location is the line of a closing brace, suspect a call on a null interface-type variable.

## Method names and overloads

Interface implementation methods keep their original name (`Receive`) in Udon. With `SendCustomEvent` and `SendCustomNetworkEvent`, the call arrives whether you pass the name with `nameof(...)`, a string literal or a variable. The same is true when the receiver's type is `UdonSharpBehaviour` or `IUdonEventReceiver`.

```csharp
// cast to UdonSharpBehaviour when calling from an interface type
((UdonSharpBehaviour)receiver).SendCustomNetworkEvent(NetworkEventTarget.All, nameof(INetworkReceiver.Receive), 1, "a");
enemy.SendCustomNetworkEvent(NetworkEventTarget.All, "Receive", 1, "a");
((IUdonEventReceiver)enemy).SendCustomNetworkEvent(NetworkEventTarget.All, "Receive", 1, "a");
```

In return, interface implementation methods cannot be overloaded, the same restriction UdonSharp puts on `[NetworkCallable]`. The following are compile errors:

- A method with the same name as an interface implementation method in the same class (including a base UdonSharpBehaviour). This includes methods without parameters
- Overloading a method inside an interface (`void Fire(int)` and `void Fire(int, float)`)
- Implementing, in one class, two interfaces that have methods with the same name and different parameters. If the parameters are the same too, one method can implement both

The other restrictions of `[NetworkCallable]` (no return value and so on) also apply to interface implementation methods as they are.

<details>
<summary>Background: how UdonSharp handles method names</summary>

- UdonSharp renames methods that have parameters to names like `__0_Receive`, even when there is no overload. The number is assigned in the order methods with the same name are declared in the class, so it changes when you add or reorder methods. Parameters are renamed too, as in `__0_value__param`
- Only methods without parameters and `[NetworkCallable]` methods are not renamed
- A regular call between UdonSharp behaviours, `obj.Receive(1, "a")`, knows the target type at compile time, so it is replaced with `obj.SetProgramVariable("__0_value__param", 1)` … `obj.SendCustomEvent("__0_Receive")`. Because of this, calling `SendCustomEvent("Receive")` directly does not reach a method that has parameters. What `SendCustomEvent` can call directly is public methods without parameters
- `[NetworkCallable]` methods are not renamed, and can be called with their original name and arguments, as in `SendCustomNetworkEvent(…, "Receive", p0, p1)`. To keep the name unique, methods with the same name are not allowed next to them (`Duplicate network callable method name 'Receive'. Overloading of any kind is not supported.`)
- A call through an interface does not know the target class at compile time, so the name must be the same in every implementing class. In the same spirit as `[NetworkCallable]`, this package keeps the original names of interface implementation methods and does not allow overloads. The variable names for parameters and return values are decided by position (`Receive__int__string__p0`, `Receive__int__string__ret`), so they match even when the implementations use different parameter names

</details>

Using a form that is not supported is a compile error (only interface properties and events get a warning and are ignored).

What you cannot write:

- Interface properties and events
- Calls with `?.`
- ref / out / in / params parameters, generic methods
- Explicit interface implementation
- Serializing and syncing fields of interface types (and arrays of them) (`[SerializeField]`, `[UdonSynced]`). They give the error "`'target' : Fields of an interface type cannot be serialized or synced (…)`". To set one in the Inspector, receive it as `UdonSharpBehaviour` and cast it

  ```csharp
  [SerializeField] private UdonSharpBehaviour target;   // set in the Inspector
  IDamageable d = (IDamageable)target;
  ```

  Public fields are not an error, but they are not serialized and do not appear in the Inspector (they work when you assign them in code). Arrays start as null, as in C#
- `GetComponent<IFoo>()` and the other GetComponent methods (including `GetComponents`, `GetComponentInChildren`, `GetComponentInParent` and so on called on a GameObject). Interface types are rewritten to `object`, so as is they stop with an exception at run time. The same goes for [plain class](class.md) types. Get the component with a concrete UdonSharpBehaviour type, or receive it as `UdonSharpBehaviour` and use `is` / `as`, as below

  ```csharp
  Enemy enemy = GetComponent<Enemy>();           // get it with the concrete type
  IDamageable d = enemy;

  foreach (UdonSharpBehaviour b in GetComponents<UdonSharpBehaviour>())
  {
      IDamageable target = b as IDamageable;     // receive it as UdonSharpBehaviour and use as
      if (target != null)
          target.Damage(10, name);
  }
  ```
