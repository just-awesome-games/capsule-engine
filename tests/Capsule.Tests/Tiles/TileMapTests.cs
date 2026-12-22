using System.Numerics;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Tiles;

public sealed class TileMapTests
{
    [Fact]
    public void TerrainIsBakedFromTheGrid_AndDrawsAheadOfWhatWasAddedAfterIt()
    {
        SceneFixtures.Drifter drifter = new(new Vector2(7, 9));
        drifter.Add(new SpriteRenderer(SceneFixtures.Frame(4, 8)));

        SceneSimulation simulation = Framed(SceneFixtures.RoomMap(), drifter);

        simulation.Step(SceneFixtures.Step());

        Assert.Equal(2, simulation.View.Sprites.Length);

        SpriteIntent terrain = simulation.View.Sprites[0];
        Assert.Equal(new Vector2(SceneFixtures.TileSize * 1.5f, SceneFixtures.TileSize / 2f), terrain.Position);
        Assert.Equal(terrain.Position, terrain.PreviousPosition);
        Assert.Equal(new Vector2(SceneFixtures.TileSize, SceneFixtures.TileSize), terrain.Size);
        Assert.Equal(SceneFixtures.Atlas, terrain.Sprite.Texture);

        Assert.Equal(new Vector2(8, 9), simulation.View.Sprites[1].Position);
    }

    // The sprites are world coordinates. A position write would move nothing and mean nothing.
    [Fact]
    public void ATilemapRefusesAPositionWrite()
    {
        TileMap terrain = SceneFixtures.RoomMap();

        Assert.Throws<InvalidOperationException>(() => terrain.Position = new Vector2(1000, 1000));
        Assert.Throws<InvalidOperationException>(() => terrain.Teleport(new Vector2(1000, 1000)));
        Assert.Equal(Vector2.Zero, terrain.Position);
    }

    [Fact]
    public void ATilemapIsBuiltFromASetAlone_WithNoDocumentAnywhere()
    {
        TileMap tiles = SceneFixtures.Painted(
            8,
            2,
            1,
            [new TileType { Name = "solid", Cell = 3 }],
            [0, 1],
            SceneFixtures.Atlas,
            2);
        SceneSimulation simulation = Framed(tiles);
        simulation.Step(SceneFixtures.Step());

        Assert.Equal(8, tiles.TileSize);
        Assert.Equal(new Vector2(16, 8), tiles.Size);
        Assert.Equal("solid", tiles.TileAt(1, 0)?.Name);
        Assert.Equal(
            new TextureRegion(8, 8, 8, 8),
            Assert.Single(simulation.View.Sprites.ToArray()).Sprite.Region);
    }

    [Fact]
    public void ATilemapsMaterial_DrawsEveryTile_AndLoadsWithTheScene()
    {
        Material stone = new(new Shader("effects/stone"));
        TileMap tiles = SceneFixtures.Painted(
            8,
            2,
            1,
            [new TileType { Name = "solid", Cell = 3 }],
            [1, 1],
            SceneFixtures.Atlas,
            2);
        tiles.Material = stone;
        SceneSimulation simulation = Framed(tiles);
        simulation.Step(SceneFixtures.Step());

        Assert.Equal(2, simulation.View.Sprites.Length);
        Assert.Equal([new MaterialRun(0, stone)], simulation.View.MaterialRuns.ToArray());
        Assert.Equal([stone.Shader], simulation.Scene.CollectAssetPreloads(entryPayload: null).Shaders);
    }

