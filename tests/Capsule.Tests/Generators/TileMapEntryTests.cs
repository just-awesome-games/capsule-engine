using System.Numerics;
using Capsule.Assets;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tests.Tiles;
using Capsule.Tiles;

namespace Capsule.Tests.Generators;

// A tile-map entry is the engine's TileMap placed as any entity is, painted from the tile map file it names. Each tile
// the file's set lists composes a TileType or the subclass its type names. The load checks it all.
public sealed class TileMapEntryTests
{
    private const string Game = """
        #nullable enable
        using Capsule.Assets;
        using Capsule.Scenes;
        using Capsule.Tiles;

        namespace Game;

        public sealed class Ice : TileType
        {
            [Authorable]
            public float Grip { get; init; } = 1f;

            [Authorable]
            public TextureHandle Frost { get; init; }

            [Authorable]
            public Seat? Seat { get; init; }
        }

        public sealed class Seat
        {
            [Authorable]
            public int Cell { get; init; }
        }

        public sealed class Pond : TileMap
        {
            public Pond(EntitySpawn spawn) : base(spawn) => Tiles = null;
        }
        """;

    private const string Rink = """{"entities": [{"type": "tile-map", "tiles": "scenes/rink/ice.tilemap.json", "collider": true}]}""";

    private static readonly Lazy<SceneRegistry> Registry = new(static () => GeneratorHarness.Registry(
        GeneratorHarness.CompileAgainstSources(Game, logic: true, ("textures/frost.png", null), ("scenes/rink.scene.json", Rink))));

    [Fact]
    public void ATileMapEntry_ComposesItsTiles_AndTheSceneSpansIt()
    {
        Scene scene = Registry.Value.Create(new SceneKey("scenes/rink"), Document(""", "type": "ice", "grip": 0.5, "frost": "textures/frost.png" """));
        TileMap map = MapOf(scene);
        TileType tile = map.TileAt(0, 0)!;

        Assert.Equal(("Game.Ice", (object?)0.5f), (tile.GetType().FullName, tile.GetType().GetProperty("Grip")!.GetValue(tile)));
        Assert.Equal(("slick", "solid"), (tile.Name, tile.Layer));
        Assert.Equal(TileTransform.FlipX, map.TransformAt(0, 0));
        Assert.True(map.Has<TileMapCollider2D>());
        Assert.Equal(new Vector2(32f, 16f), scene.Size);
        Assert.Equal([new TextureHandle("textures/frost", ".png")], scene.CollectAssetPreloads(entryPayload: null).Textures);
    }

    // The name is the one the entry writes, not the file's key, which would part the digit from its letters.
    [Theory]
    [InlineData("\"tiles\": \"Scenes/Rink/Ice2.tilemap.json\"", "Ice2")]
    [InlineData("\"name\": \"rink\", \"tiles\": \"scenes/rink/ice-2.tilemap.json\"", "rink")]
    public void AMapNothingNames_TakesItsFilesName(string authored, string name)
    {
        SceneDocument document = SceneDocument.Parse(
            $$"""{"entities": [{"type": "tile-map", {{authored}} }]}""",
            TileFixtures.Files("""{"tileSize": 16}""", ("scenes/rink/ice-2", TileFixtures.Map(1, 1, static (_, _) => "."))));
        Scene scene = Registry.Value.Create(new SceneKey("scenes/rink"), document);

        Assert.Same(MapOf(scene), scene.FindFirst<TileMap>(name));
    }

