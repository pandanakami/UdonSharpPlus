<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Packages/com.pandanakami.udonsharpplus/Documentation~/images/logo-dark.svg">
    <img alt="UdonSharp Plus" src="Packages/com.pandanakami.udonsharpplus/Documentation~/images/logo.svg" height="72">
  </picture>
</h1>

[English](README.md) | 日本語

UdonSharp で書ける C# を増やす、VRChat ワールド制作向けのエディタ拡張です。UdonSharp の非公式の拡張で、UdonSharp・VRChat の公式のものではありません。

UdonSharp のコンパイラに Harmony でパッチを当て、UdonSharp がコンパイルする前に、ソースを UdonSharp が扱える形に書き換えます。出力されるのは通常の Udon プログラムなので、VRChat のクライアント側には何も要りません。

> **実験段階です。** UdonSharp の内部 API に依存しているため、VRChat SDK のバージョンが変わると動かなくなる可能性があります。対応していない SDK では自動で無効になり、素の UdonSharp と同じ動きになります。

## できること

| 機能 | 例 |
|---|---|
| インタフェース | `class Enemy : UdonSharpBehaviour, IDamageable`、`((IDamageable)target).Damage(10)`、`is`／`as`、`[NetworkCallable]` の実装 |
| 普通のクラス<br>（UdonSharpBehaviour 以外）<br>※インタフェースは実装できます。<br>クラスの継承は未対応 | `new Bullet(pos)`、`b.Move(d)`、プロパティ、static メソッド、クラスの配列 |
| ジェネリクス | `class Pool<T>`、`static T Max<T>(List<T> list) where T : IComparable<T>` |
| List / Dictionary | `List<int>`、`Dictionary<string, Bullet>`、`foreach`、`TryGetValue` |
| ラムダ・LINQ | `list.Find(b => b.damage > 0)`、`list.Where(...).Select(...).ToList()`、`OrderBy`、`GroupBy`、`Sum` |
| デリゲート | `delegate int Calc(int x);`、`Action`、`Func`、`Predicate`、`Comparison`、`d = enemy.Hit`、`d = x => x * k`、`d += F`、`list.Where(isBig)` |
| ローカル関数・匿名メソッド | メソッドの中の `int Twice(int x) => x * 2;`、`delegate (int x) { ... }` |
| 匿名型 | `var p = new { Name = "a", Hp = 10 };`、`p.Hp`、`list.Select(x => new { x.Name, x.Hp })`、`ToString()`、`Equals` |
| タプル | `(int, string)`、`(1, "a")`、`var (lo, hi) = Range(list);`・`(a, b) = (b, a);`、`==`・`ToString` |
| 演算子のオーバーロード | `public static Vec operator +(Vec a, Vec b)`、`a + b`・`a += b`・`==`、`implicit operator Vec(int v)` |
| コルーチン<br>※普通のクラスの中には書けません | `IEnumerator Open() { yield return new WaitForSeconds(1f); }`、`StartCoroutine(Open())`、`StopCoroutine(c)`、`WaitUntil`、`yield return StartCoroutine(Child())` |
| UniTask（`async` / `await`）<br>※普通のクラスの中には書けません | `async UniTask Open() { await UniTask.Delay(1000); }`、`await UniTask.WaitUntil(() => ready);`、`await Child();`、`Foo().Forget();`（コルーチンに書き換えて動かします）<br>Udon の機能を待つ：`await VRCAsyncGPUReadback.Request(tex, 0, this).ToUniTask();`、`await VRCTween.TweenLocalPosition(door, to, 1f, VRCTweenEase.OutQuad).ToUniTask();`、`await loader.DownloadImage(url, material, this, textureInfo).ToUniTask();`<br>`VRCStringDownloader`・`RequestSerialization` には、独自の async の書き方を用意しました：`var d = await this.LoadStringAsync(url);`、`var r = await this.RequestSerializationAsync();`<br>キャンセル：`await UniTask.Delay(1000, cancellationToken: cts.Token);`、`cts.CancelAfter(5000);`、`bool canceled = await Child(token).SuppressCancellationThrow();`、`try { await Child(token); } catch (OperationCanceledException) { }` |
| `switch` のパターン | `case > 5:`、`case 1 or 2:`、`case var x when x > 100:`、`var s = n switch { < 0 => "neg", _ => "pos" };` |
| `[Conditional]` | `[Conditional("DEBUG_LOG")] void Log(string s)`：シンボルがなければ、`Log("x = " + x);` の呼び出しが引数ごと消える（`Debug.Assert` も） |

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

どの機能も、対応していない書き方はコンパイルエラーになります。何がどこまで書けるかは、[ドキュメント](Packages/com.pandanakami.udonsharpplus/Documentation~/README.ja.md)を見てください。

## 仕組み