    // A row is written into the frame in one piece, sized for every cell in view. The empty cell leaves no
    // sprite behind, and what draws after the map follows its last tile.
    [Fact]
    public void ATintedTilemapWithAnEmptyCell_TintsAndCountsOnlyTheTilesItDraws()
    {
        ColorRgba tint = new(255, 128, 0, 255);
        TileMap tiles = SceneFixtures.EightPixelRow(1, 0, 1, 1);
        tiles.Tint = tint;
        EntityHierarchyFixtures.Node after = new(new Vector2(4f, 4f));
        after.Add(new SpriteRenderer(SceneFixtures.Frame(1, 1)));
        SceneSimulation simulation = Framed(tiles, after);
        simulation.Step(SceneFixtures.Step());

        SpriteIntent[] sprites = simulation.View.Sprites.ToArray();
        Assert.Equal([4f, 20f, 28f, 4f], sprites.Select(static sprite => sprite.Position.X));
        Assert.Equal([tint, tint, tint, ColorRgba.White], sprites.Select(static sprite => sprite.Color));
        Assert.Equal(new RenderMetrics(4, 4, 0), simulation.View.Metrics);
    }

    // A run opened for a row that keeps nothing would end the run the sprite before the map opened, and a
    // material that reads the picture would then read it again for the sprite after.
    [Fact]
    public void ATilemapWithNoTileInView_OpensNoRunBetweenTheSpritesAroundIt()
    {
        Material shared = new(new Shader("effects/stone"));
        EntityHierarchyFixtures.Node before = new(new Vector2(4f, 4f));
        before.Add(new SpriteRenderer(SceneFixtures.Frame(1, 1)) { Material = shared });
        EntityHierarchyFixtures.Node after = new(new Vector2(4f, 4f));
        after.Add(new SpriteRenderer(SceneFixtures.Frame(1, 1)) { Material = shared });
        TileMap tiles = SceneFixtures.EightPixelRow(0, 0, 1, 1);

        Scene scene = new();
        SceneFixtures.Open(scene, new Vector2(8f, 4f), new Vector2(16f, 8f));
        SceneSimulation simulation = SceneFixtures.Simulation(scene, before, tiles, after);
        simulation.Step(SceneFixtures.Step());

        Assert.Equal(2, simulation.View.Sprites.Length);
        Assert.Equal([new MaterialRun(0, shared)], simulation.View.MaterialRuns.ToArray());
    }

    [Fact]
    public void TerrainEmitsOnlyTilesCrossingTheCamera()
    {
        Scene scene = new();
        SceneFixtures.Open(scene, new Vector2(12, 4), new Vector2(8, 8));

        SceneSimulation simulation = SceneFixtures.Simulation(scene, Strip());

        SpriteIntent tile = Assert.Single(simulation.View.Sprites.ToArray());
        Assert.Equal(new Vector2(12, 4), tile.Position);
    }

    [Fact]
    public void TerrainEmitsNothingBeforeTheCameraOpens()
    {
        SceneSimulation simulation = SceneFixtures.Simulation(new Scene(), SceneFixtures.RoomMap());

        Assert.Empty(simulation.View.Sprites.ToArray());
    }

    // A set with no texture draws nothing, and a map of it still reads as painted.
    [Fact]
    public void ACelllessSemanticTile_RemainsQueryableWithoutEmittingASprite()
    {
        TileMap tiles = SceneFixtures.Painted(
            tileSize: 8,
            width: 2,
            height: 1,
            [new TileType { Name = "hazard" }],
            [0, 1]);

        SceneSimulation simulation = Framed(tiles);

        Assert.Equal("hazard", tiles.TileAt(1, 0)?.Name);
        Assert.Empty(simulation.View.Sprites.ToArray());
    }

