using System.Numerics;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Tiles;

public sealed class TileRegionTests
{
    [Fact]
    public void AWorldRectangleSelectsWholeCells_AndRejectsUnalignedEdges()
    {
        TileMap map = new(new TileGrid(12, 4, 3, [TileGrid.EmptyTile], new int[12]));
        Rect bounds = new(12f, 12f, 36f, 24f);

        TileRegion region = map.Region(bounds);
        List<(int X, int Y)> cells = [];
        foreach (var cell in region.Row(1))
        {
            cells.Add(cell);
        }

        Assert.Equal([(1, 2), (2, 2), (3, 2)], cells);
        Assert.Equal(new Rect(36f, 12f, 12f, 24f), map.BoundsOf(region.Column(2)));
        Assert.Throws<ArgumentException>(() => map.Region(new Rect(1f, 0f, 12f, 12f)));
    }

    [Fact]
    public void PaintingARegionChangesItsCollision_AndAnOutOfBoundsPaintLeavesAllItsCellsUntouched()
    {
        TileMap map = SceneFixtures.Colliding(SceneFixtures.TerrainGrid(["..."]));
        Scene scene = new Scene().Started();
        scene.Add(map);

        Assert.Throws<ArgumentOutOfRangeException>(() => map.SetTiles(new TileRegion(1, 0, 3, 1), "solid"));
        Assert.Equal(TileGrid.EmptyTileName, map.TileAt(1, 0).Name);
        TileRegion middle = new(1, 0, 2, 1);
        map.SetTiles(middle, "solid");
        Assert.True(scene.Collision.Raycast(new Vector2(24f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
        Assert.True(scene.Collision.Raycast(new Vector2(40f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
        Assert.False(scene.Collision.Raycast(new Vector2(8f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));

        map.ClearTiles(middle);
        Assert.False(scene.Collision.Raycast(new Vector2(24f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
        Assert.False(scene.Collision.Raycast(new Vector2(40f, -8f), Vector2.UnitY, 32f, CollisionFilter.Everything, out _));
    }

    [Fact]
    public void AnOverlappingCopyPreservesTheSourceValuesAndTransforms()
    {
        TileMap map = new(new TileGrid(8, 3, 1, [TileGrid.EmptyTile, new TileType { Name = "tile" }], [1, 0, 0]));
        map.SetTile(0, 0, "tile", TileTransform.FlipX);

        TileRegion pair = new(0, 0, 2, 1);
        Assert.Throws<ArgumentOutOfRangeException>("x", () => map.CopyTiles(map, pair, int.MaxValue, 0));
        Assert.Throws<ArgumentOutOfRangeException>("y", () => map.CopyTiles(map, pair, 0, 1));
        map.CopyTiles(map, pair, 1, 0);

        Assert.Equal("tile", map.TileAt(1, 0).Name);
        Assert.Equal(TileTransform.FlipX, map.TransformAt(1, 0));
        Assert.Equal(TileGrid.EmptyTileName, map.TileAt(2, 0).Name);
    }

    [Fact]
    public void CopyingRuleTilesRepicksTheDestinationAndItsNeighbours()
    {
        TileMap map = new(new TileGrid(8, 5, 1, TileRuleTests.Palette, [0, 4, 4, 0, 0], SceneFixtures.Atlas, 8));

        map.CopyTiles(map, new TileRegion(1, 0, 1, 1), 3, 0);

        Assert.Equal(33, TileRuleTests.LookOf(map, 2, 0));
        Assert.Equal(31, TileRuleTests.LookOf(map, 3, 0));
    }

    [Fact]
    public void ATransformedTileThatMapsToARuleRejectsTheCopyBeforeAnyWrite()
    {
        TileType rail = new() { Name = "rail" };
        TileMap source = new(new TileGrid(8, 2, 1, [TileGrid.EmptyTile, rail], [1, 0]));
        source.SetTile(1, 0, "rail", TileTransform.FlipX);
        TileMap destination = new(new TileGrid(8, 2, 1, TileRuleTests.Palette, [0, 0], SceneFixtures.Atlas, 8));

        Assert.Throws<ArgumentException>(() => destination.CopyTiles(source, new TileRegion(0, 0, 2, 1), 0, 0));
        Assert.Equal(TileGrid.EmptyTileName, destination.TileAt(0, 0).Name);
    }

    [Fact]
    public void AMissingDestinationTileLeavesTheWholeDestinationRegionUntouched()
    {
        TileType tile = new() { Name = "tile" };
        TileMap source = new(new TileGrid(8, 2, 1, [TileGrid.EmptyTile, tile, new TileType { Name = "other" }], [1, 2]));
        TileMap destination = new(new TileGrid(8, 2, 1, [TileGrid.EmptyTile, tile], [0, 0]));

        Assert.Throws<ArgumentException>(() => destination.CopyTiles(source, new TileRegion(0, 0, 2, 1), 0, 0));

        Assert.Equal(TileGrid.EmptyTileName, destination.TileAt(0, 0).Name);
    }
}
