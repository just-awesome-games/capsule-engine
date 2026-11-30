using System.Text;
using Capsule.Assets;
using Capsule.Build.Textures;
using Capsule.Rendering;
using Capsule.Runtime.Assets;

namespace Capsule.Tests.Runtime;

// How a packed handle reaches its page: the map sends it to the page and the offset of its texel
// (0, 0), leaves an unpacked handle alone, and turns a scene's preload set into the pages the store
// must hold. A page loads once for any member and leaves only when no member wants it.
public sealed class TextureMapTests
{
    private const string Map = """
        { "textures": {
            "actors/hero": { "page": "atlases/game.0", "x": 1, "y": 1, "width": 37, "height": 8 },
            "tiles": { "page": "atlases/game.0", "x": 40, "y": 1, "width": 16, "height": 16 },
            "far/away": { "page": "atlases/game.1", "x": 1, "y": 1, "width": 4, "height": 4 },
            "glow": { "format": "r8" } },
          "pages": { "atlases/game.1": { "sampling": "point" } } }
        """;

    private static readonly TextureHandle Hero = new("actors/hero", ".png");

    private static readonly TextureHandle Tiles = new("tiles", ".png");

    private static readonly TextureHandle Away = new("far/away", ".png");

    private static readonly TextureHandle Loose = new("loose", ".png");

    private static readonly TextureHandle Page0 = new("atlases/game.0", ".png");

    // A packed handle resolves to its page, and a file's settings are read from the page or the
    // unpacked texture that carries them. A material reads it as the part of the page it fills.
    [Fact]
    public void AMappedHandle_ResolvesToItsPageAndAFileToItsSettings()
    {
        TextureMap map = Parse(Map);

        Assert.True(map.TryGet(Tiles, out AtlasSlot tiles));
        Assert.Equal(new AtlasSlot(Page0, 40, 1, 16, 16), tiles);
        Assert.Equal(new System.Numerics.Vector4(0.625f, 0.03125f, 0.25f, 0.5f), tiles.RegionOn(64, 32));
        Assert.False(map.TryGet(Loose, out _));
        Assert.Equal(new TextureFacts(true, TextureSampling.Linear), map.Facts(new TextureHandle("glow", ".png")));
        Assert.Equal(new TextureFacts(false, TextureSampling.Point), map.Facts(new TextureHandle("atlases/game.1", ".png")));
        Assert.Equal(default, map.Facts(Page0));
    }

    [Fact]
    public void TwoMembersOfOnePage_LoadItOnceAndReleaseItOnlyWhenBothLeave()
    {
        TextureMap map = Parse(Map);
        int loads = 0;
        using SceneAssetStore<TextureHandle, DisposalProbe> store = SyncStore.Over<TextureHandle, DisposalProbe>(handle =>
        {
            loads++;
            return new DisposalProbe();
        });
        TextureHandle[] preloads = [Hero, Loose, Tiles];
        Assert.Equal([Page0, Loose, Page0], map.Residency(preloads));
        Assert.Same(preloads, TextureMap.Empty.Residency(preloads));

        store.ChangeScene(map.Residency([Hero, Tiles]));
        DisposalProbe page = store.Get(Page0);

        Assert.Equal(1, loads);

        store.ChangeScene(map.Residency([Tiles, Away]));

        Assert.False(page.Disposed);
        Assert.Equal(2, loads);

        store.ChangeScene(map.Residency([Away]));

        Assert.True(page.Disposed);
    }

    // A compressed page is a DDS file, and its members resolve to it there. The store checks the device
    // for BC7 at boot only when some page is compressed.
    [Fact]
    public void ACompressedPage_IsItsDdsFile()
    {
        TextureMap map = Parse("""
            { "textures": { "far/away": { "page": "atlases/game.1", "x": 1, "y": 1, "width": 4, "height": 4 } },
              "pages": { "atlases/game.1": { "sampling": "point", "compression": "bc7" } } }
            """);

        Assert.True(map.TryGet(Away, out AtlasSlot away));
        Assert.Equal(new TextureHandle("atlases/game.1", ".dds"), away.Page);
        Assert.Equal(new TextureFacts(false, TextureSampling.Point, TextureCompression.Bc7), map.Facts(away.Page));
        Assert.Equal("atlases/game.1", map.Compressed);
        Assert.Null(Parse(Map).Compressed);
    }

