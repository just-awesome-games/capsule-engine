using System.Buffers;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Capsule.Assets;
using Capsule.Rendering;

namespace Capsule.Scenes;

// The file shape the reader and the schema take, mapped one to one onto the JSON. Write writes the same fields in
// the same order.
// Every member is nullable where the reader must tell an omitted field from a present one. The reader
// then names the defect instead of reading a default. Each object's undeclared keys are its class's
// [Authorable] members, which the generated applier reads and refuses when no member takes one.
[Description("A scene document: every entity a scene places. Any other key sets the member the composing scene class marks [Authorable], the engine's own Scene members among them.")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed class SceneDocumentJson
{
    // The levels a document may nest, the reader's default. The document is the first level and an entry the third.
    internal const int MaxDepth = 64;

    // The serializer reads only the declared fields. ReadMembers collects every other key in one walk of the bytes.
    private static readonly JsonTypeInfo<SceneDocumentJson> Declared = DeclaredFieldsOnly();

    // Read and ignored. The writer never sets it, and no written or shipped document carries it.
    [JsonPropertyName(SceneDocumentKeys.Document.Schema)]
    [JsonConverter(typeof(SchemaKeyConverter))]
    public string? Schema { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Document.BaseScene)]
    [Description("The key of an abstract Scene subclass. The composed scene derives from it. Absent composes a plain Scene.")]
    public string? BaseScene { get; set; }

    // A null entry reaches the reader, which names it. An initializer here would invent data the format
    // never accepted.
    [JsonPropertyName(SceneDocumentKeys.Document.Entities)]
    [Description("Every entry the scene places, in document order. Write an empty list for a scene with nothing in it.")]
    [Required]
    public SceneEntryJson?[]? Entities { get; set; }

    // Marks the object open in the schema. ReadMembers collects these keys, and Write writes them ahead of entities.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Members { get; set; }

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    // Throws SceneDocumentFormatException when the JSON is malformed or empty, or breaks the format's shape. The
    // document keeps utf8 as its members' bytes. The caller never changes them afterwards.
    internal static SceneDocument Read(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.Span.StartsWith(Utf8Bom))
        {
            utf8 = utf8[Utf8Bom.Length..];
        }

        SceneDocumentJson? document;
        try
        {
            document = JsonSerializer.Deserialize(utf8.Span, Declared);
        }
        catch (JsonException ex)
        {
            throw new SceneDocumentFormatException($"malformed scene document JSON: {ex.Message}", ex);
        }

        if (document is null)
        {
            throw new SceneDocumentFormatException("the scene document file is empty.");
        }

        return document.ToDocument(utf8);
    }

    // The serializer's view of the file with no extension data. It builds no element per member.
    private static JsonTypeInfo<SceneDocumentJson> DeclaredFieldsOnly()
    {
        JsonSerializerOptions options = new(SceneDocumentJsonContext.Default.Options)
        {
            TypeInfoResolver = SceneDocumentJsonContext.Default.WithAddedModifier(static info =>
            {
                if (info.Type == typeof(SceneDocumentJson) || info.Type == typeof(SceneEntryJson))
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                    {
                        if (info.Properties[i].IsExtensionData)
                        {
                            info.Properties.RemoveAt(i);
                        }
                    }
                }
            }),
        };

        return (JsonTypeInfo<SceneDocumentJson>)options.GetTypeInfo(typeof(SceneDocumentJson));
    }

    // The document as compact UTF-8 JSON. Each object writes its declared fields in declaration order and then its
    // members in authored order, except that the scene's members sit ahead of its entries.
    internal static byte[] Write(SceneDocument document)
    {
        ArrayBufferWriter<byte> written = new();
        using (Utf8JsonWriter writer = new(written))
        {
            writer.WriteStartObject();
            if (document.BaseScene is { } baseScene)
            {
                writer.WriteString(SceneDocumentKeys.Document.BaseScene, baseScene);
            }

            document.Authored?.WriteTo(writer);
            writer.WriteStartArray(SceneDocumentKeys.Document.Entities);
            foreach (SceneDocumentEntry entry in document.Entries)
            {
                WriteEntry(writer, entry);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return written.WrittenSpan.ToArray();
    }

    // An absent position or rotation is 0 and an absent scale is identity. Each is skipped at its default.
    private static void WriteEntry(Utf8JsonWriter writer, SceneDocumentEntry entry)
    {
        EntitySpawn spawn = entry.Spawn;
        writer.WriteStartObject();
        if (entry.Id is { } id)
        {
            writer.WriteString(SceneDocumentKeys.Entry.Id, id);
        }

        if (spawn.Name is { } name)
        {
            writer.WriteString(SceneDocumentKeys.Entry.Name, name);
        }

        writer.WriteString(SceneDocumentKeys.Entry.Type, entry.Type);
        if (spawn.Position.X != 0f)
        {
            writer.WriteNumber(SceneDocumentKeys.Entry.X, spawn.Position.X);
        }

        if (spawn.Position.Y != 0f)
        {
            writer.WriteNumber(SceneDocumentKeys.Entry.Y, spawn.Position.Y);
        }

        if (spawn.Rotation != 0f)
        {
            writer.WriteNumber(SceneDocumentKeys.Entry.Rotation, Degrees(spawn.Rotation));
        }

        if (spawn.Scale != Vector2.One)
        {
            WritePair(writer, SceneDocumentKeys.Entry.Scale, spawn.Scale);
        }

        if (spawn.ZIndex is { } zIndex)
        {
            writer.WriteNumber(SceneDocumentKeys.Entry.ZIndex, zIndex);
        }

        if (spawn.ScrollFactor is { } factor)
        {
            WritePair(writer, SceneDocumentKeys.Entry.ScrollFactor, factor);
        }

        if (spawn.ScrollOffset is { } offset)
        {
            WritePair(writer, SceneDocumentKeys.Entry.ScrollOffset, offset);
        }

        if (spawn.Visible is { } visible)
        {
            writer.WriteBoolean(SceneDocumentKeys.Entry.Visible, visible);
        }

        if (spawn.Tint is { } tint)
        {
            writer.WriteString(SceneDocumentKeys.Entry.Tint, Hex(tint));
        }

        if (spawn.Unlit is { } unlit)
        {
            writer.WriteBoolean(SceneDocumentKeys.Entry.Unlit, unlit);
        }

        entry.Authored?.WriteTo(writer);
        writer.WriteEndObject();
    }

    private static void WritePair(Utf8JsonWriter writer, string field, Vector2 pair)
    {
        writer.WriteStartArray(field);
        writer.WriteNumberValue(pair.X);
        writer.WriteNumberValue(pair.Y);
        writer.WriteEndArray();
    }

    // Checks the format's shape. The document model checks its own invariants. Members come from utf8, the
    // bytes this was read from.
    private SceneDocument ToDocument(ReadOnlyMemory<byte> utf8)
    {
        if (Entities is not { } entries)
        {
            throw new SceneDocumentFormatException(
                "the scene document has no entities. Write an empty list for a scene with nothing in it.");
        }

        AuthoredObject?[] members = ReadMembers(utf8, entries.Length);
        SceneDocumentEntry[] documentEntries = new SceneDocumentEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            SceneEntryJson entry = entries[i] ?? throw new SceneDocumentFormatException($"entities[{i}] is null. Write an object with a type.");
            EntitySpawn spawn = new(new Vector2(entry.X ?? 0f, entry.Y ?? 0f))
            {
                Name = entry.Name,
                Rotation = float.DegreesToRadians(entry.Rotation ?? 0f),
                Scale = Pair(entry.Scale, i, SceneDocumentKeys.Entry.Scale) ?? Vector2.One,
                ZIndex = entry.ZIndex,
                ScrollFactor = Pair(entry.ScrollFactor, i, SceneDocumentKeys.Entry.ScrollFactor),
                ScrollOffset = Pair(entry.ScrollOffset, i, SceneDocumentKeys.Entry.ScrollOffset),
                Visible = entry.Visible,
                Tint = Color(entry.Tint, i),
                Unlit = entry.Unlit,
            };
            documentEntries[i] = new SceneDocumentEntry(entry.Type ?? string.Empty, spawn) { Id = entry.Id, Authored = members[i + 1] };
        }

        return new SceneDocument(documentEntries, members[0], BaseScene, parsed: true);
    }

    // The undeclared keys of the document and of each entry, or null where there are none: the document's at 0
    // and entry i's at i + 1. One walk of utf8 collects them as slices of it, and nothing is parsed. An entry that
    // authors the same keys as the one before it shares its array of them. The serializer has already validated
    // the JSON and the shape this walk relies on, but not that every member name is UTF-8.
    private static AuthoredObject?[] ReadMembers(ReadOnlyMemory<byte> utf8, int entryCount)
    {
        AuthoredObject?[] members = new AuthoredObject?[entryCount + 1];
        AuthoredObject.KeyTable scene = new(SceneDocumentKeys.Document.Keys);
        AuthoredObject.KeyTable entries = new(SceneDocumentKeys.Entry.Keys);
        Utf8JsonReader reader = new(utf8.Span);

        // The place in members of the entry being read, or 0 while the document's own members are.
        int reading = 0;
        try
        {
            reader.Read();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals(SceneDocumentKeys.Document.Entities))
                {
                    // A repeated key reads its last value, as the serializer does. Only the last value is a list of
                    // entryCount objects.
                    Array.Clear(members, 1, entryCount);
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        for (int i = 1; reader.Read() && reader.TokenType != JsonTokenType.EndArray; i++)
                        {
                            if (reader.TokenType == JsonTokenType.StartObject && i <= entryCount)
                            {
                                reading = i;
                                members[i] = AuthoredObject.Read(ref reader, utf8, entries);
                                reading = 0;
                            }
                            else
                            {
                                reader.Skip();
                            }
                        }
                    }
                }
                else
                {
                    scene.Add(ref reader, utf8);
                }
            }
        }
        catch (InvalidOperationException ex) when (ex.InnerException is DecoderFallbackException)
        {
            // The reader refuses a member name that is not UTF-8 as it transcodes it. Any other failure here is a bug,
            // and passes as it is.
            throw new SceneDocumentFormatException(
                $"malformed scene document JSON: {(reading == 0 ? "the document" : $"entities[{reading - 1}]")} has a member name that is not UTF-8. Save the file as UTF-8.",
                ex);
        }

        members[0] = scene.Build();

        return members;
    }

    // The shortest degrees that read back as exactly these radians. A turn read from degrees writes the
    // degrees it was read from, and a written document reads back equal.
    private static float Degrees(float radians)
    {
        float degrees = float.RadiansToDegrees(radians);
        for (int digits = 1; digits < 9; digits++)
        {
            float shorter = float.Parse(degrees.ToString("G" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            if (float.DegreesToRadians(shorter) == radians)
            {
                return shorter;
            }
        }

        return degrees;
    }

    // Reads a two-component pair, returning null when the field is absent. Checks the component
    // count only. The document model validates the values.
    private static Vector2? Pair(float[]? pair, int index, string field)
    {
        if (pair is null)
        {
            return null;
        }

        if (pair.Length != 2)
        {
            throw new SceneDocumentFormatException(
                $"entities[{index}] has a {field} of {pair.Length} components. Write it as [x, y], or omit the field.");
        }

        return new Vector2(pair[0], pair[1]);
    }

    // Reads an entry's tint, returning null when the field is absent.
    private static ColorRgba? Color(string? hex, int index)
    {
        if (hex is null)
        {
            return null;
        }

        try
        {
            return ColorRgba.FromHex(hex);
        }
        catch (FormatException ex)
        {
            throw new SceneDocumentFormatException(
                $"entities[{index}] has a {SceneDocumentKeys.Entry.Tint} of \"{hex}\", which is not a colour. Write it as \"#rrggbb\" or as \"#rrggbbaa\" with the alpha last, or omit the field.",
                ex);
        }
    }

    // An opaque colour takes the shorter form. An authored "#rrggbb" then writes back as it was read.
    private static string Hex(ColorRgba color) => color.A == byte.MaxValue
        ? string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}");
}

