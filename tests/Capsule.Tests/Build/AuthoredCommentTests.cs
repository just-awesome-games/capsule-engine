using System.IO.Compression;
using System.Text;

namespace Capsule.Tests.Build;

/// <summary>A comment in any file the build reads as JSON is for its author. The build reads past it and ships none.</summary>
public sealed class AuthoredCommentTests
{
    private const string Marker = "zq";

    [Fact]
    public void EveryAuthoredFormat_TakesComments_AndNoneShips()
    {
        (string Path, string Json)[] files =
        [
            (".config.json", """{ "texture": { "sampling": "point" } }"""),
            ("Atlases/stage.atlas.json", """{ "maxSize": 1024 }"""),
            ("Textures/ground.png.config.json", """{ "atlas": "stage", "sampling": "linear" }"""),
            ("Fonts/body.font.json", """{ "face": "mono.ttf", "size": 12 }"""),
            ("Text/en.strings.json", """{ "hint": "Jump" }"""),
            ("Sprites/door.sheet.json", """{ "texture": "textures/ground.png", "frames": [{ "name": "shut", "x": 0, "y": 0, "width": 8, "height": 8 }] }"""),
            ("Animations/door.anim.json", """{ "parts": [{ "name": "Panel" }], "clips": [{ "name": "Open", "duration": 1, "parts": [{ "name": "Panel", "position": [{ "at": 0, "value": [0, 0] }] }] }] }"""),
            ("Tilesets/ground.tileset.json", """{ "texture": "textures/ground.png", "tileSize": 8, "columns": 2, "tiles": { "wall": { "cell": 1 } } }"""),
            ("Scenes/room/floor.tilemap.json", """{ "tileSet": "tilesets/ground.tileset.json", "width": 16, "height": 16 }"""),
            ("Scenes/room.scene.json", """{ "size": [160, 90], "entities": [{ "type": "tile-map", "tiles": "scenes/room/floor.tilemap.json" }] }"""),
        ];
        using ToolWorkspace workspace = ToolWorkspace.Authored(files.Select(static file => (file.Path, (string?)Commented(file.Json))));
        workspace.WritePng("Assets/Textures/ground.png", 16, 16);
        workspace.Write("Assets/Fonts/mono.ttf", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Build", "Fixtures", "DejaVuSansMono.ttf")));

        workspace.Succeed();

        Assert.DoesNotContain(Marker, workspace.Generated, StringComparison.Ordinal);
        string[] shipped = [.. workspace.Shipped.Where(static path => path.EndsWith(".json.gz", StringComparison.Ordinal))];
        Assert.Equal(3, shipped.Length);
        foreach (string path in shipped)
        {
            using StreamReader inflated = new(new GZipStream(File.OpenRead(workspace.Full($"{ToolWorkspace.Out}/assets/{path}")), CompressionMode.Decompress), Encoding.Latin1);
            Assert.DoesNotContain(Marker, inflated.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    // A line comment ahead of the object, and a block comment after every opening brace and bracket.
    private static string Commented(string json) =>
        $"// {Marker}\n" + json.Replace("{", $"{{ /* {Marker} */", StringComparison.Ordinal).Replace("[", $"[ /* {Marker} */", StringComparison.Ordinal);
}
