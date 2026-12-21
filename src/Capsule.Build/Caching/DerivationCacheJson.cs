using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Build.Animations;
using Capsule.Build.Audio;
using Capsule.Build.Fonts;
using Capsule.Build.Shaders;
using Capsule.Build.Sheets;
using Capsule.Build.Strings;

namespace Capsule.Build.Caching;

/// <summary>The cache's file, <c>derivation-cache.json</c>, as one run writes it for the next.</summary>
internal sealed class DerivationCacheJson
{
    /// <summary>When the run started, on the output volume's clock, UTC.</summary>
    public DateTime Started { get; set; }

    /// <summary>Every file a derivation read, by its path relative to the project.</summary>
    public Dictionary<string, FileRecordJson> Files { get; set; } = [];

    /// <summary>Every derivation that succeeded, by its step and then its name.</summary>
    public Dictionary<string, Dictionary<string, DerivationJson>> Derivations { get; set; } = [];

    /// <summary>The state of the last run that completed with no defects and no warnings, or null.</summary>
    public CleanBuildJson? Clean { get; set; }
}

/// <summary>A clean run's fingerprint and the outputs it left on disk.</summary>
internal sealed class CleanBuildJson
{
    public string Stamp { get; set; } = string.Empty;

    public Dictionary<string, FileRecordJson> Outputs { get; set; } = [];
}

/// <summary>One successful derivation: what it was stamped from, what it shipped and the facts it handed on.</summary>
internal sealed class DerivationJson
{
    /// <summary>The SHA-256 over the step, the build of its tool, its settings, and the path and hash of each input and of each file in <see cref="Read"/>.</summary>
    public string Stamp { get; set; } = string.Empty;

    /// <summary>Every file it read beyond the inputs its description names, or null when it read none.</summary>
    public string[]? Read { get; set; }

    /// <summary>Every file it wrote, by its path below the root it writes under.</summary>
    public Dictionary<string, FileRecordJson> Outputs { get; set; } = [];

    /// <summary>What the step's later work reads in place of the source, or null when it reads nothing.</summary>
    public JsonElement? Facts { get; set; }
}

/// <summary>A file as a run found or wrote it. A cache entry's output records no hash, and an import's facts record each output's.</summary>
internal sealed class FileRecordJson
{
    public long Length { get; set; }

    /// <summary>Its last write time, UTC.</summary>
    public DateTime Written { get; set; }

    public string? Sha256 { get; set; }
}

/// <summary>The cache file, and every step's facts.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DerivationCacheJson))]
[JsonSerializable(typeof(AudioProbe.Measurement))]
[JsonSerializable(typeof(BmFontDescription))]
[JsonSerializable(typeof(Sheet))]
[JsonSerializable(typeof(Anim))]
[JsonSerializable(typeof(ShaderFacts))]
[JsonSerializable(typeof(StringDocument))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, FileRecordJson>))]
internal sealed partial class DerivationCacheJsonContext : JsonSerializerContext;
