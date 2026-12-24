using System.Buffers;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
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
    [Description("The entries the scene places, in document order. Write an empty list for a scene with nothing in it.")]
    [Required]
    public SceneEntryJson?[]? Entities { get; set; }

    // Throws SceneDocumentFormatException when the JSON is malformed or empty, or breaks the format's shape.
    internal static SceneDocument Read(ReadOnlySpan<byte> utf8)
    {
        utf8 = Unmarked(utf8);

        // A member's text is read as its class asks for it, too late to blame the file.
        if (!Utf8.IsValid(utf8))
        {
            throw new SceneDocumentFormatException("the scene document is not UTF-8. Save the file as UTF-8.");
        }

        SceneDocumentJson? document;
        JsonElement authored;
        try
        {
            document = JsonSerializer.Deserialize(utf8, SceneDocumentJsonContext.Default.SceneDocumentJson);
            authored = JsonElement.Parse(utf8, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new SceneDocumentFormatException($"malformed scene document JSON: {ex.Message}", ex);
        }

        if (document is null)
        {
            throw new SceneDocumentFormatException("the scene document file is empty.");
        }

        return document.ToDocument(authored);
    }

    // json past the byte order mark an editor may put ahead of it.
    internal static ReadOnlySpan<byte> Unmarked(ReadOnlySpan<byte> json) =>
        json[(json.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0)..];

    // The members a caller hands in for owner, kept past the element's own document, or an undefined element for none.
    internal static JsonElement Taken(JsonElement? members, ReadOnlySpan<string> reserved, string owner)
    {
        if (members is not { } handed)
        {
            return default;
        }

        if (handed.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The members are not an object. Write them as { \"name\": value }, or omit them.", nameof(members));
        }

        foreach (string key in reserved)
        {
            if (handed.TryGetProperty(key, out _))
            {
                throw new ArgumentException($"The members include '{key}', which the format reserves for the {owner} itself. Set it on the {owner}.", nameof(members));
            }
        }

        try
        {
            return JsonElement.Parse(
                JsonMarshal.GetRawUtf8Value(handed),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The members are not JSON a scene document takes: {ex.Message}", nameof(members), ex);
        }
    }

    // What authored holds beside its reserved keys, as a new JSON object, or null for nothing.
    internal static JsonElement? MembersOf(JsonElement authored, string[] reserved)
    {
        if (authored.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Dictionary<string, JsonElement> members = [];
        foreach (JsonProperty member in authored.EnumerateObject())
        {
            if (!IsNamed(member, reserved))
            {
                members.Add(member.Name, member.Value);
            }
        }

        return members.Count == 0 ? null : JsonSerializer.SerializeToElement(members, SceneDocumentJsonContext.Default.DictionaryStringJsonElement);
    }

    // Whether member is named one of keys. A plain name compares byte for byte, where NameEquals encodes each key anew.
    internal static bool IsNamed(JsonProperty member, ReadOnlySpan<string> keys)
    {
        ReadOnlySpan<byte> written = JsonMarshal.GetRawUtf8PropertyName(member);
        bool plain = Ascii.IsValid(written) && !written.Contains((byte)'\\');
        foreach (string key in keys)
        {
            if (plain ? Ascii.Equals(written, key) : member.NameEquals(key))
            {
                return true;
            }
        }

        return false;
    }

    // The document as compact UTF-8 JSON. Each object writes its declared fields in declaration order and then its
    // members in authored order, except that the scene's members sit ahead of its entries. An entry's children come last.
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

            WriteMembers(writer, document.Members);
            writer.WritePropertyName(SceneDocumentKeys.Document.Entities);
            WriteEntries(writer, document.Entries, 0, 0);
            writer.WriteEndObject();
        }

        return written.WrittenSpan.ToArray();
    }

    // Writes the list of depth that starts at next, and returns where the entry after it is.
    private static int WriteEntries(Utf8JsonWriter writer, ReadOnlySpan<SceneDocumentEntry> entries, int next, int depth)
    {
        writer.WriteStartArray();
        while (next < entries.Length && entries[next].Depth == depth)
        {
            SceneDocumentEntry entry = entries[next++];
            writer.WriteStartObject();
            WriteMembers(writer, JsonSerializer.SerializeToElement(Entry(entry), SceneDocumentJsonContext.Default.SceneEntryJson));
            WriteMembers(writer, entry.Members);
            if (next < entries.Length && entries[next].Depth > depth)
            {
                writer.WritePropertyName(SceneDocumentKeys.Entry.Children);
                next = WriteEntries(writer, entries, next, depth + 1);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        return next;
    }

    // An absent position or rotation is 0. Each is left out at its default.
    private static SceneEntryJson Entry(SceneDocumentEntry entry)
    {
        EntitySpawn spawn = entry.Spawn;

        return new SceneEntryJson
        {
            Id = entry.Id,
            Name = spawn.Name,
            Type = entry.Type,
            X = spawn.Position.X == 0f ? null : spawn.Position.X,
            Y = spawn.Position.Y == 0f ? null : spawn.Position.Y,
            Rotation = spawn.Rotation == 0f ? null : Degrees(spawn.Rotation),
            Scale = Pair(spawn.Scale),
            ZIndex = spawn.ZIndex,
            ZIndexIsAbsolute = spawn.ZIndexIsAbsolute,
            ScrollFactor = Pair(spawn.ScrollFactor),
            ScrollOffset = Pair(spawn.ScrollOffset),
            Visible = spawn.Visible,
            Tint = spawn.Tint is { } tint ? Hex(tint) : null,
            Unlit = spawn.Unlit,
        };
    }

    private static void WriteMembers(Utf8JsonWriter writer, JsonElement? members)
    {
        if (members is { } written)
        {
            foreach (JsonProperty member in written.EnumerateObject())
            {
                member.WriteTo(writer);
            }
        }
    }

    private static float[]? Pair(Vector2? pair) => pair is { } value ? [value.X, value.Y] : null;

    // Checks the format's shape. The document model checks its own invariants.
    private SceneDocument ToDocument(JsonElement authored)
    {
        if (Entities is not { } entries)
        {
            throw new SceneDocumentFormatException(
                "the scene document has no entities. Write an empty list for a scene with nothing in it.");
        }

        SceneDocumentEntry[] read = new SceneDocumentEntry[Count(entries)];
        Read(entries, authored.GetProperty(SceneDocumentKeys.Document.Entities), read, 0, 0);

        return new SceneDocument(read, authored, BaseScene, parsed: true);
    }

    private static int Count(SceneEntryJson?[]? entries) => entries?.Sum(static entry => 1 + Count(entry?.Children)) ?? 0;

    // Reads a list of depth into read from next on, each entry ahead of the ones under it, and returns where the entry
    // after it goes.
    private static int Read(SceneEntryJson?[] entries, JsonElement authored, SceneDocumentEntry[] read, int next, int depth)
    {
        int place = 0;
        foreach (JsonElement authoredEntry in authored.EnumerateArray())
        {
            ReadOnlySpan<SceneDocumentEntry> earlier = read.AsSpan(0, next);
            SceneEntryJson entry = entries[place++] ?? throw new SceneDocumentFormatException($"{SceneDocument.PathAfter(earlier, depth)} is null. Write an object with a type.");
            EntitySpawn spawn = new(new Vector2(entry.X ?? 0f, entry.Y ?? 0f))
            {
                Name = entry.Name,
                Rotation = float.DegreesToRadians(entry.Rotation ?? 0f),
                Scale = Pair(entry.Scale, SceneDocumentKeys.Entry.Scale, earlier, depth),
                ZIndex = entry.ZIndex,
                ZIndexIsAbsolute = entry.ZIndexIsAbsolute,
                ScrollFactor = Pair(entry.ScrollFactor, SceneDocumentKeys.Entry.ScrollFactor, earlier, depth),
                ScrollOffset = Pair(entry.ScrollOffset, SceneDocumentKeys.Entry.ScrollOffset, earlier, depth),
                Visible = entry.Visible,
                Tint = Color(entry.Tint, earlier, depth),
                Unlit = entry.Unlit,
            };
            read[next++] = new SceneDocumentEntry(entry.Type ?? string.Empty, spawn) { Id = entry.Id, Authored = Authoring(authoredEntry), Depth = depth };
            if (entry.Children is { } children)
            {
                next = Read(children, authoredEntry.GetProperty(SceneDocumentKeys.Entry.Children), read, next, depth + 1);
            }
        }

        return next;
    }

    // entry where it authors a member, or an undefined element where every key is the entry's own.
    private static JsonElement Authoring(JsonElement entry)
    {
        foreach (JsonProperty member in entry.EnumerateObject())
        {
            if (!IsNamed(member, SceneDocumentKeys.Entry.Keys))
            {
                return entry;
            }
        }

        return default;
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
    private static Vector2? Pair(float[]? pair, string field, ReadOnlySpan<SceneDocumentEntry> earlier, int depth)
    {
        if (pair is null)
        {
            return null;
        }

        if (pair.Length != 2)
        {
            throw new SceneDocumentFormatException(
                $"{SceneDocument.PathAfter(earlier, depth)} has a {field} of {pair.Length} components. Write it as [x, y], or omit the field.");
        }

        return new Vector2(pair[0], pair[1]);
    }

    // Reads an entry's tint, returning null when the field is absent.
    private static ColorRgba? Color(string? hex, ReadOnlySpan<SceneDocumentEntry> earlier, int depth)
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
                $"{SceneDocument.PathAfter(earlier, depth)} has a {SceneDocumentKeys.Entry.Tint} of \"{hex}\", which is not a colour. Write it as \"#rrggbb\" or as \"#rrggbbaa\" with the alpha last, or omit the field.",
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
    [Description("The entity's name, which a scene finds it by. It is not blank and does not end in a number in parentheses, which the scene gives. Absent keeps the name the entity's class sets, a tile map's being its file's, or its type name.")]
    [SchemaLength(1)]
    public string? Name { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Type)]
    [Description("The type key of the entity class the entry places, \"tile-map\" for the engine's tile map.")]
    [Required]
    [SchemaLength(1)]
    public string? Type { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.X)]
    [Description("The entry's x position, from its parent's where it is nested. Absent is 0.")]
    [DefaultValue(0f)]
    public float? X { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Y)]
    [Description("The entry's y position, from its parent's where it is nested. Absent is 0.")]
    [DefaultValue(0f)]
    public float? Y { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Rotation)]
    [Description("The turn in degrees, clockwise on screen. Absent is 0.")]
    [DefaultValue(0f)]
    public float? Rotation { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.Scale)]
    [Description("The scale as [x, y], both finite and neither zero. A negative factor mirrors its axis. Absent keeps the scale the entity's class sets.")]
    [SchemaLength(2, 2)]
    [DeniedValues(0d)]
    public float[]? Scale { get; set; }

    // An authored 0 is an ordinary band and is written back. It stays distinct from an absent field.
    [JsonPropertyName(SceneDocumentKeys.Entry.ZIndex)]
    [Description("The entry's draw band, which a nested entry adds to its parent's unless zIndexIsAbsolute is true. Absent keeps the band the entity's class sets.")]
    public int? ZIndex { get; set; }

    [JsonPropertyName(SceneDocumentKeys.Entry.ZIndexIsAbsolute)]
    [Description("Whether the draw band is the entry's whole band, with no parent's added. Absent keeps the setting the entity's class makes.")]
    public bool? ZIndexIsAbsolute { get; set; }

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

    [JsonPropertyName(SceneDocumentKeys.Entry.Children)]
    [Description("The entries nested in this one, in document order. Each moves, draws and leaves the scene with it. Absent is none.")]
    public SceneEntryJson?[]? Children { get; set; }
}
