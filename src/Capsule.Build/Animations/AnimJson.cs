using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Build.Schemas;

namespace Capsule.Build.Animations;

// The document as the JSON spells it. Every member is optional here. A missing one is then refused by name instead of as
// a parse failure, and a member the format does not declare fails the library. A value at the top level is the rest
// pose, and the same member inside a clip holds that property's keys.
[Description("An animation library: the parts beneath an entity it keys, their rest pose, its channels and events, and its clips, each keying them at ticks.")]
internal sealed class AnimJson
{
    /// <summary>What a refusal calls a library's members.</summary>
    internal const string Members = "member";

    /// <summary>Every member a library and its parts may hold, as a refusal lists them.</summary>
    internal const string Shape = "A library holds \"formatVersion\" and \"clips\", and may hold \"sheet\", \"self\", \"parts\", \"channels\", \"events\" and \"source\". "
        + "\"self\" may hold \"sheet\", \"ease\", \"tint\", \"visible\", \"zIndex\", \"sprite\", \"flipX\" and \"flipY\", and a part \"name\" and those, and \"position\", \"rotation\" and \"scale\". "
        + "A channel holds \"name\" and may hold \"value\" and \"ease\", and an event holds \"name\". "
        + "A clip holds \"name\" and \"duration\", and may hold \"loop\", \"self\", \"parts\", \"channels\" and \"events\". In a clip, each property of \"self\" or a part, and a channel's \"value\", is a list of keys, and an event holds \"at\" and \"name\". "
        + "A key holds \"at\" and \"value\", a sprite key \"at\" and \"frame\" or \"clip\", and a key of a position, rotation, scale, tint or channel may hold \"ease\": \"linear\", \"step\" or a curve such as \"inOutSine\". "
        + "\"source\" holds \"tool\", \"path\" and \"hash\".";

    /// <summary>The document format version this build reads.</summary>
    internal const int SupportedFormat = 1;

    /// <summary>The fewest items a list the format requires to be non-empty holds.</summary>
    internal const int NonEmpty = 1;

    /// <summary>The fewest ticks a clip lasts.</summary>
    internal const int LeastDuration = 1;

    /// <summary>The first tick of a clip, where a key or an event is earliest.</summary>
    internal const int FirstTick = 0;

    /// <summary>The components of a position or a scale, written [x, y].</summary>
    internal const int PointLength = 2;

    // Read and ignored.
    [JsonPropertyName(SchemaKeyConverter.Key)]
    [JsonConverter(typeof(SchemaKeyConverter))]
    public string? Schema { get; set; }

    [Description("The document format's version, which must be one this build supports.")]
    [Required]
    [AllowedValues(SupportedFormat)]
    public int? FormatVersion { get; set; }

    [Description("The path under Assets/ of the sheet whose frames and clips sprite keys name, extension included, as \"Sprites/door.sheet.json\". \"self\" or a part may name its own.")]
    public string? Sheet { get; set; }

    [Description("The animator's own entity: its rest pose, and the sheet and ease its keys default to. Its transform is the game's, and never keyed.")]
    public SelfJson? Self { get; set; }

    [Description("The entities beneath the animator's own, each bound by the name its code gives it: their rest pose, and the sheet and ease their keys default to.")]
    public List<PartJson>? Parts { get; set; }

    [Description("Named numbers the clips key, which game code binds a setter to.")]
    public List<ChannelJson>? Channels { get; set; }

    [Description("The events clips raise at ticks. Absent or empty generates no Events class.")]
    public List<EventJson>? Events { get; set; }

    [Description("The animations an animator plays, at least one.")]
    [Required]
    [SchemaLength(NonEmpty)]
    public List<ClipJson>? Clips { get; set; }

    [Description("What a derived library came from. Nothing reads it.")]
    public AnimSourceJson? Source { get; set; }
}

[Description("A target the library keys, with the pose it rests in.")]
internal class SelfJson
{
    [Description("The path under Assets/ of the sheet this target's sprite keys name, extension included, in place of the library's.")]
    public string? Sheet { get; set; }

    [Description("How this target's keys move toward the next unless a key says otherwise. Position, rotation, scale and tint follow it, and every other property steps.")]
    public KeyEase? Ease { get; set; }

    [Description("The tint at rest, \"#rrggbb\" or \"#rrggbbaa\". Absent rests on what the code built, wherever a clip keys it, as does every rest value.")]
    public string? Tint { get; set; }

