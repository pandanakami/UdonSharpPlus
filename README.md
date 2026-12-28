<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Packages/com.pandanakami.udonsharpplus/Documentation~/images/logo-dark.svg">
    <img alt="UdonSharp Plus" src="Packages/com.pandanakami.udonsharpplus/Documentation~/images/logo.svg" height="72">
  </picture>
</h1>

English | [日本語](README.ja.md)

An editor extension for VRChat world creators that lets you write more of C# in UdonSharp. It is an unofficial extension and is not affiliated with UdonSharp or VRChat.

It patches the UdonSharp compiler with Harmony and rewrites your source into a form UdonSharp can handle, right before UdonSharp compiles it. The output is a regular Udon program, so nothing extra is needed on the VRChat client.

> **Experimental.** This package depends on UdonSharp internals, so it may stop working when the VRChat SDK changes. On an unsupported SDK it disables itself, and UdonSharp behaves as usual.

## Features

| Feature | Examples |
|---|---|
| Interfaces | `class Enemy : UdonSharpBehaviour, IDamageable`, `((IDamageable)target).Damage(10)`, `is` / `as`, implementing `[NetworkCallable]` methods |
| Plain classes<br>(not UdonSharpBehaviour)<br>*Can implement interfaces;<br>class inheritance is not supported | `new Bullet(pos)`, `b.Move(d)`, properties, static methods, arrays of classes |
| Generics | `class Pool<T>`, `static T Max<T>(List<T> list) where T : IComparable<T>` |
| List / Dictionary | `List<int>`, `Dictionary<string, Bullet>`, `foreach`, `TryGetValue` |
| Lambdas and LINQ | `list.Find(b => b.damage > 0)`, `list.Where(...).Select(...).ToList()`, `OrderBy`, `GroupBy`, `Sum` |
| Delegates | `delegate int Calc(int x);`, `Action`, `Func`, `Predicate`, `Comparison`, `d = enemy.Hit`, `d = x => x * k`, `d += F`, `list.Where(isBig)` |
| Local functions and anonymous methods | `int Twice(int x) => x * 2;` inside a method, `delegate (int x) { ... }` |
| Anonymous types | `var p = new { Name = "a", Hp = 10 };`, `p.Hp`, `list.Select(x => new { x.Name, x.Hp })`, `ToString()`, `Equals` |
| Tuples | `(int, string)`, `(1, "a")`, `var (lo, hi) = Range(list);`, `(a, b) = (b, a);`, `==`, `ToString` |
| Operator overloading | `public static Vec operator +(Vec a, Vec b)`, `a + b`, `a += b`, `==`, `implicit operator Vec(int v)` |
| Coroutines<br>*Cannot be written inside a plain class | `IEnumerator Open() { yield return new WaitForSeconds(1f); }`, `StartCoroutine(Open())`, `StopCoroutine(c)`, `WaitUntil`, `yield return StartCoroutine(Child())` |
| UniTask (`async` / `await`)<br>*Cannot be written inside a plain class | `async UniTask Open() { await UniTask.Delay(1000); }`, `await UniTask.WaitUntil(() => ready);`, `await Child();`, `Foo().Forget();` (rewritten to coroutines)<br>Wait for Udon features: `await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();`, `await VRCTween.TweenLocalPosition(door, to, 1f, VRCTweenEase.OutQuad).ToUniTask();`, `await loader.DownloadImage(url, material, this, textureInfo).ToUniTask();`<br>`VRCStringDownloader` and `RequestSerialization` have their own async forms: `var d = await this.LoadStringAsync(url);`, `var r = await this.RequestSerializationAsync();`<br>Cancellation: `await UniTask.Delay(1000, cancellationToken: cts.Token);`, `cts.CancelAfter(5000);`, `bool canceled = await Child(token).SuppressCancellationThrow();`, `try { await Child(token); } catch (OperationCanceledException) { }` |
| `switch` patterns | `case > 5:`, `case 1 or 2:`, `case var x when x > 100:`, `var s = n switch { < 0 => "neg", _ => "pos" };` |
| `[Conditional]` | `[Conditional("DEBUG_LOG")] void Log(string s)`: without the symbol, calls like `Log("x = " + x);` are removed along with their arguments (`Debug.Assert` too) |

```csharp
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.Components;

public interface IDamageable
{
    void Damage(int amount);
}

public class Slime : IDamageable
{
    public int hp = 30;
    public void Damage(int amount) { hp -= amount; Debug.Log($"Slime HP: {hp}"); }
}

public class Golem : IDamageable
{
    public int hp = 100;
    public void Damage(int amount) { hp -= amount / 2; Debug.Log($"Golem HP: {hp}"); }
}

public class Bullet
{
    public int damage;
    public Bullet(int damage) { this.damage = damage; }
}

public class Attacker : UdonSharpBehaviour
{
    private List<Bullet> _bullets = new List<Bullet>();
    private List<IDamageable> _enemies = new List<IDamageable>();

    private async UniTaskVoid Start()
    {
        _bullets.Add(new Bullet(5));
        _bullets.Add(new Bullet(20));
        int total = _bullets.Where(b => b.damage > 10).Sum(b => b.damage);

        _enemies.Add(new Slime());
        _enemies.Add(new Golem());
        foreach (IDamageable e in _enemies)
            await Hit(e, total);
    }

    private async UniTask Hit(IDamageable e, int amount)
    {
        await VRCTween.TweenLocalPosition(
            gameObject, Vector3.forward * 0.3f, 0.2f, VRCTweenEase.OutQuad
        ).ToUniTask();

        e.Damage(amount);
        
        await VRCTween.TweenLocalPosition(
            gameObject, Vector3.zero, 0.2f, VRCTweenEase.OutQuad
        ).ToUniTask();
    }
}
```

