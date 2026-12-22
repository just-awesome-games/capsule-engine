# Contributing to Capsule

Capsule is developed for JAG Studios' games in public. A change is accepted when it improves an existing engine capability or its documentation. A new subsystem, hook or option is admitted by a consuming game's need or by what any developer expects of a 2D engine. Open an issue for one first. The rules a change is held to are in [`AGENTS.md`](AGENTS.md).

## Setup

Install a .NET 10 SDK on Windows, macOS or Linux. [`global.json`](global.json) accepts 10.0.403 and any later feature band. A distribution's own package, such as Ubuntu's `dotnet-sdk-10.0`, carries only the first feature band and is too old. Then, once per clone:

```text
git config core.hooksPath .githooks
```

Until this is set, Git ignores `.githooks/` and a commit passes with no report.

A NativeAOT publish on Windows needs the native toolchain [`docs/build-and-publish.md`](docs/build-and-publish.md#publishing) names.

## The gate

[`.githooks/pre-commit`](.githooks/pre-commit) gates every commit: the whitespace check, a locked restore, then the build and the tests in Release. The whitespace check reads no project and skips code under a defined `#if`. The build holds style through `.editorconfig`, except for qualification and predefined types, and the tests hold using order. CI adds the whole `dotnet format` pass, which sees all of it, and pack, then on Windows, Linux and macOS NativeAOT publishes of the sample shell from those packages, which it plays. The smoke, `tests/Capsule.AotSmoke`, asserts both directions of the `CapsuleShipping` axis. CI runs it once from an ordinary build and once published on Linux. Releases follow [`RELEASING.md`](RELEASING.md).

The runtime embeds its sprite shader precompiled in every GPU format, as the files under `src/Capsule.Runtime/Rendering/Shaders/`. A test fails when the shader template, compiler or tools change them. Running the tests with `CAPSULE_UPDATE_ENGINE_SHADER=1` regenerates the files. Review them and commit them.

`Capsule.Runtime` refuses an implicit location or a native binding at compile time through its banned-API list, [`src/Capsule.Runtime/BannedSymbols.txt`](src/Capsule.Runtime/BannedSymbols.txt). Its `Platform/` folder alone is exempt, and holds the SDL3 binding and the operating-system calls the default platform makes.

Wall-clock performance is measured by hand with [`tests/Capsule.Bench`](tests/Capsule.Bench/README.md), which keeps the last full record of each lane.

By contributing, you agree that your contribution is licensed under the [MIT License](LICENSE).
