using System.Text.Json;
using System.Text.Json.Serialization;

namespace Capsule.Scenes;

// Reflection-based serialization is off solution-wide. This generated context reads a scene document and gives
// the schema its shape. The document and each entry skip undeclared keys here, and the generated applier
// refuses any that no authorable member takes.
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SceneDocumentJson))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
internal sealed partial class SceneDocumentJsonContext : JsonSerializerContext;
