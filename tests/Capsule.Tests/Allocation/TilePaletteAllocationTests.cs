using Capsule.Physics;
using Capsule.Tests.Scenes;
using Capsule.Tests.Tiles;
using Capsule.Tiles;

namespace Capsule.Tests.Allocation;

[Collection(StageAllocationCollection.Name)]
public sealed class TilePaletteAllocationTests
{
    // A map sets a tile by its palette entry's name. The grid built that lookup with itself. The first
    // lookup can come mid-play and allocates nothing.
    [Fact]
    public void AGridsFirstLookupByName_AllocatesNothing()
    {
        TileGrid grid = new(8, 4, 4, TileRuleTests.Palette, [.. Enumerable.Repeat(1, 16)], SceneFixtures.Atlas, 8);

        long bytes = StepMeasurement.Bytes(_ => grid.IndexOf("wall"), warmup: 0, measured: 1);

        Assert.Equal(0, bytes);
    }

    // Every map of a document's palette shares the lookup its first map built. A scene's later maps, and every
    // later scene, pay nothing for it however long the palette runs.
    [Fact]
    public void ASecondGridOverADocumentsPalette_BuildsNoLookupOfItsOwn()
    {
        const int Entries = 2000;
        TileType[] palette = [.. Enumerable.Range(0, Entries).Select(static index => new TileType { Name = index == 0 ? TileGrid.EmptyTileName : $"tile-{index}" })];
        CellBlocks cells = new(4, 4);
        _ = new TileGrid(8, 4, 4, palette, cells, texture: null, columns: 0);

        long bytes = StepMeasurement.Bytes(_ => GC.KeepAlive(new TileGrid(8, 4, 4, palette, cells, texture: null, columns: 0)), warmup: 0, measured: 1);

        // A lookup of its own would take tens of kilobytes. The grid itself takes a few hundred bytes.
        Assert.True(bytes < 4096, $"a second grid took {bytes} bytes");
    }
}
