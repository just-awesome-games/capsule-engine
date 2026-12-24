# Scenes

After this page you can author a scene as a document, a class or both, place entities in it, and move
between scenes. Each type's XML docs hold its rules.

A scene is one world: its ordered contents and a camera. A `*.scene.json` scene document is its serialized
form, data carrying no behaviour. The engine's tile map is placed like any other entity.

## Authoring model

Data and behaviour are separate halves, and a game takes either or both:

| Combination | What the game writes | How it boots |
| --- | --- | --- |
| Document only | `Assets/Scenes/test.scene.json` in the logic project | `RunScene(CapsuleAssets.Scenes.TestScene)` composes a plain `Scene` from it. |
| Document naming a `baseScene` | that document, naming an abstract `class Base : Scene` | The generator emits a sealed scene deriving from `Base` and composes it from the document. |
| Document and class | that document, plus `class Test : Scene` in `MyGame.Scenes` with the constructor `public Test(SceneContent content) : base(content)` | `RunScene(CapsuleAssets.Scenes.TestScene)` loads the document and constructs `Test`. `RunScene<Test>()` also works. |
| Class only | `class Test : Scene` with a public parameterless constructor | `RunScene<Test>()` runs the scene as it builds itself. |

Name a document by its key even when a class claims it. The key survives adding or removing the class.

