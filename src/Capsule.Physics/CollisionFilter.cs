namespace Capsule.Physics;

// The layers a CollisionMask names, as one bit per layer index of the world that resolved it. The
// broadphase walks the tree of each layer the bits name.
internal readonly record struct CollisionFilter(ulong Bits)
{
    internal static CollisionFilter None => default;

    // Every layer, including those interned later.
    internal static CollisionFilter Everything => new(ulong.MaxValue);

    internal bool IsEmpty => Bits == 0;

    internal static CollisionFilter Of(CollisionLayer layer) => new(1UL << layer.Index);

    internal bool Admits(CollisionLayer layer) => (Bits & (1UL << layer.Index)) != 0;

    public static CollisionFilter operator |(CollisionFilter left, CollisionFilter right) => new(left.Bits | right.Bits);

    public static CollisionFilter operator &(CollisionFilter left, CollisionFilter right) => new(left.Bits & right.Bits);
}
