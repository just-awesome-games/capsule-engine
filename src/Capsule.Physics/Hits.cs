using System.Numerics;

namespace Capsule.Physics;

/// <summary>Where a ray first met something.</summary>
/// <param name="Target">What it met.</param>
/// <param name="Point">The world-space point of first contact.</param>
/// <param name="Normal">
/// The unit surface normal at that point, pointing back along the ray. For a ray that started inside what
/// it met, the outward normal of the nearest side, taken from the bounds of a round or polygon collider.
/// </param>
/// <param name="Distance">World units from the ray's origin to <paramref name="Point"/>.</param>
public readonly record struct RayHit2D(CollisionTarget Target, Vector2 Point, Vector2 Normal, float Distance);

/// <summary>Where a swept shape first met something.</summary>
/// <param name="Target">What it met.</param>
/// <param name="Point">The world-space point of first contact.</param>
/// <param name="Normal">
/// The unit surface normal at that point, pointing back against the sweep. For a shape that started
/// inside what it met, the shortest way out.
/// </param>
/// <param name="Fraction">
/// How far along the translation the sweep reached, in [0, 1]. Zero means the shape was already
/// touching or inside what it met before it moved.
/// </param>
public readonly record struct ShapeCastHit2D(CollisionTarget Target, Vector2 Point, Vector2 Normal, float Fraction);

/// <summary>Something a collider is touching.</summary>
/// <param name="Target">What is being touched.</param>
/// <param name="Point">A world-space point on the touched surface.</param>
/// <param name="Normal">The unit surface normal at the contact, pointing from the target towards the collider.</param>
/// <param name="Depth">
/// How far the two shapes overlap along <paramref name="Normal"/>. Moving the collider by
/// <c>Normal * Depth</c> leaves the pair touching. Zero when they merely touch, and on every contact a
/// sweep reports.
/// </param>
public readonly record struct Contact2D(CollisionTarget Target, Vector2 Point, Vector2 Normal, float Depth);
