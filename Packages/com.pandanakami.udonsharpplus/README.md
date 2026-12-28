<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Documentation~/images/logo-dark.svg">
    <img alt="UdonSharp Plus" src="Documentation~/images/logo.svg" height="72">
  </picture>
</h1>

English | [日本語](README.ja.md)

An editor-only package that expands the C# you can write in UdonSharp (interfaces, plain classes, generics, List / Dictionary, LINQ, coroutines and more). It patches the UdonSharp compiler with Harmony and rewrites your source into a form UdonSharp can handle. The output is a regular Udon program, so nothing is needed on the VRChat client side. It also contains a small Runtime assembly (`UdonSharpPlus.Runtime`) that only holds declarations such as `ToUniTask()`; the rewrite replaces them with other code, so they do not remain in the Udon program.

> **This is experimental.** It targets VRChat Worlds SDK 3.10.x. The author accepts no responsibility for any damage caused by using it ([Disclaimer](https://github.com/pandanakami/UdonSharpPlus/blob/main/README.md#disclaimer)).

- Installation and overview: [repository README](https://github.com/pandanakami/UdonSharpPlus/blob/main/README.md) ([日本語](https://github.com/pandanakami/UdonSharpPlus/blob/main/README.ja.md))
- Detailed documentation: [Documentation~/README.md](Documentation~/README.md) in this folder

## License

[MIT License](LICENSE.md) (Copyright (c) 2026 pandanakami)

This package does not include the VRChat SDK, UdonSharp, Harmony, Roslyn or UniTask. It only references the copies bundled with the VRChat SDK, and each is subject to its own license (VRChat SDK: https://hello.vrchat.com/legal/sdk ).