    [Description("Whether the target draws at rest.")]
    public bool? Visible { get; set; }

    [Description("The target's z-index at rest.")]
    public int? ZIndex { get; set; }

    [Description("The sprite the target's one sprite animator shows at rest: a frame, or a clip it plays on its own clock.")]
    public SpriteJson? Sprite { get; set; }

    [Description("Whether the target's one sprite renderer mirrors left to right at rest.")]
    public bool? FlipX { get; set; }

    [Description("Whether the target's one sprite renderer mirrors top to bottom at rest.")]
    public bool? FlipY { get; set; }
}

[Description("A part: an entity beneath the animator's own, bound by the name its code gives it.")]
internal sealed class PartJson : SelfJson
{
    [Description("The name the part's code gives its entity, which is unique beneath the animator's.")]
    [Required]
    [RegularExpression(FormatSchemas.NamePattern)]
    public string? Name { get; set; }

    [Description("The part's position at rest, [x, y] from its parent.")]
    public float[]? Position { get; set; }

    [Description("The part's rotation at rest, in degrees.")]
    public float? Rotation { get; set; }

    [Description("The part's scale at rest, [x, y].")]
    public float[]? Scale { get; set; }
}

[Description("A sprite: a frame of the sheet, or a clip of it.")]
internal sealed class SpriteJson
{
    [Description("The frame's name in the sheet.")]
    public string? Frame { get; set; }

    [Description("The clip's name in the sheet.")]
    public string? Clip { get; set; }
}

[Description("A named number the clips key.")]
internal sealed class ChannelJson
{
    [Description("The channel's name, which game code binds by.")]
    [Required]
    [RegularExpression(FormatSchemas.NamePattern)]
    public string? Name { get; set; }

    [Description("The channel's value at rest.")]
    [DefaultValue(0)]
    public float? Value { get; set; }

    [Description("How the channel's keys move toward the next unless a key says otherwise.")]
    public KeyEase? Ease { get; set; }
}

[Description("An event the clips raise.")]
internal sealed class EventJson
{
    [Description("The event's name, which game code reads it by.")]
    [Required]
    [RegularExpression(FormatSchemas.NamePattern)]
    public string? Name { get; set; }
}

[Description("One animation: keys at ticks on the library's targets and channels, and events at ticks.")]
internal sealed class ClipJson
{
    [Description("The clip's name, which game code plays it by.")]
    [Required]
    [RegularExpression(FormatSchemas.NamePattern)]
    public string? Name { get; set; }

    [Description("The ticks one pass lasts. A clip that doesn't loop finishes on the step it shows this tick, and its keys may sit on it. A looping clip's keys sit before it.")]
    [Required]
    [Range(AnimJson.LeastDuration, int.MaxValue)]
    public int? Duration { get; set; }

    [Description("Whether the clip wraps to its first tick, moving from its last key toward its first. Absent plays the clip once.")]
    [DefaultValue(false)]
    public bool? Loop { get; set; }

    [Description("The keys on the animator's own entity.")]
    public ClipSelfJson? Self { get; set; }

    [Description("The keys on each part, a part at most once.")]
    public List<ClipPartJson>? Parts { get; set; }

    [Description("The keys on each channel, a channel at most once.")]
    public List<ClipChannelJson>? Channels { get; set; }

    [Description("The events the clip raises, each at a tick.")]
    public List<ClipEventJson>? Events { get; set; }
}

[Description("A target's keys in a clip, each property's in ascending ticks.")]
internal class ClipSelfJson
{
    [Description("The tint's keys, each \"#rrggbb\" or \"#rrggbbaa\".")]
    public List<KeyJson<string>>? Tint { get; set; }

    [Description("The visibility's keys.")]
    public List<StepKeyJson<bool?>>? Visible { get; set; }

    [Description("The z-index's keys.")]
    public List<StepKeyJson<int?>>? ZIndex { get; set; }

    [Description("The sprite's keys. A frame shows from its key, and a clip plays from its first frame at its key, on this clip's timeline.")]
    public List<SpriteKeyJson>? Sprite { get; set; }

    [Description("The left-to-right mirroring's keys.")]
    public List<StepKeyJson<bool?>>? FlipX { get; set; }

    [Description("The top-to-bottom mirroring's keys.")]
    public List<StepKeyJson<bool?>>? FlipY { get; set; }
}

