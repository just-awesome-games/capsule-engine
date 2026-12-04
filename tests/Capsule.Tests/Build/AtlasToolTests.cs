using Capsule.Assets;
using Capsule.Build.Atlases;
using Capsule.Build.Textures;
using Capsule.Rendering;
using Capsule.Runtime.Assets;
using Capsule.Tests.Runtime;

namespace Capsule.Tests.Build;

/// <summary>
/// The atlas pass inside one run: what it ships in place of its members, which edits repack which
/// atlas, and the texels a page holds.
/// </summary>
public sealed class AtlasToolTests
{
    private const string Map = ToolWorkspace.Out + "/assets/textures.json";

    private const string Game = """{ "texture": { "atlas": "game" } }""";

    // A 1x1 24-bit BMP, which the build's image decoder reads and the runtime's does not.
    private static readonly byte[] NotAPng =
    [
        .. "BM"u8, 58, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0,
        40, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 255, 0,
    ];

    // The runtime finds a packed texture by its handle, which the map spells in lower case. An
    // extension or atlas name the author capitalized is lowered everywhere the build writes it.
    [Fact]
    public void ARunWithAnAtlas_ShipsItsPagesAndMapInsteadOfItsMembers_AllInLowerCase()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/Textures/Actors/Hero.PNG", 4, 3);
        workspace.WritePng("Assets/Textures/Loose.PNG", 2, 2);
        workspace.Write("Assets/Textures/Actors/Hero.PNG.config.json", """{ "atlas": "game" }""");
        workspace.Write("Assets/Atlases/Game.atlas.json", "{}");

        workspace.Succeed();

        Assert.Equal(["atlases/game.0.png", "textures.json", "textures/loose.png"], workspace.Shipped);
        Assert.Equal("""{"textures":{"textures/actors/hero":{"page":"atlases/game.0","x":1,"y":1,"width":4,"height":3}}}""", File.ReadAllText(workspace.Full(Map)));
        Assert.Contains("TextureHandle(\"textures/actors/hero\", \".png\")", workspace.Generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditedMemberOrAtlasFile_RepacksOnlyItsAtlas()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WritePng("Assets/tiles.png", 4, 3);
        workspace.Write("Assets/hero.png.config.json", """{ "atlas": "actors" }""");
        workspace.Write("Assets/tiles.png.config.json", """{ "atlas": "world" }""");
        workspace.Write("Assets/actors.atlas.json", "{}");
        workspace.Write("Assets/world.atlas.json", "{}");
        workspace.Succeed();

        workspace.WritePng("Assets/hero.png", 4, 3, seed: 7);
        workspace.Succeed();

        Assert.Equal(["atlases: Assets/actors.atlas.json"], workspace.Built);

        workspace.Write("Assets/world.atlas.json", """{ "maxSize": 2048 }""");
        workspace.Succeed();

        Assert.Equal(["atlases: Assets/world.atlas.json"], workspace.Built);
    }

    [Fact]
    public void AConfigEditMovingATextureBetweenAtlases_RepacksBoth()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WritePng("Assets/tiles.png", 4, 3);
        workspace.WritePng("Assets/crate.png", 4, 3);
        workspace.Write("Assets/.config.json", """{ "texture": { "atlas": "actors" } }""");
        workspace.Write("Assets/tiles.png.config.json", """{ "atlas": "world" }""");
        workspace.Write("Assets/actors.atlas.json", "{}");
        workspace.Write("Assets/world.atlas.json", "{}");
        workspace.Succeed();

        workspace.Write("Assets/crate.png.config.json", """{ "atlas": "world" }""");
        workspace.Succeed();