    // Clearing a solid cell changes what the map collides as and nothing else. The body standing on it
    // falls on its next move, the reporting collider exits at the next settle, and the face the cell hid
    // on its neighbour stops a sweep.
    [Fact]
    public void RemoveTile_ChangesTheMapsCollision()
    {
        TileMap map = SceneFixtures.Colliding(SceneFixtures.TerrainMap("....", "....", ".##."));
        (SceneSimulation simulation, SceneFixtures.Body body) = FloorBody(map, out List<ColliderContact2D> exits);
        using SceneSimulation run = simulation;
        Assert.Single(body.Collider.Touching.ToArray());

        map.RemoveTile(1, 2);

        Assert.Null(map.TileAt(1, 2));
        simulation.Step(SceneFixtures.Step(1));
        Assert.Single(exits);

        body.Mover.Move(new Vector2(0f, 4f));
        Assert.False(body.Mover.IsOnFloor);
        AssertSweepStopsAtWall(simulation.Scene);

        ArgumentException unknown = Assert.Throws<ArgumentException>(() => map.SetTile(0, 0, "lava"));
        Assert.Contains("lava", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("solid, ledge", unknown.Message, StringComparison.Ordinal);
    }

    // A map without a collider is decoration, whatever its set's layers. A collider answers at the
    // authored cells, and it and a scroll factor refuse each other in either order.
    [Fact]
    public void ADecorativeMapScrolls_AndAColliderThenRefusesIt()
    {
        TileMap map = SceneFixtures.TerrainMap("#");
        map.ScrollFactor = new Vector2(0.5f, 1f);
        Scene scene = new Scene().Started();
        scene.Add(map);
        TileMapCollider2D collider = new();

        Assert.Empty(scene.Collision.Grids.ToArray());
        Assert.Equal("solid", map.TileAt(0, 0)?.Layer);
        InvalidOperationException added = Assert.Throws<InvalidOperationException>(() => map.Add(collider));
        Assert.Contains("Remove the TileMapCollider2D, or set the scroll factor to one", added.Message, StringComparison.Ordinal);
        Assert.Null(collider.Entity);

        map.ScrollFactor = Vector2.One;
        map.Add(collider);

        Assert.Throws<InvalidOperationException>(() => map.ScrollFactor = new Vector2(0.5f, 1f));
        Assert.Equal(Vector2.One, map.ScrollFactor);
        Assert.Single(scene.Collision.Grids.ToArray());
    }

    // Disabling removes the grid at once and the body exits it on its next settle. Re-enabling builds a
    // new grid from the cells as painted while it was off.
    [Fact]
    public void ADisabledCollider_GetsItsEditsWhenItIsEnabledAgain()
    {
        TileMap map = SceneFixtures.Colliding(SceneFixtures.TerrainMap("....", "....", ".##."));
        TileMapCollider2D collider = map.Get<TileMapCollider2D>();
        (SceneSimulation simulation, SceneFixtures.Body body) = FloorBody(map, out List<ColliderContact2D> exits);
        using SceneSimulation run = simulation;

        collider.Enabled = false;

        Assert.Null(collider.Grid);
        simulation.Step(SceneFixtures.Step(1));
        Assert.Single(exits);
        body.Mover.Move(new Vector2(0f, 4f));
        Assert.False(body.Mover.IsOnFloor);

        map.RemoveTile(1, 2);
        collider.Enabled = true;

        Assert.NotNull(collider.Grid);
        AssertSweepStopsAtWall(simulation.Scene);
    }

    // A refused collider is left unattached and can still be added where it belongs.
    [Theory]
    [InlineData("entity", "Add it to a TileMap")]
    [InlineData("second", "Keep one per map")]
    [InlineData("layerless", "Give a tile type a layer")]
    public void AColliderRefusesAnythingButOneLayeredMap(string target, string fix)
    {
        Entity entity = target switch
        {
            "entity" => new SceneFixtures.Drifter(Vector2.Zero),
            "second" => SceneFixtures.Colliding(SceneFixtures.TerrainMap("#")),
            _ => SceneFixtures.RoomMap(),
        };
        TileMapCollider2D collider = new();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => entity.Add(collider));

        Assert.Contains(fix, error.Message, StringComparison.Ordinal);
        Assert.Null(collider.Entity);
        Assert.DoesNotContain(collider, entity.Components.ToArray());
    }

