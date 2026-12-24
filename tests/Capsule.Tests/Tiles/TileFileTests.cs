using System.Text;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Generators;
using Capsule.Tiles;

namespace Capsule.Tests.Tiles;

// A tile map file's text and what the build packs of it hold the same cells, and each defect of a file is refused
// where it is.
public sealed class TileFileTests
{
    private const string Set = """
        {"texture": "terrain.png", "tileSize": 16, "columns": 4, "tiles": {
            "0-1, 6": {"layer": "solid"}, "3": {"layer": "platform", "oneWay": true},
            "slope": {"cell": 2, "layer": "solid", "shape": [[0, 16], [16, 0], [16, 16]]},
            "moss": {"terrain": "moss", "rules": [{"cell": 4}, {"cell": 5, "joined": "right"}, {"cell": 6, "joined": "left"}, {"cell": 7, "joined": "left, right"}]}}}
        """;

    private static readonly Lazy<SceneRegistry> Registry = new(static () => GeneratorHarness.Registry(GeneratorHarness.Compile("namespace Game;")));

    // 37 by 21 cuts a partial block on the right and the bottom. The set's sheet is two rows, one more than its tiles
    // would show without the build's measure.
    [Theory]
    [InlineData(37, 21)]
    [InlineData(5, 3)]
    public void AMap_ReadsAsWritten_AndAsTheBuildPacksIt(int width, int height)
    {
        string[] tiles = ["0", "7", "slope", "slope:xy", "3:t", "1:x", "moss"];
        Random random = new(16);
        string[] tokens = [.. Enumerable.Range(0, width * height).Select(_ => random.Next(6) == 0 ? tiles[random.Next(tiles.Length)] : ".")];
        Dictionary<string, string> files = TileFixtures.Files(Set, ("floor", TileFixtures.Map(width, height, (x, y) => tokens[(y * width) + x])));
        SceneDocument written = SceneDocument.Parse("""{"entities": [{"type": "tile-map", "tiles": "floor.tilemap.json"}]}""", files);
        SceneDocument packed = new(written, TileFiles.Load(written.Entries, file => file == "floor.tilemap.json"
            ? written.TileFiles.Map(file)!.Ship()
            : TileSetFile.Ship("ground", Encoding.UTF8.GetBytes(files[file]), rows: 2)));

        foreach (SceneDocument document in new[] { written, packed })
        {
            TileMap map = Assert.IsType<TileMap>(Registry.Value.Create(new SceneKey("scenes/hall"), document).Entities[0]);
            for (int cell = 0; cell < tokens.Length; cell++)
            {
                (int x, int y) = (cell % width, cell / width);
                string turn = map.TransformAt(x, y) switch
                {
                    TileTransform.None => string.Empty,
                    TileTransform.FlipX => ":x",
                    TileTransform.Rotate180 => ":xy",
                    TileTransform.Transpose => ":t",
                    TileTransform other => $":{other}",
                };
                Assert.Equal(tokens[cell], map.TileAt(x, y) is { } tile ? tile.Name + turn : ".");
            }

            Assert.Equal(["solid", "solid", null, "platform", null, null, "solid", null], map.TileSet.TileTypes[..8].ToArray().Select(static tile => tile.Layer));
        }
    }

    // Only a painted block is held, and only one with a turned cell holds turns.
    [Fact]
    public void AMap_HoldsOnlyItsPaintedBlocks_AndTurnsOnlyWhereACellTurns()
    {
        CellBlocks cells = Read(Set, TileFixtures.Map(48, 32, static (x, y) => (x, y) switch { (17, 3) => "0", (36, 20) => "0:y", _ => "." })).Cells;

        Assert.Equal(2, cells.AllocatedBlocks);
        Assert.False(cells.BlockAt(1, 0)!.HoldsVariants);
        Assert.True(cells.BlockAt(2, 1)!.HoldsVariants);
    }