        Assert.Equal(["atlases: Assets/actors.atlas.json", "atlases: Assets/world.atlas.json"], workspace.Built);
    }

    // A page holds one format and one sampling. A draw never splits for sampling inside a page.
    [Fact]
    public void MembersOfOneAtlasDifferingInFormatOrSampling_LandOnDifferentPages()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WriteGreyPng("Assets/glow.png", 4, 3);
        workspace.WritePng("Assets/tiles.png", 4, 3);
        workspace.Write("Assets/.config.json", Game);
        workspace.Write("Assets/game.atlas.json", "{}");
        workspace.Write("Assets/glow.png.config.json", """{ "format": "r8" }""");
        workspace.Write("Assets/tiles.png.config.json", """{ "sampling": "point" }""");

        workspace.Succeed();

        Assert.Equal(["atlases/game.0.png", "atlases/game.1.png", "atlases/game.2.png", "textures.json"], workspace.Shipped);
        Assert.Equal(
            """{"pages":{"atlases/game.1":{"sampling":"point"},"atlases/game.2":{"format":"r8"}},"textures":{"glow":{"page":"atlases/game.2","x":1,"y":1,"width":4,"height":3},"hero":{"page":"atlases/game.0","x":1,"y":1,"width":4,"height":3},"tiles":{"page":"atlases/game.1","x":1,"y":1,"width":4,"height":3}}}""",
            File.ReadAllText(workspace.Full(Map)));
    }

    // A compressed member packs onto a page of compressed members alone, which ships as a DDS file of
    // its blocks. A page's extent is whole blocks already. No 4x4 block holds texels of two members'
    // cells, whose colours one block cannot always keep apart.
    [Fact]
    public void CompressedMembers_PackOntoADdsPageOfTheirOwn_NoBlockSharedBetweenTwo()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WritePng("Assets/sky.png", 5, 3);
        workspace.WritePng("Assets/hill.png", 5, 3, seed: 7);
        workspace.WritePng("Assets/tree.png", 2, 6, seed: 3);
        workspace.Write("Assets/.config.json", """{ "texture": { "atlas": "game", "compression": "bc7" } }""");
        workspace.Write("Assets/hero.png.config.json", """{ "compression": false }""");
        workspace.Write("Assets/game.atlas.json", "{}");

        workspace.Succeed();

        Assert.Equal(["atlases/game.0.png", "atlases/game.1.dds", "textures.json"], workspace.Shipped);
        using System.Text.Json.JsonDocument map = System.Text.Json.JsonDocument.Parse(File.ReadAllText(workspace.Full(Map)));
        Assert.Equal("""{"compression":"bc7"}""", map.RootElement.GetProperty("pages").GetProperty("atlases/game.1").GetRawText());
        HashSet<(int, int)>[] blocks = [.. ((string[])["sky", "hill", "tree"]).Select(key =>
        {
            System.Text.Json.JsonElement cell = map.RootElement.GetProperty("textures").GetProperty(key);
            Assert.Equal("atlases/game.1", cell.GetProperty("page").GetString());
            int x = cell.GetProperty("x").GetInt32() - AtlasStep.Extrude;
            int y = cell.GetProperty("y").GetInt32() - AtlasStep.Extrude;
            int right = x + cell.GetProperty("width").GetInt32() + (2 * AtlasStep.Extrude);
            int bottom = y + cell.GetProperty("height").GetInt32() + (2 * AtlasStep.Extrude);
            return Enumerable.Range(x / 4, ((right - 1) / 4) - (x / 4) + 1)
                .SelectMany(column => Enumerable.Range(y / 4, ((bottom - 1) / 4) - (y / 4) + 1).Select(row => (column, row)))
                .ToHashSet();
        })];
        Assert.Empty(blocks[0].Intersect(blocks[1]));
        Assert.Empty(blocks[0].Intersect(blocks[2]));
        Assert.Empty(blocks[1].Intersect(blocks[2]));

        using FileStream file = File.OpenRead(workspace.Full(ToolWorkspace.Out + "/assets/atlases/game.1.dds"));
        using DecodedTexture page = TextureDecoder.DecodeBlocks(file, "page");
        Assert.Equal((0, 0), (page.Width % 4, page.Height % 4));
    }

    // A compressed texture that holds no PNG fails its own derivation, naming it.
    [Fact]
    public void ACompressedTextureThatIsNoPng_FailsNamingIt()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/sky.png", NotAPng);
        workspace.Write("Assets/sky.png.config.json", """{ "compression": "bc7" }""");

        Assert.Contains("Assets/sky.png: is not a PNG. Export it again as a PNG.", workspace.Fail(), StringComparison.Ordinal);
    }

    // A compressed texture no atlas packs ships as a page of its own, padded out to whole blocks with its
    // last row and column. The map serves its handle from that page at its authored size. Setting it
    // back uncompressed derives only that texture again.
    [Fact]
    public void AnUnpackedCompressedTexture_ShipsAsAPageOfItsOwn()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/Backdrops/sky.png", 6, 5);
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.Write("Assets/Backdrops/sky.png.config.json", """{ "compression": "bc7", "sampling": "point" }""");

        workspace.Succeed();

        Assert.Equal(["backdrops/sky.dds", "hero.png", "textures.json"], workspace.Shipped);
        Assert.Equal(
            """{"pages":{"backdrops/sky":{"sampling":"point","compression":"bc7"}},"textures":{"backdrops/sky":{"page":"backdrops/sky","x":0,"y":0,"width":6,"height":5}}}""",
            File.ReadAllText(workspace.Full(Map)));
        TextureMap map = TextureMap.Load(new ContentPlatform(workspace.Full(ToolWorkspace.Out)));
        Assert.True(map.TryGet(new TextureHandle("backdrops/sky", ".png"), out AtlasSlot slot));
        Assert.Equal(new AtlasSlot(new TextureHandle("backdrops/sky", ".dds"), 0, 0, 6, 5), slot);
        Assert.Equal(new TextureFacts(false, TextureSampling.Point, TextureCompression.Bc7), map.Facts(slot.Page));
        using (FileStream file = File.OpenRead(workspace.Full(ToolWorkspace.Out + "/assets/backdrops/sky.dds")))
        using (DecodedTexture page = TextureDecoder.DecodeBlocks(file, "sky"))
        {
            Assert.Equal((8, 8), (page.Width, page.Height));
        }

        workspace.Write("Assets/Backdrops/sky.png.config.json", """{ "compression": false, "sampling": "point" }""");
        workspace.Succeed();

        Assert.Equal(["textures: Assets/Backdrops/sky.png"], workspace.Built);
        Assert.Equal(["backdrops/sky.png", "hero.png", "textures.json"], workspace.Shipped);
    }

    // Members of one page holding the same texels share one cell, and each is still found by its own handle.
    [Fact]
    public void MembersHoldingTheSameTexels_ShareOneCell()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WritePng("Assets/twin.png", 4, 3);
        workspace.WritePng("Assets/other.png", 4, 3, seed: 7);
        workspace.Write("Assets/.config.json", Game);
        workspace.Write("Assets/game.atlas.json", "{}");

        workspace.Succeed();

        using System.Text.Json.JsonDocument map = System.Text.Json.JsonDocument.Parse(File.ReadAllText(workspace.Full(Map)));
        string[] cells = [.. ((string[])["hero", "twin", "other"]).Select(key => map.RootElement.GetProperty("textures").GetProperty(key).GetRawText())];
        Assert.Equal(cells[0], cells[1]);
        Assert.NotEqual(cells[0], cells[2]);
    }

    // Removing the last atlas leaves nothing of it shipping, the map included.
    [Fact]
    public void ARunWithoutTheAtlas_ShipsItsMembersAndNoPage()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/Textures/hero.png", 4, 3);
        workspace.Write("Assets/.config.json", Game);
        workspace.Write("Assets/game.atlas.json", "{}");
        workspace.Succeed();

        File.Delete(workspace.Full("Assets/.config.json"));
        File.Delete(workspace.Full("Assets/game.atlas.json"));
        workspace.Succeed();

        Assert.Equal(["textures/hero.png"], workspace.Shipped);
    }

    // The atlas file's maxSize bounds its pages, and a member that cannot fit with its border fails.
    [Fact]
    public void ATextureLargerThanItsAtlasMaxSize_FailsNamingTheTexture()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/Textures/wide.png", 15, 1);
        workspace.Write("Assets/.config.json", Game);
        workspace.Write("Assets/game.atlas.json", """{ "maxSize": 16 }""");

        Assert.Contains("Assets/Textures/wide.png: is 15x1, which with its 1-texel border exceeds the 16-texel page of the atlas \"game\"", workspace.Fail(), StringComparison.Ordinal);
    }

    // A 2x2 member placed at (1, 1) on a 6x6 page: its own texels land where placed, its edges and
    // corners repeat one texel outward, and nothing else changes.
    [Fact]
    public void Blit_ExtrudesEveryEdgeAndCornerAndLeavesTheRestUntouched()
    {
        byte[] red = [255, 0, 0, 255];
        byte[] green = [0, 255, 0, 255];
        byte[] blue = [0, 0, 255, 128];
        byte[] clear = [0, 0, 0, 0];
        Texels member = new([.. red, .. green, .. blue, .. clear], 2, 2, 4);
        byte[] page = new byte[6 * 6 * 4];

        TexturePixels.Blit(page, 6, member, 1, 1, border: 1);

        (int X, int Y, byte[] Expected)[] texels =
        [
            (1, 1, red), (2, 1, green), (1, 2, blue), (2, 2, clear),
            (0, 0, red), (1, 0, red), (0, 1, red),
            (2, 0, green), (3, 0, green), (3, 1, green),
            (0, 2, blue), (0, 3, blue), (1, 3, blue),
            (3, 2, clear), (2, 3, clear), (3, 3, clear),
            (4, 0, clear), (4, 4, clear), (0, 4, clear), (5, 5, clear),
        ];
        foreach ((int x, int y, byte[] expected) in texels)
        {
            Assert.Equal(expected, page[(((y * 6) + x) * 4)..((((y * 6) + x) * 4) + 4)]);
        }
    }
}