    // A cursor's texels are read back on the CPU, and a compressed texture's blocks are not texels.
    [Fact]
    public void ReadRegion_RefusesACompressedTexture_NamingTheFix()
    {
        using TempWorkspace workspace = new("capsule-region-");
        ContentPlatform platform = Content(
            workspace, "atlases/game.0", new byte[8 * 4 * 4], 8, 4, 4,
            """{ "textures": { "hero": { "page": "atlases/game.0", "x": 1, "y": 1, "width": 2, "height": 2 } }, "pages": { "atlases/game.0": { "compression": "bc7" } } }""");
        TextureMap map = TextureMap.Load(platform);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => TextureStore.ReadRegion(platform, map, new TextureHandle("hero", ".png"), new TextureRegion(0, 0, 1, 1)));

        Assert.Contains("\"compression\": false", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_ReturnsTheEmptyMapWhenNoneShipped()
    {
        using TempWorkspace workspace = new("capsule-atlas-");

        Assert.Same(TextureMap.Empty, TextureMap.Load(new ContentPlatform(workspace.Root)));
    }

    [Theory]
    [InlineData("""{ "textures": { "hero": { "x": 1, "y": 1 } } }""")]
    [InlineData("""{ "textures": { "hero": { "page": "atlases/game.0", "x": 1, "y": 1 } } }""")]
    [InlineData("""{ "textures": { "hero": { "sampling": "bilinear" } } }""")]
    [InlineData("""{ "textures": { "hero": { "compression": "bc7" } } }""")]
    [InlineData("""{ "textures": { "hero": { "page": "p", "x": 0, "y": 0, "width": 4, "height": 4 } }, "pages": { "p": { "format": "r8", "compression": "bc7" } } }""")]
    [InlineData("""{ "textures": { "hero": { "page": "p", "x": 0, "y": 0, "width": 4, "height": 4 } }, "pages": { "p": { "compression": "bc4" } } }""")]
    [InlineData("not json")]
    public void Parse_RefusesAMapTheBuildDidNotWrite(string json)
    {
        Assert.Throws<InvalidDataException>(() => Parse(json));
    }

    // A packed texture's page holds its neighbours' texels. Its own size bounds a region, not the page's.
    [Fact]
    public void ARegionPastAPackedTexturesOwnSize_IsRefused()
    {
        using TempWorkspace workspace = new("capsule-region-");
        ContentPlatform platform = Content(
            workspace, "atlases/game.0", new byte[8 * 4 * 4], 8, 4, 4,
            """{ "textures": { "hero": { "page": "atlases/game.0", "x": 1, "y": 1, "width": 2, "height": 2 } } }""");
        TextureMap map = TextureMap.Load(platform);

        Assert.Throws<ArgumentOutOfRangeException>(() => TextureStore.ReadRegion(platform, map, new TextureHandle("hero", ".png"), new TextureRegion(1, 0, 2, 1)));
    }

    /// <summary>A content root holding one PNG of <paramref name="texels"/> at <c>assets/</c><paramref name="png"/> and <paramref name="map"/> as its <c>textures.json</c>.</summary>
    internal static ContentPlatform Content(TempWorkspace workspace, string png, byte[] texels, int width, int height, int channels, string map)
    {
        using (FileStream file = File.Create(workspace.PathTo($"assets/{png}.png")))
        {
            PngWriter.Write(texels, width, height, channels, file);
        }

        File.WriteAllText(workspace.PathTo("assets/textures.json"), map);

        return new ContentPlatform(workspace.Root);
    }

    private static TextureMap Parse(string json)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(json));

        return TextureMap.Parse(stream, "textures.json");
    }
}
