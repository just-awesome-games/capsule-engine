using System.Text;
using Capsule.Assets;
using Capsule.Rendering;
using Capsule.Runtime.Assets;
using Capsule.Tests.Runtime;

namespace Capsule.Tests.Build;

/// <summary>
/// Config and atlas files inside one run: how each setting resolves down a chain of folder files and a
/// sidecar, what a member's summary says about it, and the files the build refuses.
/// </summary>
public sealed class AssetConfigTests
{
    // The nearest file wins per setting, and an explicit default overrides an inherited value. The
    // summary names only a setting that is not its default. The nested .config.json also proves a
    // dotfile below Assets/ is discovered. A root "$schema" is ignored in every shape.
    [Fact]
    public void EachSetting_ResolvesToTheNearestFileAndTheSummaryNamesIt()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/Actors/hero.png", 4, 3);
        workspace.WritePng("Assets/Actors/foe.png", 4, 3);
        workspace.Write("Assets/.config.json", """{ "$schema": "folder", "texture": { "atlas": "game", "sampling": "point" } }""");
        workspace.Write("Assets/Actors/.config.json", """{ "texture": { "sampling": "linear" } }""");
        workspace.Write("Assets/Actors/foe.png.config.json", """{ "sampling": "point" }""");
        workspace.Write("Assets/Actors/hero.png.config.json", """{ "$schema": "texture", "atlas": false }""");
        workspace.Write("Assets/game.atlas.json", """{ "$schema": "atlas" }""");

        workspace.Succeed();

