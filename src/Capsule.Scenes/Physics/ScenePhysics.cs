using System.Numerics;
using Capsule.Scenes;

namespace Capsule.Physics;

// A scene's collision world and the bookkeeping its colliders and bodies share: the colliders that
// report contacts, the layer unions a shove searches, and how deep any body has sunk.
internal sealed class ScenePhysics
{
    // How many contacts the shared gather holds before a reporter in a crowd first grows it.
    private const int StartingGather = 16;

    // How many bodies the shared shove gather holds, over every shove running at once, before a crowd
    // or a deep chain of shoves first grows it.
    private const int StartingShoved = 32;

    private readonly SettleList<Collider2D> _contactReporters = new();

    // How many bodies in this scene are moved by each collision layer, indexed by layer.
    private readonly int[] _movedByCounts = new int[CollisionWorld2D.MaxLayers];

    // How many bodies with their collider on one layer are moved by another, indexed by the moving
    // layer and then the body's. Null until a body is moved by a layer, as most scenes' never are.
    private int[]? _movedCounts;

    // One bit per layer holding the collider of a body the indexed layer moves.
    private readonly ulong[] _movedLayers = new ulong[CollisionWorld2D.MaxLayers];

    // Read through Scene.Collision once the scene starts. The preload sizes it before then.
    internal CollisionWorld2D World { get; } = new();

    // One bit per layer some body in this scene is moved by. A collider on none of them shoves nothing.
    internal ulong MovedByLayers { get; private set; }

    // One bit per layer holding the collider of a body that a collider on `layer` moves. A shove
    // searches only these layers. A crowd it cannot move costs a pusher nothing, bodies or not.
    internal ulong LayersMovedBy(int layer) => _movedLayers[layer];

    // Counts every change to which bodies a layer moves: a body joining or leaving, its collider changing
    // layer, its moved-by layers changing. A shove that sees it move gathers its bodies again.
    internal int BodyChanges { get; private set; }

    // The deepest any body in this scene has stood below the pose it sweeps. A pusher looks this far
    // below its path for the bodies whose swept pose it crosses.
    internal float DeepestSink { get; private set; }

    internal int ContactReporterCount => _contactReporters.Count;

    // Every reporter's settle gathers into this one buffer, sized for the most any has gathered at once.
    private Contact2D[] _gather = new Contact2D[StartingGather];

    // Every shove gathers the bodies near its pusher into this one buffer, from ShovedUsed on. A shove
    // raised inside another one gathers past the outer's entries and leaves them intact. The buffer is
    // kept at the most every running shove has held at once.
    private ColliderHandle[] _shoved = new ColliderHandle[StartingShoved];

    // Handles already judged by any running shove that had to re-gather mid-loop, scoped by JudgedUsed
    // for nested shoves. It is kept as large as the shove buffer. A shove that re-gathers judges at most
    // the bodies it ever gathered, which can outnumber either gather, and past that it grows here.
    private ColliderHandle[] _judged = new ColliderHandle[StartingShoved];

    // The bodies the running shoves have gathered, read by index from a shove's own start. A gather that
    // grows the buffer replaces it, and a shove reads it through here after each body it moves.
    internal ref ColliderHandle[] Shoved => ref _shoved;

    // How many entries of Shoved the running shoves hold. A shove gathers from here and restores it as
    // it ends.
    internal int ShovedUsed { get; set; }

    internal ref ColliderHandle[] Judged => ref _judged;

    internal int JudgedUsed { get; set; }

    // Raises every contact the step's final positions produce. A collider whose entity is held settles nothing.
    internal void SettleContacts()
    {
        _contactReporters.Begin();
        try
        {
            while (_contactReporters.TryNext(out Collider2D? collider))
            {
                if (!collider.Entity!.Held)
                {
                    collider.GatherContacts();
                }
            }
        }
        finally
        {
            _contactReporters.End();
        }

        // A handler may teleport a target. Every reporter has already seen it at the same position.
        _contactReporters.Begin();
        try
        {
            while (_contactReporters.TryNext(out Collider2D? collider))
            {
                collider.DispatchContacts();
            }
        }
        finally
        {
            _contactReporters.End();
        }
    }

    // Everything a reporter touches, good until the next gather. A gather that did not fit grows the
    // buffer and runs again, because a truncated one would silently drop a contact's enter and its
    // later exit.
    internal ReadOnlySpan<Contact2D> GatherContacts(ColliderHandle reporter)
    {
        int count = World.ContactsOf(reporter, _gather);
        if (count > _gather.Length)
        {
            Collider2D.Grow(ref _gather, count);
            count = World.ContactsOf(reporter, _gather);
        }

        return _gather.AsSpan(0, count);
    }

    internal void TrackContacts(Collider2D collider) => _contactReporters.Add(collider);

    internal void UntrackContacts(Collider2D collider) => _contactReporters.Remove(collider);

    internal void NoteSink(float sink) => DeepestSink = MathF.Max(DeepestSink, sink);

    // Adds or withdraws one body, its collider on bodyLayer's interned index, from the layers that
    // move it.
    internal void CountBody(CollisionFilter movedBy, int bodyLayer, int delta)
    {
        BodyChanges++;
        MovedByLayers = AdjustLayerUnion(_movedByCounts, movedBy.Bits, delta, MovedByLayers);

        if (movedBy.Bits == 0)
        {
            return;
        }

        _movedCounts ??= new int[CollisionWorld2D.MaxLayers * CollisionWorld2D.MaxLayers];
        ulong bodyBit = 1UL << bodyLayer;
        for (ulong bits = movedBy.Bits; bits != 0; bits &= bits - 1)
        {
            int layer = BitOperations.TrailingZeroCount(bits);
            int count = _movedCounts[(layer * CollisionWorld2D.MaxLayers) + bodyLayer] += delta;
            _movedLayers[layer] = count > 0 ? _movedLayers[layer] | bodyBit : _movedLayers[layer] & ~bodyBit;
        }
    }

    // A shove gathers and judges at most every collider the scene holds, unless shoves nest or a slot respawns mid-shove.
    internal void Reserve(int colliders, int grids, int reporters)
    {
        World.Reserve(colliders, grids, reporters);
        _contactReporters.Reserve(reporters);
        Collider2D.Grow(ref _shoved, colliders);
        Collider2D.Grow(ref _judged, colliders);
    }

    internal void ClearContactReporters() => _contactReporters.Clear();

    // Adds delta to the count of each layer in bits, and returns union with each of those layers' bits
    // set while its count is above zero.
    private static ulong AdjustLayerUnion(int[] counts, ulong bits, int delta, ulong union)
    {
        while (bits != 0)
        {
            int layer = BitOperations.TrailingZeroCount(bits);
            ulong bit = 1UL << layer;
            bits &= bits - 1;

            counts[layer] += delta;
            union = counts[layer] > 0 ? union | bit : union & ~bit;
        }

        return union;
    }
}
