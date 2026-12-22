using System.Numerics;
using System.Text.Json;

namespace Capsule.Scenes;

/// <summary>One entry in a scene document's ordered list: the entity class it places, where, and the members it authors.</summary>
/// <example>
/// A door at (96, 0) on band 3, which an entity reference names as <c>"north-door"</c>:
/// <code>
/// JsonElement members = JsonSerializer.SerializeToElement(new { destination = "scenes/hall" });
/// SceneDocumentEntry door = new("door", new EntitySpawn(new Vector2(96f, 0f)) { ZIndex = 3 }, members) { Id = "north-door" };
/// </code>
/// </example>
/// <param name="Type">The type key of the entity class the entry places, <c>tile-map</c> for the engine's map.</param>
/// <param name="Spawn">
/// Where and how the entry places its entity, which reaches the entity's constructor as authored. A
/// <c>default</c> spawn has a scale of zero, which the document refuses.
/// </param>
/// <param name="Members">
/// The entry's authorable member values as one JSON object, or null when it authors none. Each key sets the
/// entity class's authorable member of that name.
/// </param>
public readonly record struct SceneDocumentEntry(string Type, EntitySpawn Spawn, JsonElement? Members = null)
{
    // The form of an id, as the schema states it. IsId reads the same form.
    internal const string IdPattern = "^[a-z][a-z0-9]*(-[a-z0-9]+)*$";

    // The levels an entry's members may nest, themselves included. The entry is the document's third level.
    private const int Depth = SceneDocumentJson.MaxDepth - 2;

    // The members as one object, or as handed in with the refusal the document gives them.
    private readonly (AuthoredObject? Authored, JsonElement? Refused, string? Refusal) _members = Take(Members);

    // The members as one object, or null when the entry authors none or the document refuses them.
    internal AuthoredObject? Authored
    {
        get => _members.Authored;
        init => _members = (value, null, null);
    }

    // What the document says when it refuses the members, or null when it takes them.
    internal string? Refusal => _members.Refusal;

    /// <summary>The id an entity reference names this entry by, or null when nothing references it.</summary>
    /// <remarks>
    /// Unique in the document: lower-case ASCII letters and digits, starting with a letter, in words joined by single
    /// hyphens, as <c>north-door</c>.
    /// </remarks>
    public string? Id { get; init; }

    /// <summary>An entry placing its entity at the world origin, unturned and at scale one.</summary>
    public SceneDocumentEntry(string type, JsonElement? members = null)
        : this(type, new EntitySpawn(Vector2.Zero), members)
    {
    }

    /// <summary>The entry's authorable member values as one JSON object, or null when it authors none.</summary>
    /// <remarks>Each read builds a new object, which holds every key once.</remarks>
    public JsonElement? Members
    {
        get => Authored?.ToElement() ?? _members.Refused;
        init => _members = Take(value);
    }

    // Whether id is lower-case ASCII words and digits joined by single hyphens, from a letter on.
    internal static bool IsId(string id)
    {
        if (id.Length == 0 || !char.IsAsciiLetterLower(id[0]))
        {
            return false;
        }

        for (int i = 1; i < id.Length; i++)
        {
            bool joins = id[i] == '-' && id[i - 1] != '-' && i < id.Length - 1;
            if (!joins && !char.IsAsciiLetterLower(id[i]) && !char.IsAsciiDigit(id[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static (AuthoredObject?, JsonElement?, string?) Take(JsonElement? members)
    {
        if (members is not { } handed)
        {
            return (null, null, null);
        }

        (AuthoredObject? authored, string? refusal) = AuthoredObject.From(handed, Depth);

        return (authored, refusal is null ? null : handed, refusal);
    }
}
