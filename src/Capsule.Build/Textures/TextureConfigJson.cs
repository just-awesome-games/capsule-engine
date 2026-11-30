using System.ComponentModel;
using System.Text.Json.Serialization;
using Capsule.Assets;
using Capsule.Rendering;

namespace Capsule.Build.Textures;

/// <summary>A texture's settings, as a <c>&lt;file&gt;.&lt;ext&gt;.config.json</c> sidecar or a folder file's <c>"texture"</c> block holds them.</summary>
/// <remarks>A missing setting is null and inherits. Only a sidecar names its schema, and a folder file reads its block without <see cref="Schema"/>.</remarks>
[Description("A <file>.<ext>.config.json holding the settings of the one texture it names beside it. A setting it omits takes its value from the nearest folder .config.json that sets it.")]
internal sealed class TextureConfigJson
{
    /// <summary>Every texture setting and its values, as a refusal lists them.</summary>
    internal const string Menu =
        "A texture's settings are \"atlas\" (an atlas name or false), \"format\" (\"rgba\" or \"r8\"), \"sampling\" (\"linear\" or \"point\") and \"compression\" (\"bc7\" or false).";

    /// <summary>What a texture's sidecar holds, as a refusal describes it.</summary>
    internal const string Shape = "A sidecar holds its asset's settings, as { \"format\": \"r8\" }. " + Menu;

    // Read and ignored.
    [JsonPropertyName(SchemaKeyConverter.Key)]
    [JsonConverter(typeof(SchemaKeyConverter))]
    public string? Schema { get; set; }

    [Description("The atlas this texture packs onto, or false to ship the texture on its own. A <name>.atlas.json under Assets/ declares the atlas <name>. A font's page never packs.")]
    public AtlasSetting? Atlas { get; set; }

    [Description("How the texture's texels are stored. \"rgba\" is four 8-bit channels. \"r8\" is one 8-bit channel, read from a non-interlaced greyscale PNG's values or an indexed PNG's palette indices.")]
    public TextureFormatSetting? Format { get; set; }

    [Description("How the texture is filtered wherever it is drawn or sampled. \"linear\" blends neighbouring texels, and \"point\" takes the nearest one.")]
    public TextureSampling? Sampling { get; set; }

    [Description("How the texture's texels are held on the GPU. \"bc7\" compresses an rgba texture to a quarter of its memory and upload, at a small loss in quality, and false keeps every texel exact. An r8 texture is refused \"bc7\", and a font's page is never compressed.")]
    public TextureCompression? Compression { get; set; }
}