![仕組みの図：U# ソースコードを U# コンパイラが構文解析し、UdonSharp Plus が Harmony で差し込んだ段で書き換えてから、Udon Assembly を生成する。VRChat クライアントの Udon VM はそれを動かす](Packages/com.pandanakami.udonsharpplus/Documentation~/images/how-it-works.ja.svg)

UdonSharp（U#）のコンパイラは、C# のソースを構文解析して、Udon Assembly を生成します。UdonSharp Plus は Harmony を使って、その途中に「書き換え」の段（図のオレンジ）を差し込みます。そこで、インタフェース・普通のクラス・List などを、U# が扱える書き方（`object`、`object[]`、`DataList` など）に書き換えます。

書き換えはエディタの中だけで行われます。VRChat クライアントの Udon VM が動かすのは、通常の Udon プログラムです。詳しくは[仕組み](Packages/com.pandanakami.udonsharpplus/Documentation~/how-it-works.ja.md)を見てください。

## 必要なもの

- Unity 2022.3
- VRChat Worlds SDK 3.10.x（UdonSharp を含む）

## 導入方法

1. [リスティングのページ](https://pandanakami.github.io/UdonSharpPlus/)で **Add to VCC** を押します。VCC（VRChat Creator Companion）が開き、リポジトリを追加する画面になります。

   または、VCC の **Settings** → **Packages** → **Add Repository** で、次の URL を追加します。

   ```
   https://pandanakami.github.io/UdonSharpPlus/index.json
   ```

2. ワールドのプロジェクトの **Manage Project** で、**UdonSharp Plus** を追加します。

これだけで有効になります。ほかに必要な設定はありません。文言の言語・コンパイル時の注意・変更分だけのコンパイルは、Project Settings > Udon Sharp Plus で変えられます。

## 知っておいてほしいこと

- どの機能も実験的です。思ったとおりに動かないときは、書き換え後のソース（プロジェクトの `Library/UdonSharpPlus/`）を見ると、何に書き換わったか分かります。
- 対応していない VRChat SDK では、コンソールに `[UdonSharpPlus]` で始まる、UdonSharp の内部が変わっているため無効にした、というエラーが出ます。そのときは UdonSharp Plus を更新してください。
- 本パッケージが出すエラー・警告・注意の文言は、既定では英語です。Project Settings > Udon Sharp Plus で日本語にできます。ドキュメントは、英語と日本語の両方があります。
- コンパイルを速くするため、既定では、直したファイルと、それに関係するファイルだけを書き換えます（変更分だけのコンパイル。試験的）。直したのに反映されない、身に覚えのないエラーが出る、など、正しくコンパイルされないときは、Project Settings > Udon Sharp Plus の「変更分だけコンパイルする」をオフにしてください。メニューの Tools > UdonSharpPlus > Compile All (U# full compile) で、全部をコンパイルし直すこともできます。

## 対応予定

次のものに対応する予定です（まだ使えません）。時期は決まっておらず、内容も変わることがあります。

- コルーチン・UniTask（`async` / `await`）を、普通のクラスや static メソッドの中に書けるようにすること（今は `UdonSharpBehaviour` の中だけです）
- 普通のクラスの継承（`class Boss : Enemy`、`virtual` / `override`）

## AI の使用について

UdonSharp Plus は、生成 AI（Anthropic の Claude Code）を使って作っています。ソースコード・テスト・ドキュメントの多くは、作者の指示と確認のもとで Claude Code が書いたものです。

- UdonSharp Plus 自体は AI を使いません。コンパイルのときにしているのは、決まった規則でのソースの書き換えだけで、ネットワークにもつなぎません。出力される Udon プログラムは、あなたが書いたコードから作られます。
- VRChat では、ワールドをアップロードするときに AI の使用を申告します（[AI Usage Disclosure](https://creators.vrchat.com/worlds/ai-usage-disclosure/)）。VRChat の説明では、AI で作られたエディタツールを使ったことは「Other AI」に入ります。UdonSharp Plus を使ったワールドをどう申告するかは、VRChat の説明を見て、ご自身で決めてください。

## 免責事項

UdonSharp Plus を使うことによって生じたいかなる損害についても、作者は一切の責任を負いません。自己責任でお使いください。

- UdonSharp Plus は実験段階のソフトウェアで、現状のまま、何の保証もなく提供します（MIT License）。損害には、プロジェクトやワールドが壊れる、データが失われる、正しく動かないワールドを公開してしまう、などを含みます。
- UdonSharp Plus は個人が作った非公式の拡張です。VRChat Inc.、UdonSharp の作者・開発チームとは関係がなく、承認も受けていません。VRChat・UdonSharp・Unity・Harmony などの名前と商標は、それぞれの権利者のものです。
- UdonSharp Plus は、Unity エディタの中で UdonSharp のコンパイラの内部処理を書き換えます。VRChat SDK の更新や、UdonSharp に手を入れるほかのエディタ拡張との組み合わせで、動かなくなる・正しくないプログラムができるおそれがあります。導入前にプロジェクトをバックアップし、ワールドを公開する前には必ず動作を確かめてください。
- VRChat のクライアントには何も手を加えません。出力されるのは通常の Udon プログラムです。
- UdonSharp Plus を使っていて起きた問題は、VRChat や UdonSharp ではなく、このリポジトリの Issues に報告してください。

## ライセンス

[MIT License](LICENSE)（Copyright (c) 2026 pandanakami）

このパッケージには、VRChat SDK・UdonSharp・Harmony・Roslyn・UniTask は含まれていません。これらは VRChat SDK に同梱されたものを参照しているだけで、それぞれのライセンスに従います（VRChat SDK：https://hello.vrchat.com/legal/sdk ）。