        Assert.Contains(
            """/// <summary><c>actors/foe.png</c>, with atlas "game" from <c>.config.json</c> and sampling "point" from <c>Actors/foe.png.config.json</c>.</summary>""",
            workspace.Generated,
            StringComparison.Ordinal);
        Assert.Contains("""/// <summary><c>actors/hero.png</c>.</summary>""", workspace.Generated, StringComparison.Ordinal);
        Assert.Equal(["actors/hero.png", "atlases/game.0.png", "textures.json"], workspace.Shipped);
    }

    // A texture's sampling is an asset fact the runtime reads from what the build shipped. A texture no
    // config gives a sampling filters linearly whatever the frame, and a pixel-perfect frame's point
    // sampler reaches only the engine's own textures.
    [Fact]
    public void ATexturesSampling_ReachesTheRuntime_AndAnUnsetOneFiltersLinearly()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 3);
        workspace.WritePng("Assets/tiles.png", 4, 3);
        workspace.Write("Assets/tiles.png.config.json", """{ "sampling": "point" }""");

        workspace.Succeed();

        TextureMap map = TextureMap.Load(new ContentPlatform(workspace.Full(ToolWorkspace.Out)));
        Assert.Equal(TextureSampling.Point, map.Facts(new TextureHandle("tiles", ".png")).Sampling);
        Assert.Equal(TextureSampling.Linear, map.Facts(new TextureHandle("hero", ".png")).Sampling);
    }

    [Theory]
    [InlineData("Assets/.config.json", """{ "texture": { "padding": 2 } }""", "has an unknown kind or setting at $.texture.padding (line 1, byte 26). A folder's .config.json is keyed by asset kind")]
    [InlineData("Assets/glow.png.config.json", """{ "sampling": "POINT" }""", "has an invalid value at $.sampling (line 1, byte 22).")]
    [InlineData("Assets/glow.png.config.json", """{ "atlas": "a/b" }""", "has an invalid value at $.atlas (line 1, byte 17).")]
    [InlineData("Assets/.config.json", """{ "texture": { "atlas.name": "game" } }""", "has an unknown kind or setting at $.texture['atlas.name']")]
    [InlineData("Assets/spare.atlas.json", """{ "maxSize": "12" }""", "has an invalid value at $.maxSize (line 1, byte 18). An atlas file holds only the atlas's own settings")]
    [InlineData("Assets/glow.png.config.json", """{ "atlas": true }""", "has an invalid value at $.atlas (line 1, byte 16). A sidecar holds its asset's settings, as { \"format\": \"r8\" }. A texture's settings are \"atlas\" (an atlas name or false)")]
    [InlineData("Assets/.config.json", """{ "texture": { "$schema": "texture" } }""", "has an unknown kind or setting at $.texture.$schema (line 1, byte 26).")]
    [InlineData("Assets/.config.json", """{ "texture": { "$schema": null } }""", "has an unknown kind or setting at $.texture.$schema (line 1, byte 26).")]
    [InlineData("Assets/glow.png.config.json", """{ "$schema": 7 }""", "\"$schema\" is a number. \"$schema\" is the URL of this file's schema")]
    [InlineData("Assets/spare.atlas.json", """{ "$schema": null }""", "\"$schema\" is null. \"$schema\" is the URL of this file's schema, and the build ignores it. Write the URL as a string, or remove \"$schema\".")]
    [InlineData("Assets/.config.json", """{ "texture": """, "is not valid JSON at line 1")]
    [InlineData("Assets/glow.png.config.json", """{ "atlas": null }""", "has a null at $.atlas. Omit a setting to inherit it, or write its default, such as false for \"atlas\".")]
    [InlineData("Assets/glow.config.json", """{ "format": "r8" }""", "configures \"glow\", and no asset file beside it is named that. A sidecar names its asset's whole file name. Rename it to \"glow.png.config.json\"")]
    [InlineData("Assets/hero.fx.config.json", "{}", "configures the shader \"hero.fx\", and a shader has no settings")]
    [InlineData("Assets/glow.png.config.json", """{ "atlas": "World" }""", "sets \"atlas\" to \"world\", and no \"world.atlas.json\" under Assets/ declares that atlas.")]
    [InlineData("Assets/spare.atlas.json", "{}", "declares the atlas \"spare\", and no texture's \"atlas\" setting names it.")]
    [InlineData("Assets/Other/Game.atlas.json", "{}", "declares the atlas \"game\", which 'Assets/Atlases/game.atlas.json' already declares.")]
    [InlineData("Assets/spare.atlas.json", """{ "textures": ["**"] }""", "has an unknown kind or setting at $.textures (line 1, byte 14). An atlas file holds only the atlas's own settings")]
    [InlineData("Assets/spare.atlas.json", """{ "maxSize": 3000 }""", "sets \"maxSize\" to 3000. An atlas file holds only the atlas's own settings")]
    [InlineData("Assets/spare.atlas.json", """{ "maxSize": 2 }""", "sets \"maxSize\" to 2. An atlas file holds only the atlas's own settings")]
    [InlineData("Assets/spare.atlas.json", """{ "\ud800": null }""", "holds text that is no Unicode.")]
    [InlineData("Assets/glow.png.config.json", """{ "compression": "BC7" }""", "has an invalid value at $.compression")]
    [InlineData("Assets/glow.png.config.json", """{ "compression": true }""", "has an invalid value at $.compression")]
    [InlineData("Assets/glow.png.config.json", """{ "compression": "none" }""", "has an invalid value at $.compression")]
    public void ADefectiveConfig_FailsNamingItsFile(string file, string text, string defect)
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/hero.fx", "not a shader");
        workspace.WritePng("Assets/glow.png", 2, 2);
        workspace.WritePng("Assets/Tiles/wall.png", 2, 2);
        workspace.Write("Assets/Tiles/wall.png.config.json", """{ "atlas": "game" }""");
        workspace.Write("Assets/Atlases/game.atlas.json", "{}");
        workspace.Write(file, text);

        Assert.Contains($"{file}: {defect}", workspace.Fail(), StringComparison.Ordinal);
    }

    // Some editors save a UTF-8 byte order mark ahead of the JSON.
    [Theory]
    [InlineData("Assets/.config.json", """{ "texture": { "sampling": "point" } }""")]
    [InlineData("Assets/en.strings.json", """{ "title": "Title" }""")]
    public void AFileWithAByteOrderMark_ReadsAsOneWithout(string file, string text)
    {
        using ToolWorkspace workspace = new();
        workspace.Write(file, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)]);

        workspace.Succeed();
    }

    // An r8 texture is refused compression, inherited or its own. A compressed texture's summary names
    // the setting and the file that set it.
    [Fact]
    public void AnR8Texture_IsRefusedCompression_AndAnRgbaOnesSummaryNamesIt()
    {
        using ToolWorkspace workspace = new();
        workspace.WritePng("Assets/hero.png", 4, 4);
        workspace.WriteGreyPng("Assets/glow.png", 4, 4);
        workspace.Write("Assets/.config.json", """{ "texture": { "compression": "bc7" } }""");
        workspace.Write("Assets/glow.png.config.json", """{ "format": "r8" }""");

        Assert.Contains(
            "Assets/glow.png: is an r8 texture and cannot be compressed, as '.config.json' sets. Set \"compression\": false in its config.",
            workspace.Fail(),
            StringComparison.Ordinal);

        workspace.Write("Assets/glow.png.config.json", """{ "format": "r8", "compression": false }""");
        workspace.Succeed();

        Assert.Contains(
            """/// <summary><c>hero.png</c>, with compression "bc7" from <c>.config.json</c>.</summary>""",
            workspace.Generated,
            StringComparison.Ordinal);
        Assert.Equal(["glow.png", "hero.dds", "textures.json"], workspace.Shipped);
    }
}
