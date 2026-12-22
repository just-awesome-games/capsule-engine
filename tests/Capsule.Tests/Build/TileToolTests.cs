using System.Reflection;
using Capsule.Scenes;
using Capsule.Tests.Tiles;
using Capsule.Tiles;

namespace Capsule.Tests.Build;

/// <summary>What the build makes of tile sets and tile maps: the files it ships, the keys it generates and what it refuses.</summary>
public sealed class TileToolTests
{
    private const string Set = """
        { "texture": "textures/ground.png", "tileSize": 8, "columns": 2,
          "tiles": { "3": { "layer": "solid" }, "thin-ice": { "cell": 1 }, "wall": { "rules": [{ "cell": 0 }] } } }
        """;

    private const string Map = "Scenes/room/floor.tilemap.json";

    // The set numbers its cells by the rows its texture has, which only the build measures.
    [Fact]
    public void AMapAndItsSet_ShipPacked_AndLoadAsWritten()
    {
        using ToolWorkspace workspace = Workspace(Set, "0 3:x thin-ice wall");
        workspace.Write("Assets/Scenes/room.scene.json", """{ "entities": [{ "type": "tile-map", "tiles": "scenes/room/floor.tilemap.json" }] }""");
        workspace.Succeed();

        SceneDocument document = ShippedSceneDocument.Read("scenes/room", path => File.OpenRead(workspace.Full($"{ToolWorkspace.Out}/{path}")));
        TileMapFile map = document.TileFiles.Map("scenes/room/floor.tilemap.json")!;

        Assert.Equal((16, 16), (map.Width, map.Height));
        Assert.Equal([1, 4, 5, 6, 0], Enumerable.Range(0, 5).Select(x => map.Cells.ValueAt(x, 0)));
    }

    [Fact]
    public void ASet_DeclaresTheKeyOfEachTileItNames()
    {
        using ToolWorkspace workspace = Workspace(Set, "0");
        workspace.Succeed();
        Type set = ToolWorkspace.Loaded(workspace.Generated).GetType("Capsule.Generated.CapsuleAssets+Tilesets+GroundTileSet", throwOnError: true)!;

        Assert.Equal(["ThinIce", "Wall"], set.GetProperties(BindingFlags.Public | BindingFlags.Static).Select(static property => property.Name));
        Assert.Equal(new TileKey("tilesets/ground", "thin-ice"), set.GetProperty("ThinIce")!.GetValue(null));
    }

    // A map's cells are indices into its set. Listing a tile earlier in the set renumbers them.
    [Fact]
    public void EditingASet_PacksItsMapsAgain_AndLeavesTheRestAlone()
    {
        using ToolWorkspace workspace = Workspace(Set, "wall");
        workspace.Write("Assets/Tilesets/cave.tileset.json", """{ "tileSize": 8, "tiles": { "rock": {} } }""");
        workspace.Write("Assets/Scenes/room/cave.tilemap.json", Painted("tilesets/cave.tileset.json", "rock"));
        workspace.Succeed();
        string[] before = [.. workspace.Built];

        workspace.Write("Assets/Tilesets/ground.tileset.json", Set.Replace("\"tiles\": {", "\"tiles\": { \"moss\": { \"cell\": 2 },", StringComparison.Ordinal));
        workspace.Succeed();

        Assert.NotEmpty(before);
        Assert.Contains(workspace.Built, static path => path.Contains("floor.tilemap", StringComparison.Ordinal));
        Assert.DoesNotContain(workspace.Built, static path => path.Contains("cave", StringComparison.Ordinal));
    }

    // A taller texture gives its set more cells, and every named tile an index further on.
    [Fact]
    public void ATallerTexture_PacksItsMapsAgain()
    {
        using ToolWorkspace workspace = Workspace(Set, "wall");
        workspace.Succeed();

        workspace.WritePng("Assets/Textures/ground.png", 16, 24);
        workspace.Succeed();

        Assert.Contains(workspace.Built, static path => path.Contains("floor.tilemap", StringComparison.Ordinal));
    }

    // Each refusal names the file at fault.
    [Theory]
    [InlineData("textures/ground.png", "textures/ground.jpg", "0", "Assets/Tilesets/ground.tileset.json", "\"textures/ground.jpg\", which this game does not ship")]
    [InlineData("\"columns\": 2", "\"columns\": 3", "0", "Assets/Tilesets/ground.tileset.json", "which is 16x16")]
    [InlineData("textures/ground.png", "textures/cave.png", "0", "Assets/Tilesets/ground.tileset.json", "which this game does not ship")]
    [InlineData("\"3\":", "\"4\":", "0", "Assets/Tilesets/ground.tileset.json", "its texture has 4 cells")]
    [InlineData("", "", "lava", "Assets/" + Map, "lava")]
    [InlineData("", "", "4", "Assets/" + Map, "4")]
    [InlineData("", "", "wall:x", "Assets/" + Map, "wall")]
    public void ASetOrMapThatDoesNotFit_IsRefused(string find, string replace, string tiles, string file, string defect)
    {
        using ToolWorkspace workspace = Workspace(find.Length == 0 ? Set : Set.Replace(find, replace, StringComparison.Ordinal), tiles);

        string refusal = workspace.Fail();

        Assert.Contains(file, refusal, StringComparison.Ordinal);
        Assert.Contains(defect, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AMapOfASetTheGameDoesNotShip_IsRefused()
    {
        using ToolWorkspace workspace = ToolWorkspace.Authored((Map, Painted("tilesets/cave.tileset.json", "0")));

        Assert.Contains("paints from \"tilesets/cave.tileset.json\"", workspace.Fail(), StringComparison.Ordinal);
    }

    // A set over a sheet of 2 by 2 cells, and a 16 by 16 map whose first row starts with tiles.
    private static ToolWorkspace Workspace(string set, string tiles)
    {
        ToolWorkspace workspace = ToolWorkspace.Authored(
            ("Tilesets/ground.tileset.json", set),
            (Map, Painted("tilesets/ground.tileset.json", tiles)));
        workspace.WritePng("Assets/Textures/ground.png", 16, 16);

        return workspace;
    }

    private static string Painted(string set, string tiles)
    {
        string[] cells = tiles.Split(' ');

        return TileFixtures.Map(16, 16, (x, y) => y == 0 && x < cells.Length ? cells[x] : ".").Replace(TileFixtures.TileSet + ".tileset.json", set, StringComparison.Ordinal);
    }
}