    // The map is 20 by 2, whose blocks are "0,0" and "16,0". Each row edits its text once.
    [Theory]
    [InlineData("\"width\": 20", "\"width\": 0", "is 0 by 2 tiles")]
    [InlineData("\"width\": 20, ", "", "has no width")]
    [InlineData("\"16,0\"", "\"16,-16\"", "has a block \"16,-16\"")]
    [InlineData("\"16,0\"", "\"17,0\"", "both multiples of 16")]
    [InlineData("\"16,0\"", "\"32,0\"", "outside its 20 by 2 tiles")]
    [InlineData("\"0,0\"", "\"0,16\"", "outside its 20 by 2 tiles")]
    [InlineData("\"16,0\"", "\"0,0\"", "malformed")]
    [InlineData("0 . . . . . . . . . . . . . . .\"", "0 . . . . . . . . . . . . . .\"", "has 15 tiles in block \"16,0\" row 0")]
    [InlineData("\"16,0\": [", "\"16,0\": [\". . . . . . . . . . . . . . . .\", ", "has 17 rows in block \"16,0\"")]
    [InlineData("0 . . . . . . . . . . . . . . .", ". . . . . . . . . . . . . . . .", "has nothing painted in block \"16,0\"")]
    [InlineData("0 . . . . . . . . . . . . . . .", "0 . . . 0 . . . . . . . . . . .", "at cell (20, 0), outside its 20 by 2 tiles")]
    [InlineData("0 . . . . . . . . . . . . . . .", "lava . . . . . . . . . . . . . . .", "writes \"lava\" in block \"16,0\" row 0, and tilesets/ground.tileset.json has no tile \"lava\". Its cells are 0 to 7, and its named tiles are: slope, moss.")]
    [InlineData("0 . . . . . . . . . . . . . . .", "00 . . . . . . . . . . . . . . .", "has no tile \"00\"")]
    [InlineData("0 . . . . . . . . . . . . . . .", "0:xx . . . . . . . . . . . . . . .", "whose \"x\" is no turn left to take")]
    [InlineData("0 . . . . . . . . . . . . . . .", "0:r . . . . . . . . . . . . . . .", "whose \"r\" is no turn left to take")]
    [InlineData("0 . . . . . . . . . . . . . . .", "0: . . . . . . . . . . . . . . .", "ends at its ':'")]
    [InlineData("0 . . . . . . . . . . . . . . .", "moss:x . . . . . . . . . . . . . . .", "a rule tile, which picks its own look")]
    [InlineData("tilesets/ground.tileset.json", "tilesets/ground.png", "names the tile set \"tilesets/ground.png\"")]
    [InlineData("\"tileSet\": \"tilesets/ground.tileset.json\", ", "", "paints tiles and names no tileSet")]
    [InlineData("\"height\"", "\"depth\": 1, \"height\"", "depth")]
    public void AMalformedMap_IsRefusedWhereItIs(string find, string replace, string defect)
    {
        string map = TileFixtures.Map(20, 2, static (x, y) => (x, y) is (1, 0) or (16, 0) ? "0" : ".");
        Assert.Contains(find, map, StringComparison.Ordinal);

        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => Read(Set, map.Replace(find, replace, StringComparison.Ordinal)));

        Assert.StartsWith("floor.tilemap.json ", error.Message, StringComparison.Ordinal);
        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
    }

    // The set is read with the two rows a build measured.
    [Theory]
    [InlineData("""{"texture": "a.png", "columns": 4}""", "has no tileSize")]
    [InlineData("""{"tileSize": 16, "texture": "a.png"}""", "has a texture but no columns")]
    [InlineData("""{"tileSize": 16, "columns": 4}""", "has columns but no texture")]
    [InlineData("""{"tileSize": 16, "texture": "a.png", "columns": 4, "tiles": {"0-3": {}, "2": {}}}""", "gives cell 2 data under \"0-3\" and under \"2\"")]
    [InlineData("""{"tileSize": 16, "texture": "a.png", "columns": 4, "tiles": {"3-1": {}}}""", "is no list of cells")]
    [InlineData("""{"tileSize": 16, "texture": "a.png", "columns": 4, "tiles": {"7-8": {}}}""", "names or draws cell 8, and its texture has 8 cells")]
    [InlineData("""{"tileSize": 16, "texture": "a.png", "columns": 4, "tiles": {"falls": {"frames": [{"cell": 9, "ticks": 2}]}}}""", "names or draws cell 9")]
    [InlineData("""{"tileSize": 16, "tiles": {"a/b": {}}}""", "has a tile \"a/b\"")]
    [InlineData("""{"tileSize": 16, "tiles": {"a": {}, "a": {}}}""", "is malformed")]
    [InlineData("""{"tileSize": 1, "texture": "a.png", "columns": 32768}""", "more than the 65535 a map can index")]
    public void AMalformedSet_IsRefused(string set, string defect)
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => TileSetFile.Parse(TileFixtures.TileSet, Encoding.UTF8.GetBytes(set), rows: 2));

        Assert.StartsWith("tilesets/ground.tileset.json ", error.Message, StringComparison.Ordinal);
        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
    }

    // The map is 20 by 2 with one painted cell, packed as its version, its set's key, its size, one block, that block's
    // place, 256 values of two bytes, whether it turns and 256 turns. at counts from the end.
    [Theory]
    [InlineData(0, 0, 0, "is packed in version")]
    [InlineData(1, 0, 0, "is cut short")]
    [InlineData(0, 773, 9, "holds a block off the map")]
    [InlineData(0, 769, 200, "at cell (0, 0) that tilesets/ground.tileset.json does not have")]
    [InlineData(0, 255, 8, "at cell (1, 0) that tilesets/ground.tileset.json does not have")]
    public void APackedMapTheBuildDidNotWrite_IsRefused(int cut, int at, byte value, string defect)
    {
        byte[] packed = Read(Set, TileFixtures.Map(20, 2, static (x, y) => (x, y) == (0, 0) ? "0:x" : ".")).Ship()[..^cut];
        if (cut == 0)
        {
            packed[at == 0 ? 0 : ^at] = at == 0 ? (byte)(TileMapFile.Version + 1) : value;
        }

        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(
            () => TileMapFile.Load("floor", packed, static key => TileSetFile.Parse(key, Encoding.UTF8.GetBytes(Set), rows: 2)));

        Assert.StartsWith("floor.tilemap.json ", error.Message, StringComparison.Ordinal);
        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
        Assert.EndsWith("Rebuild the assets.", error.Message, StringComparison.Ordinal);
    }

    private static TileMapFile Read(string set, string map) =>
        TileFiles.Parse(TileFixtures.Files(set, ("floor", map))).Map("floor.tilemap.json")!;
}