    // Every map composed from one document shares its cells until it edits one. The edit stays in its own scene,
    // and a scene composed from the document afterwards draws and collides as authored. A pond drops its file.
    [Theory]
    [InlineData("tile-map")]
    [InlineData("pond")]
    public void AnEditToOneComposedMap_LeavesTheNextCompositionAsAuthored(string type)
    {
        SceneDocument document = Document(string.Empty, "tile-map", type);
        Scene first = Registry.Value.Create(new SceneKey("scenes/rink"), document);
        using SimulationHost running = new(first);
        MapOf(first).RemoveTile(0, 0);

        Scene second = Registry.Value.Create(new SceneKey("scenes/rink"), document);
        using SimulationHost restarted = new(second);

        Assert.Null(MapOf(first).TileAt(0, 0));
        Assert.Equal(("slick", TileTransform.FlipX), (MapOf(second).TileAt(0, 0)?.Name, MapOf(second).TransformAt(0, 0)));
        Assert.False(first.Collision.Raycast(new Vector2(8f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
        Assert.True(second.Collision.Raycast(new Vector2(8f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
    }

    // A set is built once per document, whichever of its maps composes first. Every map that names it in any scene holds
    // that one, and every scene preloads the texture a tile type names.
    [Fact]
    public void EveryMapOfADocument_HoldsOneSet_AndEverySceneLoadsWhatItNames()
    {
        Dictionary<string, string> files = TileFixtures.Files(
            """{"tileSize": 16, "tiles": {"slick": {"type": "ice", "frost": "textures/frost.png"}}}""",
            ("wide", TileFixtures.Map(2, 1, static (x, _) => x == 0 ? "slick" : ".")),
            ("tall", TileFixtures.Map(1, 2, static (_, y) => y == 0 ? "slick" : ".")));
        SceneDocument document = SceneDocument.Parse("""{"entities": [{"type": "tile-map", "tiles": "wide.tilemap.json"}, {"type": "tile-map", "tiles": "tall.tilemap.json"}]}""", files);

        Scene first = Registry.Value.Create(new SceneKey("scenes/rink"), document);
        Scene second = Registry.Value.Create(new SceneKey("scenes/rink"), document);

        TileMap[] maps = [.. first.Entities.ToArray().Concat(second.Entities.ToArray()).Cast<TileMap>()];
        Assert.Equal(4, maps.Length);
        Assert.All(maps, map => Assert.Same(maps[0].TileSet, map.TileSet));
        Assert.Equal((new Vector2(32f, 16f), new Vector2(16f, 32f)), (maps[0].Size, maps[1].Size));
        Assert.Equal([new TextureHandle("textures/frost", ".png")], second.CollectAssetPreloads(entryPayload: null).Textures);
    }

    // Two documents each read a set from one file. Here the first map's highest cell gives its set a row the second's
    // lacks, and "slick" has another index in each.
    [Fact]
    public void ACopyBetweenDocuments_MatchesTilesOfOneFileByName()
    {
        const string Slick = "\"slick\": {\"cell\": 0}";
        TileMap source = MapOf(Registry.Value.Create(new SceneKey("scenes/rink"), Over(Slick, "slick:x", "1", "3")));
        TileMap destination = MapOf(Registry.Value.Create(new SceneKey("scenes/rink"), Over(Slick, "0", ".", ".")));

        destination.CopyTiles(source, new TileRegion(0, 0, 2, 1), 1, 0);

        Assert.NotSame(source.TileSet, destination.TileSet);
        Assert.Equal(["0", "slick", "1"], Enumerable.Range(0, 3).Select(x => destination.TileAt(x, 0)?.Name));
        Assert.Equal(TileTransform.FlipX, destination.TransformAt(1, 0));
        Assert.Throws<ArgumentException>("tile", () => destination.CopyTiles(source, new TileRegion(2, 0, 1, 1), 0, 0));

        // The other document's text may give a tile rules, which take no turn. Nothing is written before the refusal.
        TileMap picky = MapOf(Registry.Value.Create(new SceneKey("scenes/rink"), Over("\"slick\": {\"rules\": [{\"cell\": 0}]}", ".", "0", ".")));
        Assert.Throws<ArgumentException>("transform", () => picky.CopyTiles(destination, new TileRegion(0, 0, 2, 1), 0, 0));
        Assert.Null(picky.TileAt(0, 0));

        static SceneDocument Over(string set, params string[] tiles) => SceneDocument.Parse(
            Rink.Replace(", \"collider\": true", string.Empty, StringComparison.Ordinal),
            TileFixtures.Files("{\"texture\": \"textures/frost.png\", \"tileSize\": 16, \"columns\": 2, \"tiles\": {" + set + "}}", ("scenes/rink/ice", TileFixtures.Map(3, 1, (x, _) => tiles[x]))));
    }

    // A tile type's own data may hold a key the format draws a cell by. Only the tile's cell, frames and rules draw.
    [Fact]
    public void ATilesOwnData_IsNoCellOfItsSheet()
    {
        TileType tile = MapOf(Registry.Value.Create(new SceneKey("scenes/rink"), Document(""", "type": "ice", "seat": {"cell": 900} """))).TileAt(0, 0)!;

        Assert.Equal(1, TileSetFile.Parse("ground", """{"texture": "a.png", "tileSize": 16, "columns": 4, "tiles": {"slick": {"cell": 2, "seat": {"cell": 900}}}}"""u8, rows: null).Rows);
        Assert.NotNull(tile.GetType().GetProperty("Seat")!.GetValue(tile));
    }

    // A hidden map collides and is copied from, and draws nothing.
    [Fact]
    public void AHiddenMap_CollidesAndDrawsNothing()
    {
        SceneDocument document = SceneDocument.Parse(
            Rink.Replace("\"collider\"", "\"visible\": false, \"collider\"", StringComparison.Ordinal),
            TileFixtures.Files("""{"texture": "textures/frost.png", "tileSize": 16, "columns": 1, "tiles": {"0": {"layer": "solid"}}}""", ("scenes/rink/ice", TileFixtures.Map(2, 1, static (_, _) => "0"))));
        Scene scene = Registry.Value.Create(new SceneKey("scenes/rink"), document);
        SceneFixtures.Open(scene, new Vector2(16f, 8f), new Vector2(32f, 16f));
        using SceneSimulation simulation = new(scene);
        simulation.Step(SceneFixtures.Step());

        Assert.False(MapOf(scene).Visible);
        Assert.Empty(simulation.View.Sprites.ToArray());
        Assert.True(scene.Collision.Raycast(new Vector2(8f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
    }

    // A set the first composition refuses is kept by nothing, and the document fails the same way again.
    [Fact]
    public void ADocumentWhoseSetIsRefused_IsRefusedByEveryComposition()
    {
        SceneDocument document = Document(""", "grip": 1 """);

        for (int composition = 0; composition < 2; composition++)
        {
            GeneratorHarness.AssertLoadRefused(
                () => Registry.Value.Create(new SceneKey("scenes/rink"), document),
                "scene document 'scenes/rink': ",
                "tilesets/ground.tileset.json sets 'tiles.slick.grip', which no authorable member takes");
        }
    }

    // Every defect fails the load naming the file or the entry it is in.
    [Theory]
    [InlineData(""", "type": "lava" """, "sets 'tiles.slick.type' to \"lava\"")]
    [InlineData("", "anchored at the world origin", "\"collider\"", "\"x\": 8, \"collider\"")]
    [InlineData("", "names no tile map the document came with", "rink/ice", "rink/snow")]
    [InlineData("", "but the member takes a tile map", "\"scenes/rink/ice.tilemap.json\"", "[0, 1]")]
    public void AnInvalidTileMapEntry_FailsTheLoadNamingIt(string authored, string defect, string? find = null, string? replace = null) =>
        GeneratorHarness.AssertLoadRefused(
            () => Registry.Value.Create(new SceneKey("scenes/rink"), Document(authored, find, replace)),
            "scene document 'scenes/rink': ",
            defect);

    private static TileMap MapOf(Scene scene) => Assert.IsAssignableFrom<TileMap>(Assert.Single(scene.Entities.ToArray()));

    // The rink, whose tile "slick" carries what the test authors and is painted mirrored at (0, 0) of 2 by 1.
    private static SceneDocument Document(string authored, string? find = null, string? replace = null) =>
        SceneDocument.Parse(
            find is null ? Rink : Rink.Replace(find, replace, StringComparison.Ordinal),
            TileFixtures.Files("{\"tileSize\": 16, \"tiles\": {\"slick\": {\"layer\": \"solid\"" + authored + "}}}", ("scenes/rink/ice", TileFixtures.Map(2, 1, static (x, _) => x == 0 ? "slick:x" : "."))));
}