    // Floor, not truncation: a position a fraction left of the origin is in cell -1, and one exactly
    // on a cell edge is in the cell that edge opens. A quotient past the int range pins to its end.
    [Theory]
    [InlineData(8, -0.5f, 0f, -1, 0)]
    [InlineData(8, 8f, 16f, 1, 2)]
    [InlineData(8, 7.99f, 0f, 0, 0)]
    [InlineData(1, 2147483648f, 0f, int.MaxValue, 0)]
    public void CellAt_FloorsAWorldPositionToTheCellItFallsIn(int tileSize, float x, float y, int cellX, int cellY)
    {
        TileMap map = SceneFixtures.Painted(tileSize, 1, 1, [], [0]);

        Assert.Equal((cellX, cellY), map.CellAt(new Vector2(x, y)));
    }

    // The strip's first cell, its last, then a fraction past each end and beneath it.
    [Theory]
    [InlineData(0f, 0f, "solid")]
    [InlineData(31.9f, 7.9f, "solid")]
    [InlineData(-0.1f, 4f, null)]
    [InlineData(32f, 4f, null)]
    [InlineData(4f, 8f, null)]
    public void TileAtAWorldPosition_ReadsTheCellItFallsIn_AndNullOutsideTheMap(float x, float y, string? name)
    {
        TileMap map = Strip();

        Assert.Equal(name, map.TileAt(new Vector2(x, y))?.Name);
    }

    // A cell beside the map has a centre too, and the centre falls back in its own cell.
    [Theory]
    [InlineData(1, 0, 12f, 4f)]
    [InlineData(-1, 2, -4f, 20f)]
    public void CellCenter_IsTheMiddleOfTheCell_InsideTheMapOrNot(int x, int y, float centreX, float centreY)
    {
        TileMap map = Strip();

        Assert.Equal(new Vector2(centreX, centreY), map.CellCenter(x, y));
        Assert.Equal((x, y), map.CellAt(map.CellCenter(x, y)));
    }

    // A row of four solid 8-pixel tiles.
    private static TileMap Strip() => SceneFixtures.EightPixelRow(1, 1, 1, 1);

    // A simulation of map and then others, under a camera framing the map whole.
    private static SceneSimulation Framed(TileMap map, params Entity[] others)
    {
        Scene scene = new();
        SceneFixtures.Open(scene, map.Size / 2f, map.Size);

        return SceneFixtures.Simulation(scene, [map, .. others]);
    }

    // A body landed on the middle cells of a map painted "....", "....", ".##.", reporting its contact exits.
    private static (SceneSimulation Simulation, SceneFixtures.Body Body) FloorBody(TileMap map, out List<ColliderContact2D> exits)
    {
        SceneFixtures.Body body = new(new Vector2(18f, 0f), blocksOn: "solid");
        body.Collider.Detects = new("solid");
        body.Collider.ReportsContacts = true;
        List<ColliderContact2D> exited = [];
        body.Collider.ContactExited += exited.Add;
        exits = exited;

        Scene scene = new();
        scene.Add(map);
        scene.Add(body);
        SceneSimulation simulation = new(scene);
        body.Mover.Move(new Vector2(0f, 40f));
        simulation.Step(SceneFixtures.Step(0));
        Assert.True(body.Mover.IsOnFloor);

        return (simulation, body);
    }

    // A box sweeping right along the bottom row from the cleared cell meets the face of the solid one beside it.
    private static void AssertSweepStopsAtWall(Scene scene)
    {
        MoveResult2D swept = scene.Collision.Move(
            Shape2D.Box(Aabb2D.FromCorner(new Vector2(16f, 36f), new Vector2(8f, 8f))),
            Vector2.Zero,
            new Vector2(20f, 0f),
            scene.Collision.Intern("solid"),
            default);

        Assert.True(swept.Blocked);
        Assert.Equal(8f, swept.Translation.X, 0.01f);
    }
}
