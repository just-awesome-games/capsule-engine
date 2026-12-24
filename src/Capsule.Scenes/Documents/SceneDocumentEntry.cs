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
/// A lamp that rides a lift, 16 units right of it:
/// <code>
/// SceneDocumentEntry lamp = new("lamp", new EntitySpawn(new Vector2(16f, 0f)));
/// SceneDocumentEntry lift = new("lift", new EntitySpawn(new Vector2(432f, 170f))) { Children = [lamp] };
/// </code>
/// </example>
/// <param name="Type">The type key of the entity class the entry places, <c>tile-map</c> for the engine's map or <c>entity</c> for a plain entity.</param>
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

    // The object that authors the entry's members, which holds its reserved keys too where it was parsed, or an undefined
    // element for none.
    internal JsonElement Authored { get; init; } = SceneDocumentJson.Taken(Members, SceneDocumentKeys.Entry.Keys, "entry");

    /// <summary>The id an entity reference names this entry by, or null when nothing references it.</summary>
    /// <remarks>
    /// Unique in the document: lower-case ASCII letters and digits, starting with a letter, in words joined by single
    /// hyphens, as <c>north-door</c>.
    /// </remarks>
    public string? Id { get; init; }

    /// <summary>
    /// The entries whose entities take this one's as their <see cref="Entity.Parent"/>, in order, or null for none.
    /// Their spawns are in its space.
    /// </summary>
    public IReadOnlyList<SceneDocumentEntry>? Children { get; init; }

    // How many entries this one is nested in. A document lists each entry right ahead of the ones under it, and its
    // entries carry a depth in place of children.
    internal int Depth { get; init; }

    /// <summary>An entry placing its entity at the world origin, unturned and at scale one.</summary>
    public SceneDocumentEntry(string type, JsonElement? members = null)
        : this(type, new EntitySpawn(Vector2.Zero), members)
    {
    }

    /// <summary>The entry's authorable member values as one JSON object, or null when it authors none.</summary>
    /// <remarks>Each read builds a new object, which holds every key once.</remarks>
    public JsonElement? Members
    {
        get => SceneDocumentJson.MembersOf(Authored, SceneDocumentKeys.Entry.Keys);
        init => Authored = SceneDocumentJson.Taken(value, SceneDocumentKeys.Entry.Keys, "entry");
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
}
