using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Rendering;

namespace Capsule.Assets;

// The shipped texture map, holding only non-default run-time facts. The build writes it and the
// runtime reads it once at boot. A packed texture maps to its page, the texel its (0, 0) landed on
// and its own size. Any other texture maps to a non-default format or sampling, and any page to a
// non-default format, sampling or compression. Only a page is compressed, and a compressed texture
// no atlas packs is a page of its own. A game whose every texture is unpacked and default ships no
// map.
internal sealed class TextureMapJson
{
    // Where the map ships, below assets/. The name holds a '.', which no asset key does.
    internal const string ShippedPath = "textures.json";

    [JsonPropertyName("pages")]
    public IDictionary<string, TextureEntryJson>? Pages { get; set; }

    [JsonPropertyName("textures")]
    public IDictionary<string, TextureEntryJson>? Textures { get; set; }
}

// One texture's or one page's facts. Each is null when it is the default.
internal sealed class TextureEntryJson
{
    [JsonPropertyName("page")]
    public string? Page { get; set; }

    [JsonPropertyName("x")]
    public int? X { get; set; }

    [JsonPropertyName("y")]
    public int? Y { get; set; }

    [JsonPropertyName("width")]
    public int? Width { get; set; }

    [JsonPropertyName("height")]
    public int? Height { get; set; }

    [JsonPropertyName("format")]
    public TextureFormatSetting? Format { get; set; }

    [JsonPropertyName("sampling")]
    public TextureSampling? Sampling { get; set; }

    [JsonPropertyName("compression")]
    public TextureCompression? Compression { get; set; }

    // The entry for a file of format, sampling and compression, or null when all are the default.
    internal static TextureEntryJson? Facts(TextureFormatSetting format, TextureSampling sampling, TextureCompression compression = default) =>
        format == default && sampling == default && compression == default
            ? null
            : new TextureEntryJson
            {
                Format = format == default ? null : format,
                Sampling = sampling == default ? null : sampling,
                Compression = compression == default ? null : compression,
            };
}

// How a file's texels are held on the device. A file with none ships as a PNG, and one compressed as a
// DDS file of its blocks.
[JsonConverter(typeof(TextureCompressionConverter))]
internal enum TextureCompression
{
    None,

    // Premultiplied BC7 blocks, a byte a texel.
    Bc7,
}

// Spells a compression as its algorithm's lower-case name, and none as false.
internal sealed class TextureCompressionConverter : JsonConverter<TextureCompression>
{
    private static readonly LowerCaseEnumConverter<TextureCompression> Named = new();

    public override TextureCompression Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.False ? TextureCompression.None
            : Named.Read(ref reader, typeToConvert, options) is var named and not TextureCompression.None ? named
            : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, TextureCompression value, JsonSerializerOptions options)
    {
        if (value == TextureCompression.None)
        {
            writer.WriteBooleanValue(false);
        }
        else
        {
            Named.Write(writer, value, options);
        }
    }
}

// How a texture's texels are stored, as its config and the shipped map spell it.
[JsonConverter(typeof(LowerCaseEnumConverter<TextureFormatSetting>))]
internal enum TextureFormatSetting
{
    Rgba,

    // One 8-bit channel.
    R8,
}

// An enum spelled as its member's name in lower case, read only in exactly that spelling.
internal sealed class LowerCaseEnumConverter<T> : JsonConverter<T>
    where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && reader.GetString() is { } spelled
            && Enum.TryParse(spelled, ignoreCase: true, out T value) && Enum.IsDefined(value) && spelled == Spell(value)
                ? value
                : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Spell(value));

    // A number parses too. An undefined one spells as its own digits and is refused as undefined. A
    // defined one spells as its member's name and differs from the number.
    private static string Spell(T value) => value.ToString().ToLowerInvariant();
}

// Reflection-based serialization is off solution-wide.
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TextureMapJson))]
internal sealed partial class TextureMapJsonContext : JsonSerializerContext;
