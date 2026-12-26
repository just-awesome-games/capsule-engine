![Capsule Engine emblem with a gold crystal suspended inside a violet housing](https://raw.githubusercontent.com/just-awesome-games/capsule-engine/main/docs/assets/capsule-hero.png)

# Capsule Engine

Capsule is a deterministic, code-first 2D game engine for C#. Scenes are authored in code or as scene documents. Gameplay never touches the graphics host, and it runs in headless tests.

| Package | Purpose |
| --- | --- |
| `JAG.Capsule` | Host-free gameplay APIs: simulation, input, rendering and audio contracts, save documents, tile maps, collision, and the world of scenes and entities. It also carries the asset build and the build targets every game runs, and the source generators and analyzers. |
| `JAG.Capsule.Build` | The asset build as a library, for a game that extends it. An importer package implements its `IAssetImporter`, and a game's own build project configures `CapsuleBuild`. Most games never reference it. |
| `JAG.Capsule.Runtime` | The host a shell references, on SDL3 for Windows, Linux and macOS: window, device, clock, input sampling, renderer, sound playback, scene hosting, content and saves, and the `HostPlatform` a port overrides. |

Each package carries the [third-party notices](https://github.com/just-awesome-games/capsule-engine/blob/main/THIRD-PARTY-NOTICES.md).

Start with the [repository quickstart](https://github.com/just-awesome-games/capsule-engine#quick-start). The [README](https://github.com/just-awesome-games/capsule-engine#documentation) indexes the task pages.

Capsule is licensed under the [MIT License](https://github.com/just-awesome-games/capsule-engine/blob/main/LICENSE).
