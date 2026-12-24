# Assets

After this page you can add a texture, a sprite sheet, a sound and a font to a game, name each from C#
with no string in sight, and control what is loaded when. Each type's XML docs hold its rules.

An asset is a file under the logic project's `Assets/`. The build names each one in the generated
`CapsuleAssets`, as `CapsuleAssets.<Folder>.<Name><Kind>`, and ships what the game loads.

| Extension | Asset type | Example file and its member |
| --- | --- | --- |
| `.png` | A texture | `Textures/lamp.png` is `CapsuleAssets.Textures.LampTexture`, a `TextureHandle` |
| `.sheet.json` | A sprite sheet | `Sprites/lamp.sheet.json` is `CapsuleAssets.Sprites.LampSheet`, a class of frames, clips and sockets |
| `.anim.json` | An [animation library](animation.md#animation-libraries) | `Animations/door.anim.json` is `CapsuleAssets.Animations.DoorAnim`, holding its `Library` and `Clips` |
| `.wav`, `.ogg` | A sound | `Audio/click.wav` is `CapsuleAssets.Audio.ClickSound`, an `AudioClip` |
| `.font.json`, `.fnt` | A [font](#fonts) | `Fonts/menu.font.json` is `CapsuleAssets.Fonts.MenuFont`, a `BitmapFont` |
| `.fx` | A shader | `Shaders/fade.fx` is `CapsuleAssets.Shaders.FadeShader`, a `Shader` |
| `.fxh` | [Shader code](shaders.md#sharing-code) that shaders include | Not named |
| `.scene.json` | A scene document | `Scenes/hall.scene.json` is `CapsuleAssets.Scenes.HallScene`, a `SceneKey` |
| `.tileset.json` | A tile set | `Tilesets/cave.tileset.json` is `CapsuleAssets.Tilesets.CaveTileSet`, a class of its named tiles' keys |
| `.tilemap.json` | A tile map | No member. A scene document names its path |
| `.strings.json` | One language's [texts](localization.md) | Each key of the source language is a `CapsuleStrings` member, a `TextKey` |
| `.config.json` | [Configuration](configuring-assets.md) of textures | Not named |
| `.atlas.json` | An [atlas](configuring-assets.md#atlases) declaration | Not named |
| `Icon.png` at the root | The [application icon](build-and-publish.md#application-icons-and-manifest), not a texture | Not named |

One extension is one kind of asset. Variation within a kind is configuration.

Every JSON file above takes `//` and `/* */` comments, which the build never ships.

## Named assets

Assets are authored anywhere under `Assets/` in the logic project, organized any way the game likes.
`CapsuleAssets` mirrors that tree, one nested class per folder, and names each file for its name and its
type. A lamp's texture, sheet and sound can share a name and sit together in `Lamp/`. An editor's own
sources can sit beside what it exports, because the build reads only the extensions above and those an importer claims.

A key is a file's path below `Assets/`, forward slashes and no extension, with every folder and the file
name normalized to the kebab form of the identifier it names. `Props/Lamp.png` and `props/lamp.png` are
one texture with one key `props/lamp`, one member `CapsuleAssets.Props.LampTexture`, and one shipped
path `assets/props/lamp.png`. `Stage1`, `stage1` and `stage-1` are one segment, `stage-1`. The runtime
sees keys only. A document names an asset by key and extension, as `"props/lamp.png"`, in any spelling of
the key. Two files of one type keying the same, such as `click.wav` and `click.ogg`, fail the build.

What ships beside the executable is the same tree under `assets/`: a texture, an `.ogg` or a float `.wav`
as authored, and a scene document, shader, `r8` texture or integer `.wav` in its compiled form. A sheet, an animation library and a font's description
compile into the game and ship nothing.

## Textures

A `Sprite` is a region of a texture with its own pivot, and it may read that region mirrored:

```csharp
private static readonly Sprite Bulb = new(CapsuleAssets.Textures.LampTexture, new TextureRegion(0, 0, 16, 16), new Vector2(8f, 16f));
```

A texture's atlas, format, sampling and compression are set in config files ([`configuring-assets.md`](configuring-assets.md)).

## Sprite sheets

A `*.sheet.json` cuts frames from one texture and compiles into game code, `Sprites/lamp.sheet.json` as
`CapsuleAssets.Sprites.LampSheet`. Its format, its units and playing its clips are
[`animation.md`](animation.md#sprite-sheets). An importer converting another editor's sheets converts to
those units.

## Audio

A sound is a `.wav` or an `.ogg`. The build measures each into an `AudioClip` carrying its duration and
any loop region the file declares. Playing them is [`audio.md`](audio.md).

A `.wav` of 8-, 16-, 24- or 32-bit integer samples ships as FLAC, `Audio/click.wav` as
`assets/audio/click.flac`. FLAC is lossless, and the host decodes it to the source's exact samples when the
clip loads. A stereo integer `.wav` whose two channels match sample for sample ships and is held as one channel,
in half the memory, and plays exactly as the stereo it was authored as, pan included. A `.wav` of float
samples, which FLAC cannot carry, ships as authored, and one holding a NaN or infinite sample
fails the build. The clip keeps its `.wav` name in code and in scene documents.

An `.ogg` ships as authored. The build decodes it whole with the decoder the host runs, checking every
page's checksum, and its duration is the samples it decodes to. A file the host would refuse fails the
build: more than one logical stream, more than two channels, a lost or damaged page, or floor type 0,
which no encoder has written since 2002.

## Fonts

A font is baked at one size from a TrueType or OpenType face, named by a `<name>.font.json`:

```json
{ "face": "PressStart2P-Regular.ttf", "size": 8, "antialias": false }
```

`size` is the em in canvas pixels. A pixel-art game bakes a pixel font at its design size, or a whole
multiple of it, with `antialias` set to `false`, and every edge then lands on a whole pixel. A smooth face
baked a few pixels tall rounds its strokes into blur or broken stems, and suits a high-resolution canvas. A
font carries printable ASCII, Latin-1 and every character the string tables use, in every language. A
display font sets `tables` to `false`. `characters` adds text no table holds, and `fallback` lists faces
that supply what the face lacks. Each size is a file of its own over the same face, and the face never
ships. A character a font lacks draws its replacement glyph, U+FFFD else `?`, with a warning in a
development build.

A font drawn by hand is a BMFont `.fnt` description, text flavour, and the `.png` pages it names beside it.
Either way, the metrics, glyphs and kerning compile into the logic assembly as a `BitmapFont`, and a page
is an ordinary texture that no atlas packs, sampled as its folder's settings say. Drawing text is
[`rendering.md`](rendering.md#text).

## Shaders

A shader is an `.fx`, a fragment function the build wraps in the engine's sprite shader and compiles
([`shaders.md`](shaders.md)). It compiles once per GPU format, as `.spirv.shader`,
`.dxil.shader` and `.msl.shader`, a publish ships the formats its
[runtime identifier](build-and-publish.md#publishing) reads, and its member carries the parameters the build read from it. Shaders
compile on any desktop operating system with nothing to install.

## Loading and residency

A scene collects what it needs before it starts, and the runtime preloads it at the scene boundary on
worker threads. The scene starts once the last file has landed.

A scene, entity or component class preloads every sound, texture, sprite, clip, variant, font and shader
that its own code and its base classes' code read from `CapsuleAssets`, such as a clip it plays through
`Run.Audio`. `[ManualPreloads]` turns this off for one class that names many assets and shows one. What
code cannot show is declared by hand: an asset chosen by data, a pool, one read through a helper class,
and one a private nested class reads. `Scene.CollectAssets`, `Entity.CollectAssets` and
`Component.CollectAssets` are the hooks:

```csharp
protected override void CollectAssets(AssetCollection assets) => assets.Add(_texture);
```

A scene opened with a payload reads it as `EntryPayload` in its hook. A scene showing one of several
figures declares only the one its payload names:

```csharp
protected override void CollectAssets(AssetCollection assets)
{
    if (EntryPayload is Portrait portrait)
    {
        assets.Add(portrait.Texture);
    }
}
```

The engine's renderers, audio sources, labels and materials also declare what they hold. An entity that
attaches its components in its constructor is preloaded with them. A scene's pool is declared with
`assets.Pool<T>(capacity)` ([Pooling](entities.md#pooling)), and an `EntityPool<T>` a
spawner holds is forwarded from its hook. A resource the scene did not collect loads on first use, logs
that at info, and stays cached for the rest of the scene.

The outgoing scene's resources are released at transition or exit, except those the incoming preload also
uses. A packed texture is resident as its atlas page. A headless run collects the same way and loads no
media. `Scene.CollectPreloads` lets a test read what a scene preloads, with or without a payload. A prefetch and a
payload's part in a preload are [`scenes.md`](scenes.md#changing-scenes).