[Description("A part's keys in a clip.")]
internal sealed class ClipPartJson : ClipSelfJson
{
    [Description("The part's name, as the library declares it.")]
    [Required]
    public string? Name { get; set; }

    [Description("The position's keys, each [x, y] from the part's parent.")]
    public List<KeyJson<float[]>>? Position { get; set; }

    [Description("The rotation's keys, in degrees.")]
    public List<KeyJson<float?>>? Rotation { get; set; }

    [Description("The scale's keys, each [x, y].")]
    public List<KeyJson<float[]>>? Scale { get; set; }
}

[Description("A channel's keys in a clip.")]
internal sealed class ClipChannelJson
{
    [Description("The channel's name, as the library declares it.")]
    [Required]
    public string? Name { get; set; }

    [Description("The channel's keys, in ascending ticks.")]
    [Required]
    public List<KeyJson<float?>>? Value { get; set; }
}

[Description("An event a clip raises at a tick.")]
internal sealed class ClipEventJson
{
    [Description("The tick it is raised on, counted from the clip's first.")]
    [Required]
    [Range(AnimJson.FirstTick, int.MaxValue)]
    public int? At { get; set; }

    [Description("The event's name, as the library declares it.")]
    [Required]
    public string? Name { get; set; }
}

[Description("A key: a property's value from a tick.")]
internal abstract class KeyBaseJson
{
    [Description("The tick the key sits on, counted from the clip's first.")]
    [Required]
    [Range(AnimJson.FirstTick, int.MaxValue)]
    public int? At { get; set; }

    // The ease the key names, or null for its target's.
    internal virtual KeyEase? Named => null;
}

[Description("A value a property holds from a tick until the next key.")]
internal class StepKeyJson<T> : KeyBaseJson
{
    [Description("The value, written as the property's rest value is.")]
    [Required]
    public T? Value { get; set; }
}

[Description("A value a property reaches at a tick, and moves on from toward the next key.")]
internal sealed class KeyJson<T> : StepKeyJson<T>
{
    [Description("How the value moves from this key toward the next. Absent follows the target's or channel's ease, and \"linear\" without one.")]
    public KeyEase? Ease { get; set; }

    internal override KeyEase? Named => Ease;
}

[Description("A sprite shown from a tick until the next key.")]
internal sealed class SpriteKeyJson : KeyBaseJson
{
    [Description("The frame shown, by its name in the sheet.")]
    public string? Frame { get; set; }

    [Description("The clip played from its first frame at the key, by its name in the sheet.")]
    public string? Clip { get; set; }
}

[Description("What a derived library came from.")]
internal sealed class AnimSourceJson
{
    [Description("The tool that derived the library.")]
    public string? Tool { get; set; }

    [Description("The source's path.")]
    public string? Path { get; set; }

    [Description("The source's hash.")]
    public string? Hash { get; set; }
}

/// <summary>How a key moves toward the next: held, which is <c>"step"</c>, or along an <see cref="Capsule.Animation.Ease"/> spelled in camel case.</summary>
/// <param name="Mode">The key mode the runtime reads: <see cref="AnimationTrack.Step"/>, or 1 + the ease.</param>
[JsonConverter(typeof(KeyEaseConverter))]
internal readonly record struct KeyEase(byte Mode)
{
    /// <summary>Each mode's spelling, by mode.</summary>
    internal static readonly string[] Spellings =
        ["step", .. Enum.GetValues<Ease>().Select(static ease => char.ToLowerInvariant(ease.ToString()[0]) + ease.ToString()[1..])];

    /// <summary>The mode of a key that blends linearly.</summary>
    internal static readonly KeyEase Linear = new(1 + (byte)Ease.Linear);
}

// Read only in exactly a spelling Spellings holds.
internal sealed class KeyEaseConverter : JsonConverter<KeyEase>
{
    public override KeyEase Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        int mode = reader.TokenType == JsonTokenType.String ? Array.IndexOf(KeyEase.Spellings, reader.GetString()) : -1;

        return mode >= 0 ? new KeyEase((byte)mode) : throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, KeyEase value, JsonSerializerOptions options) =>
        writer.WriteStringValue(KeyEase.Spellings[value.Mode]);
}

// Reflection-based serialization is off solution-wide. A member the format does not declare fails the library.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(AnimJson))]
internal sealed partial class AnimJsonContext : JsonSerializerContext;
