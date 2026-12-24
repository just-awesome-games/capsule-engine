using System.Numerics;
using Capsule.Rendering;

namespace Capsule.Scenes;

/// <summary>Where and how an entity is placed, as its constructor receives it.</summary>
/// <remarks>
/// A document placement arrives as a spawn, and code builds one to place the same entity through the
/// same constructor. The <see cref="Entity(EntitySpawn)"/> constructor applies it.
/// </remarks>
/// <example>
/// <code>
/// scene.Add(new Sign(new EntitySpawn(position) { Rotation = MathF.PI / 2f }));
/// scene.Add(new Lift(new EntitySpawn(position)) { Rise = 96f });
/// </code>
/// </example>
/// <param name="Position">
/// The raw placed coordinate, which the entity's constructor translates to its own anchor. It is from the parent's
/// for an entity placed under one.
/// </param>
public readonly record struct EntitySpawn(Vector2 Position)
{
    /// <summary>
    /// The turn in radians, clockwise on screen, defaulting to 0. It becomes <see cref="Entity.Rotation"/>.
    /// </summary>
    public float Rotation { get; init; }

    /// <summary>The <see cref="Entity.Scale"/>, or null to keep the entity's own. A negative factor mirrors its axis.</summary>
    public Vector2? Scale { get; init; }

    /// <summary>The <see cref="Entity.Name"/>, or null to keep the entity's own.</summary>
    public string? Name { get; init; }

    /// <summary>The draw band, or null to keep the entity's own.</summary>
    public int? ZIndex { get; init; }

    /// <summary>The <see cref="Entity.ZIndexIsAbsolute"/> setting, or null to keep the entity's own.</summary>
    public bool? ZIndexIsAbsolute { get; init; }

    /// <summary>The scroll factor, or null to keep the entity's own.</summary>
    public Vector2? ScrollFactor { get; init; }

    /// <summary>The <see cref="Entity.ScrollOffset"/>, or null to keep the entity's own.</summary>
    public Vector2? ScrollOffset { get; init; }

    /// <summary>Whether the entity draws, its <see cref="Entity.Visible"/>, or null to keep the entity's own.</summary>
    public bool? Visible { get; init; }

    /// <summary>The <see cref="Entity.Tint"/>, or null to keep the entity's own.</summary>
    public ColorRgba? Tint { get; init; }

    /// <summary>The <see cref="Entity.Unlit"/> setting, or null to keep the entity's own.</summary>
    public bool? Unlit { get; init; }

    // A placement's type key, authored member values and its class's generated applier. A spawn built in
    // code carries none of them, and the members stay out of the record's printed form.
    internal string? Type { get; init; }

    internal AuthoredMembers Members { get; init; }

    internal EntityApplier? Apply { get; init; }
}
