using Capsule.Assets;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Tiles;

public sealed class TileSetTests
{
    private static readonly TextureHandle Atlas = SceneFixtures.TerrainAtlas;

    // A cell is read across a row of Columns and then down, square at the set's tile size, by its number or by a named
    // tile that draws it.
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(2, 32, 0)]
    [InlineData(4, 0, 16)]
    [InlineData(7, 48, 16)]
    public void ACellBecomesASourceRegionOfColumnsAndTileSize(int cell, int expectedX, int expectedY)
    {
        TileSet set = new(16, [SceneFixtures.Tile("ground", cell)], Atlas, 4, 2);

        Sprite expected = new(Atlas, new TextureRegion(expectedX, expectedY, 16, 16), new System.Numerics.Vector2(8, 8));
        Assert.Equal<Sprite?>(expected, set.Sprites.Span[set.IndexOf("ground")]);
        Assert.Equal<Sprite?>(expected, set.Sprites.Span[set.IndexOf($"{cell}")]);
    }

    // The refusal names the tile whatever makes it undrawable: no texture to cut it from, or a cell off the sheet.
    // Frames, flattened here as cell and ticks pairs, are refused the same way and for their own defects: beside a
    // cell, empty, or held for no ticks.
    [Theory]
    [InlineData("ground", 3, null, false, "draws cell 3")]
    [InlineData("ground", -1, null, true, "draws cell -1")]
    [InlineData("ground", 8, null, true, "off a sheet of 8 cells")]
    [InlineData("ground", 0, new[] { 1, 8 }, true, "both cell and frames")]
    [InlineData("ground", null, new int[0], true, "has no frames")]
    [InlineData("ground", null, new[] { 1, 0 }, true, "frames[0] for 0 ticks")]
    [InlineData("ground", null, new[] { 1, 8, -1, 8 }, true, "draws cell -1 as its frames[1]")]
    [InlineData("ground", null, new[] { 1, 8 }, false, "draws frames but the set names no texture")]
    [InlineData("3", 4, null, true, "is a cell of the sheet, which draws itself")]
    [InlineData("3", null, new[] { 1, 8 }, true, "sets frames")]
    [InlineData("8", null, null, true, "whose last is 7")]
    [InlineData("stone", null, null, true, "listed twice")]
    public void Constructor_RejectsATileItCannotHold(string name, int? cell, int[]? frames, bool textured, string defect)
    {
        TileType tile = new() { Name = name, Cell = cell, Frames = frames?.Chunk(2).Select(static pair => new TileFrame(pair[0], pair[1])).ToArray() };

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new TileSet(16, [new TileType { Name = "stone" }, tile], textured ? Atlas : null, textured ? 4 : 0, textured ? 2 : 0));

        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASetBeyondWhatACellIndexes_IsRefused()
    {
        TileType[] tiles = [.. Enumerable.Range(0, CellBlocks.MaxValue + 1).Select(static index => new TileType { Name = $"t{index}" })];

        Assert.Throws<ArgumentException>(() => new TileSet(SceneFixtures.TileSize, tiles));
    }

    // A map whose set has no texture has no renderer to walk.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMapDrawsOnlyWithATexture(bool textured) =>
        Assert.Equal(textured, new TileMap(new TileSet(16, [], textured ? Atlas : null, textured ? 4 : 0, textured ? 2 : 0), 2, 1).Has<Renderer>());

    // A key of another file's set names a tile this map cannot paint. A set built in code takes any key by its name.
    [Fact]
    public void AMapPaintsAKeyOfItsOwnSet()
    {
        TileType[] tiles = [SceneFixtures.Tile("ice", 0)];
        TileMap map = new(new TileSet(16, tiles, Atlas, 4, 2) { Key = "tilesets/ground" }, 2, 1);

        map.SetTile(0, 0, new TileKey("tilesets/ground", "ice"));

        Assert.Same(tiles[0], map.TileAt(0, 0));
        Assert.Throws<ArgumentException>(() => map.SetTile(1, 0, new TileKey("tilesets/cave", "ice")));
    }
}