Anything a feature does not support is reported as a compile error. For exactly what you can write, see the [documentation](Packages/com.pandanakami.udonsharpplus/Documentation~/README.md).

## How it works

![Diagram: the U# compiler parses the U# source code, a rewrite step that UdonSharp Plus inserts with Harmony rewrites it, and the compiler then generates Udon Assembly, which the Udon VM on the VRChat client runs](Packages/com.pandanakami.udonsharpplus/Documentation~/images/how-it-works.en.svg)

The UdonSharp (U#) compiler parses your C# source and generates Udon Assembly. UdonSharp Plus uses Harmony to insert a "rewrite" step (orange in the diagram) in between. That step rewrites interfaces, plain classes, List and so on into code U# can handle (`object`, `object[]`, `DataList`, and so on).

The rewrite happens only in the editor. What the Udon VM runs on the VRChat client is a regular Udon program. For details, see [How it works](Packages/com.pandanakami.udonsharpplus/Documentation~/how-it-works.md).

## Requirements

- Unity 2022.3
- VRChat Worlds SDK 3.10.x (includes UdonSharp)

## Installation

1. Open the [listing page](https://pandanakami.github.io/UdonSharpPlus/) and click **Add to VCC**. VCC (VRChat Creator Companion) opens and asks you to add the repository.

   Or, in VCC, open **Settings** → **Packages** → **Add Repository** and add this URL:

   ```
   https://pandanakami.github.io/UdonSharpPlus/index.json
   ```

2. In your world project, open **Manage Project** and add **UdonSharp Plus**.

That's all. Nothing else is required. Optional settings (message language, compile-time notices and incremental compile) are in Project Settings > Udon Sharp Plus.

## Good to know

- All features are experimental. If something does not work as expected, the rewritten source in your project's `Library/UdonSharpPlus/` shows what your code was turned into.
- On an unsupported VRChat SDK, the console shows an error starting with `[UdonSharpPlus]` saying the package was disabled because UdonSharp internals changed. Update UdonSharp Plus when you see it.
- The package's error, warning and notice messages are in English by default. You can switch them to Japanese in Project Settings > Udon Sharp Plus. The documentation is available in both English and Japanese.
- To compile faster, by default only the files you changed and the files related to them are rewritten (incremental compile, experimental). If something does not compile correctly (a fix is not reflected, an unexpected error appears, ...), turn off "Compile only what changed" in Project Settings > Udon Sharp Plus. Tools > UdonSharpPlus > Compile All (U# full compile) also compiles everything again.

## Planned

These are planned but not supported yet. There is no fixed schedule, and the scope may change.

- Coroutines and UniTask (`async` / `await`) inside plain classes and static methods (for now they work only inside an `UdonSharpBehaviour`)
- Inheritance between plain classes (`class Boss : Enemy`, `virtual` / `override`)

## AI usage

UdonSharp Plus is made with generative AI (Anthropic's Claude Code). Much of the source code, tests and documentation was written by Claude Code, under the author's direction and review.

- UdonSharp Plus itself does not use AI. At compile time it only rewrites your source by fixed rules, and it does not connect to the network. The Udon program it outputs is made from the code you wrote.
- VRChat asks you to disclose AI usage when you upload a world ([AI Usage Disclosure](https://creators.vrchat.com/worlds/ai-usage-disclosure/)). VRChat's guidance lists using AI-made editor tools under "Other AI". Please read VRChat's guidance and decide for yourself how to disclose a world made with UdonSharp Plus.

## Disclaimer

The author accepts no liability whatsoever for any damage resulting from the use of UdonSharp Plus. Use it at your own risk.

- UdonSharp Plus is experimental software provided as is, without warranty of any kind (MIT License). Damage includes, for example, broken projects or worlds, lost data, and publishing a world that does not work correctly.
- UdonSharp Plus is an unofficial extension made by an individual. It is not affiliated with or endorsed by VRChat Inc. or the authors and team of UdonSharp. VRChat, UdonSharp, Unity, Harmony, and other names and trademarks belong to their respective owners.
- UdonSharp Plus changes how the UdonSharp compiler works inside the Unity Editor. VRChat SDK updates, or other editor extensions that modify UdonSharp, may cause it to stop working or to produce incorrect programs. Back up your project before installing it, and always test your world before publishing.
- It makes no changes to the VRChat client. The output is a regular Udon program.
- Please report problems you run into while using UdonSharp Plus to this repository's Issues, not to VRChat or UdonSharp.

## License

[MIT License](LICENSE) (Copyright (c) 2026 pandanakami)

This package does not include the VRChat SDK, UdonSharp, Harmony, Roslyn, or UniTask. It only references the copies that ship with the VRChat SDK; each is covered by its own license (VRChat SDK: https://hello.vrchat.com/legal/sdk).