The `SceneContent` constructor is the opt-in, and any other parameter it takes is optional. A class taking one
claims the document at the path its namespace names under `Assets/`, keyed as
[Entries and composition](#entries-and-composition) states.
`MyGame.Scenes.Test` claims `Assets/Scenes/test.scene.json`. A class declaring both constructor shapes is a compile error.

Every document has a generated `SceneKey` in `CapsuleAssets`, one nested class per folder.
`Assets/Scenes/halls/hall.scene.json` is `CapsuleAssets.Scenes.Halls.HallScene`, whose `Name` is
`scenes/halls/hall`. `--scene` takes a scene class name or a document key, and a class name wins when a
value is both.

## Format

A document is a tree of objects: the scene, its entries, and any object a member holds. This one places a
tile map, a lamp, a switch that names the lamp, and a door to the hall:

```json
{
  "size": [320, 180],
  "ambient": "#484c68",
  "entities": [
    {
      "type": "tile-map",
      "tiles": "scenes/room/terrain.tilemap.json",
      "zIndex": -10,
      "collider": true
    },
    { "id": "hall-lamp", "type": "lamp", "x": 16, "y": 8, "color": "#ffd08a" },
    { "type": "switch", "x": 32, "y": 8, "lamp": "hall-lamp" },
    { "type": "door", "x": 48, "y": 0, "destination": "scenes/halls/hall" }
  ]
}
```

The game declares the three entity classes in `MyGame.Entities`:

```csharp
public sealed class Lamp : Entity
{
    [Authorable]
    public ColorRgba Color { get; set; } = ColorRgba.White;

    public Lamp(EntitySpawn spawn) : base(spawn) { }
}

public sealed class Switch : Entity
{
    [Authorable]
    public Lamp? Lamp { get; set; }

    public Switch(EntitySpawn spawn) : base(spawn) { }
}

public sealed class Door : Entity
{
    [Authorable(Required = true)]
    public SceneKey Destination { get; set; }

    public Door(EntitySpawn spawn) : base(spawn) { }
}
```

Each JSON object is a C# object. Its reserved keys are structure, and every other key sets the member of that name
its class marks `[Authorable]`:

| Object | Reserved keys | Every other key sets a member of |
| --- | --- | --- |
| The document | `$schema`, `baseScene`, `entities` | the composing scene: the class claiming the document, the `baseScene` it names, or `Scene`, whose own are `size`, `clearColor`, `ambient`, `unlit` and `camera` |
| An entry | `type`, `id`, `name`, `x`, `y`, `rotation` (degrees), `scale`, `zIndex`, `zIndexIsAbsolute`, `scrollFactor`, `scrollOffset`, `visible`, `tint`, `unlit`, `children` | the entity class its `type` names |
| A member's object | `type` | the object the member holds, or else a new one of the member's class or of the subclass its `type` names |

The order of the entries is part of the scene. They are built and stepped from the top of the file down, and the order
breaks ties in [draw order](rendering.md#two-layers-and-draw-order). Moving an entry can change how the scene plays.

An entry's spawn keys reach the entity's constructor as an `EntitySpawn`. An `id` is needed only on an entry
another names. It is lower-case letters and digits, starting with a letter, in words joined by single hyphens. It is
unique in the document and no part of the entity. A `name` sets the entity's `Name`, which `Scene.FindFirst<T>(name)`
finds it by. A tile map with none takes its file's name, as `terrain` above, and any other entity answers to its type
name. `AuthorableAttribute` documents how a key is named and when a value lands. The format's JSON Schema documents
every reserved field ([Editor completion](configuring-assets.md#editor-completion)). An invalid document throws
`SceneDocumentFormatException`, naming the defect.

### Nested entries

An entry's `children` are entries of the same form, and can have their own. This lamp hangs 24 units below its platform
and rides it:

```json
{ "type": "platform", "x": 432, "y": 170, "children": [
  { "type": "lamp", "y": 24 }
] }
```

The platform is the lamp's `Entity.Parent`, and [parenting](entities.md#parenting) means what it does in code. The
lamp's `x`, `y` and `rotation` are from the platform's own, its `scale` multiplies the platform's, its `zIndex` adds to
the platform's unless it sets `zIndexIsAbsolute`, and it leaves the scene with the platform. A negative factor in a
`scale` mirrors the entity and everything nested in it. `scrollFactor` and `scrollOffset` go on the outermost entry,
which everything nested in it scrolls with. A tile map can hold children and cannot be one.

The type `entity` places an entity with no class, as a group or a pivot for the entries nested in it. Nest entries that
move, draw or leave together. Nesting is no way to sort a long list, since each `x` and `y` in it is then from its parent.

A child is linked to its parent once its own constructor returns. Both see each other from `OnStart` on, and a class that
needs its place in the world reads `WorldPosition` there.

### Member values

| Member type | JSON form |
| --- | --- |
| `bool`, `int`, `float`, `string` | the JSON value |
| `Vector2` | `[x, y]` |
| `ColorRgba` | `"#rrggbb"` or `"#rrggbbaa"` |
| `Rect` | its edges, `[left, top, right, bottom]`, with right no less than left and bottom no less than top |
| `Path2D` | its points, `[[0, 0], [48, 0]]`, at least two, closed by repeating the first point last ([`navigation.md`](navigation.md#paths)) |
| an enum | a member's name camel-cased, `"iceCave"`, and a `[Flags]` enum's names joined by commas, `"north, east"` |
| `TextureHandle`, `AudioClip` | key and extension, `"textures/lamp.png"`, preloaded with the scene |
| `SceneKey` | the document's key, `"scenes/halls/hall"` |
| `TextKey` | the text's key path in the source language, `"hints.jump"` |
| an `Entity` subclass or interface | the target entry's id, `"hall-lamp"`, readable from `OnStart` on |
| a definition: a `readonly` struct or immutable record with `public static readonly` instances | an instance's name camel-cased, `"default"`, shared by every placement naming it |
| a type with `[JsonConverter]` | its converter's form, checked at load |
| a class declaring `[Authorable]` members | an object of them, `{ "speed": 30 }`, filling the instance the member holds or else a new one. Its `type` key names a subclass to construct in its place. |
| `T[]` of any of these | `[a, b, c]`, a new array for each scene |
| a nullable of any of these | also `null` |

### Validating every document

Every game should carry this one test, which validates every shipped document without running the game:

```csharp
[Fact]
public void EveryScenePlacementIsValid() => CapsuleScenes.Registry.ComposeAll();
```

### Tile maps and tile sets

`tile-map` places the engine's `TileMap`, painted from the `*.tilemap.json` its `tiles` names. A document may carry
any number, interleaved with game entities, all anchored at the world origin and drawn by their `zIndex` bands. A
scene that authors no `size` spans its largest map. A map with `"visible": false` draws nothing. It still
collides, and code can copy its tiles onto another map.

A `*.tileset.json` is one sheet and what its cells mean:

```json
{
  "texture": "textures/terrain.png",
  "tileSize": 16,
  "columns": 4,
  "tiles": {
    "0-3": { "layer": "solid" },
    "4": { "layer": "platform", "oneWay": true },
    "water": { "frames": [{ "cell": 8, "ticks": 6 }, { "cell": 9, "ticks": 6 }] },
    "ice": { "type": "ice", "cell": 0, "layer": "solid", "grip": 0.2 }
  }
}
```

Every cell of the sheet is a tile named by its number, counted from 0 along each row, and needs no entry to be
painted. Grow a sheet by adding rows, since a wider sheet renumbers its cells. A number or a list of ranges, as `"0-3, 8-11"`, gives those cells data. Any other key names a tile of its own,
which draws its `cell`, `frames` or `rules`. Painting a cell's number never gives the data of a name that draws it: above,
`0` is solid ground and `ice` is ice. Each value is a `TileType` object, or the subclass its `type` names. A set
without a `texture` draws nothing. Its maps can still collide.

A `*.tilemap.json` is one layer painted from one set:

```json
{
  "tileSet": "tilesets/terrain.tileset.json",
  "width": 20,
  "height": 12,
  "blocks": {
    "0,0": [
      ". . . . . . . . . . . . . . . .",
      …
      "0 1 2 3 3:x water water 0 1 2 3 . . . . ."
    ]
  }
}
```

`blocks` holds the painted cells 16 by 16. Each key is a block's top-left cell as `"x,y"`, both multiples of 16: cell
(37, 20) is in block `"32,16"`, on its row 4 at column 5. Each value is 16 rows of 16 tiles. A tile is `.` for none, or a
tile's number or name. `:x` after it mirrors it left to right, `:y` top to bottom, and `:t` swaps its axes first,
together as `:xy`.

Blocks are listed by y, then x, and the build refuses one out of order. A block with nothing painted is left out: painting
its first cell adds it in its place, and clearing its last removes it.

The build checks each set against its texture and each map against its set, and ships the cells packed. A set's named
tiles compile to keys, and `SetTile` takes a key or a plain name:

```csharp
map.SetTile(4, 2, CapsuleAssets.Tilesets.TerrainTileSet.Ice);
```

Every map of one document that names a set holds the same `TileSet` and `TileType` instances, and so does every scene
composed from that document. A `TileType` subclass takes no entity reference, and declares each authorable member
`{ get; init; }`. A test composes a document without the build by handing `SceneDocument.Parse` the text of its tile
files.

A tile type with `rules` picks each cell's look from its neighbours. This wall draws a rim on every side no other
wall joins. Knocking one out with `RemoveTile` repaints the walls around the hole:

```csharp
TileType wall = new()
{
    Name = "wall",
    Layer = "solid",
    Terrain = "wall",
    Rules =
    [
        new(16),
        new(17, TileSides.Up),
        new(18, TileSides.Right),
        new(19, TileSides.Up | TileSides.Right),
        …
        new(31, TileSides.Up | TileSides.Right | TileSides.Down | TileSides.Left),
    ],
};
```

A tile set authors the same wall:

```json
"wall": {
  "layer": "solid",
  "terrain": "wall",
  "rules": [
    { "cell": 16 },
    { "cell": 17, "joined": "up" },
    { "cell": 18, "joined": "right" },
    { "cell": 19, "joined": "up, right" },
    …
    { "cell": 31, "joined": "up, right, down, left" }
  ]
}
```

A neighbour joins when its tile type's `terrain` is the rule tile's `joins`, its own `terrain` unless it names
another. A cell is painted with the rule tile's name, and `TileType.Rules` holds how its look is picked.

### Entries and composition

Every `type` names an entity class: the engine's `tile-map` or plain `entity`, or one in the game's logic assembly. A concrete
`Entity` with one public constructor taking an `EntitySpawn` claims the key its namespace names. Any other parameter
is optional, for what only code passes. Code places the same entity through the same constructor with
`new EntitySpawn(position) { Rotation = turn }`.

One rule keys every class a document names: entities, a member object's subclasses, `TileType` ones among them,
a document's `baseScene`, and a scene class claiming a document.
Take the type's namespace below the assembly's root namespace. Drop a leading `Entities`, `Cameras`, `Tiles` or
`Scenes` segment and a trailing segment repeating the type's own name. Kebab-case each segment, join them with
`/`, then append the kebab-cased type name. `[TypeKey("key")]` on any of these classes claims that key instead,
kebab-cased the same way:

| Type | Key |
| --- | --- |
| `MyGame.Entities.Lamp` | `lamp` |
| `MyGame.Entities.Props.Lamp.Lamp` | `props/lamp` |
| `MyGame.Cameras.RoomCamera` as a `camera` object's `type` | `room-camera` |
| `MyGame.Scenes.LitRoom` as a `baseScene` | `lit-room` |
| `MyGame.Scenes.Stage1.Room01` claiming a document | `scenes/stage-1/room-01` |

A class claiming a document keeps the leading segment, because the document's key is its path. A type
outside the root namespace claims its kebab-cased name. A type key no class claims fails the scene at load.

## Changing scenes

The shell boots the first scene with `RunScene`, and a step asks for the next with `Run.RequestScene` or loads its
document and media early with `Run.PrefetchScene`. A request may carry an `IScenePayload`, which the opened scene
reads as its `EntryPayload` from its `CollectAssets` onward. The payload can choose what the scene preloads, and a
prefetch takes the payload its request will carry. A prefetch constructs its scene and runs its `CollectAssets` once,
and a request for that scene with an equal payload starts that instance, whether each names the scene by its class or
by its document's key. Anything else releases it unstarted. A step that opens a scene drops a prefetch asked for
before the scene opened, and the scene it replaces can request nothing as it stops. A prefetch reads a document not
yet loaded on a worker thread and builds its scene 0.1 seconds of simulated time later, or on the step that requests it
if that comes first.
Whichever step needs the document waits for the read. The step a scene opens on never depends on when the
read finishes. The browser and WASI have no worker thread to wait on and read it on the game thread at that step.
A test reads the request the host would act on as a `SceneTransition`.
A scene composed from a document reports that document's key as `Scene.DocumentKey`, and a scene built in code
reports null. A payload names the room it came from by it, and a save keys a record to a room by it.

One scene is current at a time, and its entities leave with it. What must outlive a scene lives in the game
scene, which the shell's `WithGame` builds and every scene reads as `Run.GameScene<T>()`. It lasts the whole
run. Its step runs before the current scene's and its late step after, through that scene's pause and freeze.
Its screen layer draws over every scene's, a fade the scene draws there included. It holds no world. A menu
over a paused world is an entity in the same scene ([Pausing](entities.md#pausing)).

```csharp
public sealed record SlotChoice(int Slot) : IScenePayload;

// In the title menu's step: prefetch while Start is highlighted, and open the hall when it is pressed.
Run.PrefetchScene(CapsuleAssets.Scenes.Halls.HallScene, new SlotChoice(1));
Run.RequestScene(CapsuleAssets.Scenes.Halls.HallScene, new SlotChoice(1));

// In the scene class claiming the hall's document.
protected override void OnStart()
{
    int slot = EntryPayload is SlotChoice choice ? choice.Slot : 0;
}
```

## From source to game

Documents are authored anywhere under the logic project's `Assets/`. The build ships each compiled at
`assets/<key>.scene.json.gz`. A document's key is its source path without either extension, keyed as
[named assets](assets.md#named-assets) defines. Two sources sharing a key fail the build.

An editor's own format enters through an authoring module, a package that ships an
[importer](packages.md#writing-an-importer). The importer builds a `SceneDocument` of entries
carrying their members as JSON and writes it with `document.ToJson()`. The engine validates, keys and
ships each document it writes like a hand-authored one at that path.
