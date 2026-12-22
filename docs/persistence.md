# Persistence

After this page you can declare a save document, write it at a save moment, read it back at boot, and
say where the files go. Each type's XML docs hold its rules.

## Declare a document

`Run.Saves` is one store of named JSON documents: settings, a slot, a profile are names. A game declares
each as a `SaveKey<T>` over its own `JsonSerializerContext`, beside the rest of its declarations at its
assembly root:

```csharp
public sealed record GameSettings
{
    public bool SoundOn { get; set; } = true;
}

public static class GameSaves
{
    /// <summary>The settings document. A first run reads the default settings.</summary>
    public static readonly SaveKey<GameSettings> Settings =
        new("settings", GameSaveContext.Default.GameSettings, new GameSettings());
}

[JsonSerializable(typeof(GameSettings))]
internal sealed partial class GameSaveContext : JsonSerializerContext;
```

That context is the one every NativeAOT application declares for its JSON. Capsule adds nothing to it. A document's
properties are declared with `set`, not `init` (`CAP106`).

## Write it and read it

A document is a snapshot of live state, written at a save moment: a checkpoint, the options screen, quit.
Gameplay mutates entities, not the document.

```csharp
GameSettings stored = Run.Saves.Read(GameSaves.Settings);
GameSettings settings = stored with { SoundOn = !stored.SoundOn };

Run.Saves.Write(GameSaves.Settings, settings);
Run.Audio.SetVolume(AudioBuses.Sfx, settings.SoundOn ? 1f : 0f);
```

The host restores every document before the first scene composes. A scene reads its own state from
`OnStart` on:

```csharp
protected override void OnStart() =>
    Run.Audio.SetVolume(AudioBuses.Sfx, Run.Saves.Read(GameSaves.Settings).SoundOn ? 1f : 0f);
```

The save moment at quit is the game scene's `OnStop`. It runs once however the run ends, a crash
included, and what it writes goes out in the host's last save flush. `Run.TotalSeconds` there is the
run's whole simulated length:

```csharp
protected override void OnStop()
{
    Profile profile = Run.Saves.Read(GameSaves.Profile);
    profile.PlayedSeconds += Run.TotalSeconds;
    Run.Saves.Write(GameSaves.Profile, profile);
}
```

Split documents by how often they change: settings, a profile, a slot. Inside one document, each system
contributes and reads back its own part.

## When a write lands

A step never waits for the disk. After each step the host hands its writes to a writer thread, which starts at most
one batch a second. Writes in between coalesce: only a document's latest version lands, and once a document has been
read or written, writing what it already holds writes nothing. A slider may write the settings document on every
change. A medium that fails logs one warning and retries with each batch. When the run ends, the host writes everything
pending at once and keeps trying for up to four seconds, then warns if any of it may not have landed.

## On disk

Each document is a plain JSON file, `<name>.save.json` in the saves directory, beside a backup of the
previous write. Each write reaches the disk before it replaces the file. The game's document sits verbatim
under `document` and can be edited by hand:

```json
{
  "metadata": {
    "createdAt": "2026-09-17T10:00:00+01:00",
    "updatedAt": "2026-09-18T11:30:00-07:00"
  },
  "document": {
    "SoundOn": true
  }
}
```

A save written by an older build still loads, as `SaveKey<T>` states.

A file that is not valid UTF-8 JSON is set aside as `<name>.save.json.corrupt` when the run boots. A document that is
JSON its type cannot hold, such as an enum member the type lacks or a value a setter throws on, is set aside at its
first read. Either way the backup takes its place, or with no backup that reads the document is absent, and a warning
names it. An absent document reads as the key's fallback, `TryRead` reports it, and a key with no fallback throws
`KeyNotFoundException` from `Read`. A game catches no exception for a restored document that does not read. The one that
propagates is a `NotSupportedException`, which the serializer throws for a type it cannot build.

## Where the files go

In reach order, each lever overriding the one above it:

1. The local folder's `saves` subfolder, the folder slugged from the game's name:
   `%LOCALAPPDATA%\my-game\saves` on Windows, `$XDG_DATA_HOME/my-game/saves` (else
   `~/.local/share/my-game/saves`) on Linux, `~/Library/Application Support/my-game/saves` on macOS.
   `crash.log` sits beside `saves`. A storefront's cloud sync that mirrors a folder, such as Steam
   Auto-Cloud, points at this directory and syncs `*.save.json` and `*.save.json.bak`.
2. `EngineBuilder.WithLocalFolder(name)` renames the folder. A game renamed after release keeps its
   saves with it.
3. `EngineBuilder.WithSaveDirectory(path)`, or `--saves <dir>`, moves the saves directory itself: a
   portable build, a fresh-install playtest.
4. `EngineBuilder.WithSaveStorage(ISaveStorage)` replaces the medium for one shell. The default medium
   is the platform's `OpenSaveStorage`, and a port that mounts a container answers with its
   own ([`architecture.md`](architecture.md#platforms)).
