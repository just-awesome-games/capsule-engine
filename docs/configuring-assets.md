# Configuring assets

After this page you can change how a texture is stored and sampled, pack textures onto atlases, and set
a value for a whole folder or for one file. The schemas ([Editor completion](#editor-completion)) hold each
setting's values and default.

## Config files

Assets take the engine's defaults, and most games write no config file. A game changes a default with
optional JSON files anywhere under `Assets/`. Textures are the only kind with settings today: `atlas`,
`format`, `sampling` and `compression`.

A file named `.config.json`, with nothing before the dot, configures every asset in its folder and in
every folder below it. Its top-level keys are asset kinds:

```json
{ "texture": { "atlas": "game", "sampling": "point" } }
```

A sidecar `<file>.<ext>.config.json` configures the one asset file it names beside it. It holds that
asset's settings directly, with no kind key. `mask.png.config.json` configures `mask.png`:

```json
{ "format": "r8" }
```

A sidecar's name folds case the way a key does. A config file ships nothing and names no `CapsuleAssets`
member.

## The nearest file wins

Each setting resolves on its own. The engine default applies first, then each `.config.json` from
`Assets/` down to the asset's folder, then the asset's sidecar. A nearer value replaces a farther one. A
file omits a setting to inherit it, and writes the default's spelling to set an inherited value back.

```text
Assets/.config.json                   { "texture": { "atlas": "game", "sampling": "point" } }
Assets/Backdrops/sky.png.config.json  { "atlas": false, "sampling": "linear" }
```

Every texture packs onto `game` and samples the nearest texel, except `Backdrops/sky.png`. It ships on its
own and samples linearly. A texture's `CapsuleAssets` member summary names each setting that is not its
default and the file that set it.

## Texture settings

A game drawn with `WithPixelPerfect` sets `"sampling": "point"` in its root `.config.json`
([`rendering.md`](rendering.md)). The engine's sprite shader draws an `r8` texture as white at that
coverage, and [`shaders.md`](shaders.md) shows how a shader of your own reads one.

## Compression

`"compression": "bc7"` holds an rgba texture on the GPU as BC7 blocks, in a quarter of the memory, and
a preload uploads a quarter of the bytes. The default, `false`, keeps every texel exact. Every GPU
Capsule targets samples BC7, and a game shipping a compressed texture to a device that cannot fails at
boot, naming the setting.

BC7 suits large painted art: backdrops, parallax layers and HD sprites. It costs a little quality, most
at soft alpha edges. It never decodes a texel brighter than its alpha, and a cut-out keeps a clean edge.
Pixel art drawn at a whole-number scale gains less and shows the loss more. An `r8` texture is refused
`"bc7"`, and a font's page is never compressed. A cursor image's texture stays uncompressed, since the
host reads its texels back ([`input.md`](input.md#the-cursor)).

A compressed texture ships as a `.dds` file of a byte a texel, whatever the art. Detailed art usually
ships smaller than its PNG, and flat, smooth or mostly clear art that a PNG holds in less grows on disk.
One that no atlas packs ships as a page of its own, padded out to whole 4x4 blocks. An atlas packs its compressed members onto pages of their own, and a draw switches pages
between a compressed member and an uncompressed one. Compress a whole atlas or none of it.

## Atlases

An atlas is a build-time packing of textures onto shared pages, and game code never sees it. A file
`<name>.atlas.json` anywhere under `Assets/` declares the atlas `<name>`, and a texture joins it through its
`atlas` setting. An atlas file holds the atlas's own settings: `maxSize`, the largest extent a page reaches,
or `{}` for every default. These two files pack every texture onto one atlas:

```text
Assets/Atlases/game.atlas.json   {}
Assets/.config.json              { "texture": { "atlas": "game" } }
```

Adding, splitting or removing an atlas changes no C#, no shader and no document. The runtime serves a
packed handle from its page, to a sprite and to a material's texture parameter alike. Members of one
atlas holding the same texels, format, sampling and compression share one place on a page.

Linear sampling, scaling and tiling at a packed region's edge read no neighbour. A page holds one format,
one sampling and one compression, and members differing in any pack onto separate pages. Pages ship under
`assets/atlases/`, and a packed member does not ship on its own.

## Editor completion

The engine's repository publishes a JSON Schema for each authored file shape. A file names its schema
with a `"$schema"` key at its root, and an editor then completes and documents every setting:

```json
{ "$schema": "https://raw.githubusercontent.com/just-awesome-games/capsule-engine/main/schemas/folder.config.schema.json" }
```

A sidecar names `texture.config.schema.json`, an atlas file `atlas.schema.json`, a sprite sheet
`sheet.schema.json`, an animation library `anim.schema.json`, a baked font `font.schema.json`, a scene document
`scene.schema.json`, a tile set `tileset.schema.json`, a tile map `tilemap.schema.json` and a string table
`strings.schema.json` at the same address. The build ignores the value. Copies to read are staged beside Capsule's
API reference
([Consuming Capsule](build-and-publish.md#consuming-capsule)).