[Description("One entry: the entity it places. Any other key sets the member the entity's class marks [Authorable].")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed class SceneEntryJson
{
    [JsonPropertyName(SceneDocumentKeys.Entry.Id)]
    [Description("The entry's id, which an entity reference names, unique in the document: lower-case letters and digits, starting with a letter, in words joined by single hyphens. Absent on an entry nothing references.")]
    [RegularExpression(SceneDocumentEntry.IdPattern)]
    public string? Id { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Name)]
    [Description("The entity's name, which a scene finds it by. It is not blank and does not end in a number in parentheses, which the scene gives. Absent keeps the name the entity's class sets, or its type name.")]
    [SchemaLength(1)]
    public string? Name { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Type)]
    [Description("The type key of the entity class the entry places, \"tile-map\" for the engine's tile map.")]
    [Required]
    [SchemaLength(1)]
    public string? Type { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.X)]
    [Description("The entry's x position. Absent is 0.")]
    [DefaultValue(0f)]
    public float? X { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Y)]
    [Description("The entry's y position. Absent is 0.")]
    [DefaultValue(0f)]
    public float? Y { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Rotation)]
    [Description("The turn in degrees, clockwise on screen. Absent is 0.")]
    [DefaultValue(0f)]
    public float? Rotation { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Scale)]
    [Description("The raw authored factor as [x, y], both finite and greater than zero. Absent is identity.")]
    [SchemaLength(2, 2)]
    [Range(0d, double.MaxValue, MinimumIsExclusive = true)]
    public float[]? Scale { get; set; }

    // An authored 0 is an ordinary band and is written back. It stays distinct from an absent field.
    [JsonPropertyName(SceneDocumentKeys.Entry.ZIndex)]
    [Description("The entry's draw band. Absent keeps the band the entity's class sets.")]
    public int? ZIndex { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.ScrollFactor)]
    [Description("How far the entry moves with the camera, as [x, y], both finite. Absent keeps the factor the entity's class sets.")]
    [SchemaLength(2, 2)]
    public float[]? ScrollFactor { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.ScrollOffset)]
    [Description("How far the entry's drawing moves after its scroll factor, in world units, as [x, y], both finite. Absent keeps the offset the entity's class sets.")]
    [SchemaLength(2, 2)]
    public float[]? ScrollOffset { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Visible)]
    [Description("Whether the entry and its children draw. A hidden entry still steps, collides and plays sound. Absent keeps the setting the entity's class makes.")]
    public bool? Visible { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Tint)]
    [Description("The colour multiplied into everything the entry draws, alpha included, as \"#rrggbb\" or \"#rrggbbaa\" with the alpha last. Absent keeps the tint the entity's class sets.")]
    [RegularExpression("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$")]
    public string? Tint { get; set; }

    // An authored false is kept and written back. It overrides a class that sets the entity unlit.
    [JsonPropertyName(SceneDocumentKeys.Entry.Unlit)]
    [Description("Whether everything the entry draws keeps its own colour in a lit frame, which the scene's ambient and its lights do not multiply. Absent keeps the setting the entity's class makes.")]
    public bool? Unlit { get; set; }

    // Marks the object open in the schema. ReadMembers collects these keys.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Members { get; set; }
}
