using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Scenes;

namespace Capsule.Physics;

// Riding and pushing. A collider carries the bodies that ride it and shoves the bodies its move drives
// into.
public abstract partial class Collider2D
{
    // A collider no body is moved by only follows its entity. One that is carries its riders by the
    // same translation and then shoves the bodies it moved into. A teleport is no motion. It lets the
    // riders go and shoves nothing.
    internal override void OnEntityMoved(bool teleport)
    {
        FollowScale();

        if (_world is not { } world)
        {
            return;
        }

        Vector2 position = Entity!.WorldPosition;
        if (Development.IsSupported && !teleport && !_warnedLateMove
            && _scene!.ContactPhase != ContactPhase.Unsettled && position != world.PositionOf(_handle))
        {
            _warnedLateMove = true;
            string phase = _scene.ContactPhase == ContactPhase.Dispatching ? "contact dispatch" : "the late step";
            Log.Warning(
                $"A {GetType().Name} on a {Entity.GetType().Name} moved during {phase}. Contacts see the move next step. "
                + "Move in OnStep or use Teleport for an intentional jump");
        }

        if (teleport)
        {
            bool left = position != world.PositionOf(_handle);
            world.SetPosition(_handle, position);
            if (left)
            {
                ReleaseRiders();
            }

            return;
        }

        bool moves = _riders.Count > 0 || _scene!.Physics.LayersMovedBy(_layerIndex) != 0;

        // A move made from inside this collider's own carry, by a push's handler, only follows the
        // entity. Carrying again would reuse the buffer the outer carry is reading.
        if (!moves || _pushing)
        {
            world.SetPosition(_handle, position);
            return;
        }

        Vector2 from = world.PositionOf(_handle);
        Vector2 motion = position - from;
        world.SetPosition(_handle, position);
        if (motion == Vector2.Zero)
        {
            return;
        }

        int unregisters = Unregisters;
        _pushing = true;
        try
        {
            CarryRiders(motion);

            // A handler raised during the carry may have taken this collider out of the world.
            if (Unregisters == unregisters)
            {
                ShoveBodies(world, from, motion);
            }
        }
        finally
        {
            _pushing = false;
            _riders.Compact();
        }
    }

    internal void AddRider(KinematicBody2D body) => _riders.Add(body);

    internal void RemoveRider(KinematicBody2D body) => _riders.Remove(body, _pushing);

    // The rider slots in use, and the rider in one, or null where one left during a carry.
    internal int RiderSlots => _riders.Count;

    internal KinematicBody2D? RiderAt(int slot) => _riders[slot];

    // A carried rider's colliders move in turn, which carries whatever rides them. The count is read
    // once. A body that lands here mid-carry waits for the next move.
    private void CarryRiders(Vector2 motion)
    {
        int unregisters = Unregisters;
        int count = _riders.Count;
        for (int index = 0; index < count && Unregisters == unregisters; index++)
        {
            if (_riders[index] is not { } rider || !rider.IsMovedBy(_layerIndex) || MovesWith(rider.Entity))
            {
                continue;
            }

            rider.Carry(this, motion);
        }
    }

    // Shoves each body this collider's move drove into by the travel left after meeting it, in slot
    // order. A rider whose carry took the whole motion is passed by, and one a carry could not clear is
    // checked. The move is swept from where the collider was. A body thinner than the move is still met.
    private void ShoveBodies(CollisionWorld2D world, Vector2 from, Vector2 motion)
    {
        ScenePhysics physics = _scene!.Physics;
        ulong layers = physics.LayersMovedBy(_layerIndex);
        if (layers == 0)
        {
            return;
        }

        // A body resting on its center stands below the pose it sweeps. The reach extends down to it.
        Aabb2D path = _local.Translated(from).Bounds.Union(world.WorldShapeOf(_handle).Bounds)
            .Expanded(CollisionTolerance.ContactSkin);
        Aabb2D reach = new(path.Min, path.Max + new Vector2(0f, physics.DeepestSink));

        // The shove moves the bodies there as it begins, each checked again when its turn comes. One a
        // handler adds arrives after the pusher has moved, and was never in its path. The bodies gathered sit
        // in the scene's shared buffer from start on. A shove a handler raises gathers past them, and each
        // shove gives its entries back as it ends.
        int start = physics.ShovedUsed;
        int unregisters = Unregisters;
        try
        {
            int count = GatherNear(world, physics, start, reach, layers);

            for (int index = 0; index < count && Unregisters == unregisters; index++)
            {
                ColliderHandle near = physics.Shoved[start + index];
                if (!world.Contains(near)
                    || world.UserDataOf(near) is not Collider2D { Body: { } body }
                    || !body.IsMovedBy(_layerIndex)
                    || MovesWith(body.Entity)
                    || body.CarriedWholeBy(this)
                    || !world.SweepPair(
                        _handle,
                        from,
                        motion,
                        near,
                        body.SweptOffset(),
                        out float fraction,
                        out Vector2 normal,
                        out Vector2 point))
                {
                    continue;
                }

                // The sweep reports the body's normal. The pusher's surface faces the other way.
                body.Shove(this, motion * (1f - fraction), -normal, point);
            }
        }
        finally
        {
            physics.ShovedUsed = start;
        }
    }

    // Fills the scene's shove buffer from `start` with the colliders on `layers` whose boxes meet
    // `reach`, in slot order, claims those entries and returns how many there are.
    private int GatherNear(CollisionWorld2D world, ScenePhysics physics, int start, in Aabb2D reach, ulong layers)
    {
        ref ColliderHandle[] near = ref physics.Shoved;
        int count = world.CollidersNear(reach, layers, _handle, near.AsSpan(start));
        if (start + count > near.Length)
        {
            Grow(ref near, start + count);
            count = world.CollidersNear(reach, layers, _handle, near.AsSpan(start));
        }

        physics.ShovedUsed = start + count;
        return count;
    }

    // Whether an entity is this collider's own or one of its ancestors, which move with it already.
    internal bool MovesWith(Entity? other)
    {
        for (Entity? entity = Entity; entity is not null; entity = entity.Parent)
        {
            if (ReferenceEquals(entity, other))
            {
                return true;
            }
        }

        return false;
    }

    // Lets go of every rider as this collider teleports or leaves the world.
    private void ReleaseRiders()
    {
        for (int index = 0; index < _riders.Count; index++)
        {
            _riders.Take(index)?.ForgetFloor(this);
        }

        _riders.Clear();
    }
}
