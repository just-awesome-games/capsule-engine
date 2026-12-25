using System.Numerics;
using Capsule.Scenes;
using Capsule.Tiles;

namespace Capsule.Physics;

// Riding, carrying, shoving and crushing. A body rides the floor its last move stopped on and is moved
// by the colliders on its MovedBy layers.
public sealed partial class KinematicBody2D
{
    // Sweeps a riding body along its floor's motion with its own blocking filter. A body writing its
    // own position is never moved again. A rider is in a scene with its collider registered, because
    // every path that breaks either ends the ride first.
    internal void Carry(Collider2D floor, Vector2 motion)
    {
        _carriedWhole = false;
        if (_moving)
        {
            return;
        }

        RecordCarry(motion);

        CollisionWorld2D world = _collider.World!;
        Entity entity = Entity!;
        Shape2D shape = world.ShapeOf(_collider.Handle);
        Vector2 from = Swept(entity);

        // The floor has already moved and may lie across the path of a body that moves with it. Only a body the rest of
        // the world stops can meet it, as it slides along what stopped it.
        MoveResult2D result = world.MovePast(shape, from, motion, Filter, _collider.Handle, floor.Handle);
        if (result.Blocked)
        {
            result = world.Move(shape, from, motion, Filter, default, _collider.Handle);
        }

        Displace(entity, result.Translation);
        _carriedWhole = result.Translation == motion;
    }

    // Whether this body rides `floor` and its carry took the floor's whole motion. The floor's path then
    // cannot reach the body.
    internal bool CarriedWholeBy(Collider2D floor) => _carriedWhole && IsRiding(floor);

    internal bool IsRiding(Collider2D floor) => ReferenceEquals(_floor, floor);

    // A surface with a velocity is a floor that moves zero, and the body riding it carries itself by one step
    // of that velocity. A held floor still carries a body that steps, and a held body is never carried. A cell
    // that holds another tile, or whose map has left the world since, ends the ride. A floor that is the body's
    // own entity or an ancestor's moves with it already.
    internal override void OnEngineStep(in StepContext context)
    {
        Vector2 velocity;
        if (_floorCell is { } cell)
        {
            if (!ReferenceEquals(cell.Map.AttachedCollider?.Grid, _floorGrid) || !ReferenceEquals(cell.Type, _floorTile))
            {
                Unride();
                return;
            }

            velocity = cell.Map.SurfaceVelocityAt(cell.X, cell.Y);
        }
        else if (_floor is { } floor && !floor.MovesWith(Entity))
        {
            velocity = floor.SurfaceVelocity;
        }
        else
        {
            return;
        }

        if (velocity != Vector2.Zero)
        {
            CarryOnSurface(velocity * context.DeltaSeconds);
        }
    }

    // Carries the body by its floor's surface motion, swept as its own move is, and finds its floor again.
    private void CarryOnSurface(Vector2 motion)
    {
        RecordCarry(motion);
        CollisionWorld2D world = _collider.World!;
        Entity entity = Entity!;
        int unregisters = _collider.Unregisters;
        MoveResult2D result = Travel(world, entity, motion, Filter, false, out _);
        Displace(entity, result.Translation);

        // A push this carry raised may have taken the body's collider out of the world, which ended its ride.
        if (_collider.Unregisters == unregisters)
        {
            Refind(world, entity);
        }
    }

    // Adds a carry to the step's sum. A new step keeps the last sum as the prior one when the two steps are
    // consecutive.
    private void RecordCarry(Vector2 motion)
    {
        int step = _scene!.StepsBegun;
        if (step != _carriedStep)
        {
            _priorMotion = step == unchecked(_carriedStep + 1) ? _carriedMotion : Vector2.Zero;
            _carriedStep = step;
            _carriedMotion = Vector2.Zero;
        }

        _carriedMotion += motion;
    }

    // Finds the floor under the body after a carry, by a probe down the contact skin, and rides it when it
    // carries. The floor's normal steers the next walk. A body standing on no carrying floor leaves its ride.
    private void Refind(CollisionWorld2D world, Entity entity)
    {
        int written = ProbeFloor(world, entity, out int found);
        if (found > _found.Length)
        {
            Collider2D.Grow(ref _found, found);
            Collider2D.Grow(ref _stopped, found);
            written = ProbeFloor(world, entity, out _);
        }

        bool floored = false;
        for (int index = 0; index < written; index++)
        {
            if (!_stopped[index] || !IsFloor(_found[index].Normal))
            {
                continue;
            }

            if (!floored)
            {
                floored = true;
                _walkNormal = _found[index].Normal;
            }

            ColliderContact2D contact = ColliderContact2D.Of(world, _found[index]);
            if (MovedByFilter.Admits(contact.Layer) && Carries(contact))
            {
                Ride(contact.OtherCollider, contact.Tile);
                return;
            }
        }

        Unride();
    }

    // Probes down the contact skin into _found and returns how many contacts it wrote, with how many it met
    // in all. The written ones are the first it met when the two differ.
    private int ProbeFloor(CollisionWorld2D world, Entity entity, out int found)
    {
        MoveSweep probe = new(world, world.ShapeOf(_collider.Handle), Swept(entity), Filter, _collider.Handle, false, _found, _stopped);
        probe.Pass(-Up * CollisionTolerance.ContactSkin);
        found = probe.Found;

        return probe.Written;
    }

    // Shoves the body by what is left of the pusher's move after meeting it, or leaves a rider where
    // its carry put it. A shove that falls short by more than the mover's slop raises Crushed with the
    // pusher's surface where the two met, and the shortfall along its normal as the depth. One that moves the
    // body clear raises Shoved, and one that moves it nowhere, short by no more than the slop, raises neither.
    // A collider moved to another entity still names this body, which then has nothing to shove.
    internal void Shove(Collider2D pusher, Vector2 remainder, Vector2 normal, Vector2 point)
    {
        if (_moving || Entity is not { } entity || !ReferenceEquals(_collider.Entity, entity))
        {
            return;
        }

        Vector2 applied = Vector2.Zero;
        if (!ReferenceEquals(_floor, pusher))
        {
            CollisionWorld2D sweeping = _collider.World!;
            MoveResult2D result = sweeping.MovePast(
                sweeping.ShapeOf(_collider.Handle),
                Swept(entity),
                remainder,
                Filter,
                _collider.Handle,
                pusher.Handle);

            applied = result.Translation;
        }

        float shortfall = Vector2.Dot(remainder - applied, normal);
        bool crushed = shortfall > CollisionTolerance.LinearSlop;
        if (!crushed && applied == Vector2.Zero)
        {
            return;
        }

        // Described before the body moves. Its own colliders may push others then, whose handlers may take the pusher
        // out of the world.
        CollisionWorld2D world = pusher.World!;
        ColliderContact2D contact = ColliderContact2D.Of(world, new Contact2D(
            CollisionTarget.ForCollider(pusher.Handle, world.LayerOf(pusher.Handle)),
            point,
            normal,
            crushed ? shortfall : 0f));

        Displace(entity, applied);
        (crushed ? Crushed : Shoved)?.Invoke(contact);
    }

    // How far the pose this body sweeps stands from its registered collider. A pusher meets that pose.
    internal Vector2 SweptOffset() =>
        _sink != 0f && Entity is { } entity ? Swept(entity) - entity.WorldPosition : Vector2.Zero;

    // Called by a collider this body rides as it teleports or leaves the world. The collider has already let go.
    internal void ForgetFloor(Collider2D floor)
    {
        if (ReferenceEquals(_floor, floor))
        {
            _floor = null;
            FollowSteps();
        }
    }

    // Replaces the effective moved-by layers, keeping the scene's union current. A changed set drops
    // the riding link, which the next Move finds again.
    private void SetMovedBy(CollisionFilter effective)
    {
        if (effective == MovedByFilter)
        {
            return;
        }

        _scene!.Physics.CountBody(MovedByFilter, _layerIndex, -1);
        MovedByFilter = effective;
        _scene.Physics.CountBody(effective, _layerIndex, 1);
        Unride();
    }

    private void Ride(Collider2D? floor, TileContact2D? cell)
    {
        if (!ReferenceEquals(_floor, floor))
        {
            _carriedMotion = Vector2.Zero;
            _priorMotion = Vector2.Zero;
            LeaveFloor();
            if (floor is not null)
            {
                floor.AddRider(this);
                _floor = floor;
            }
        }

        if (!ReferenceEquals(_floorCell?.Map, cell?.Map))
        {
            _carriedMotion = Vector2.Zero;
            _priorMotion = Vector2.Zero;
        }

        _floorCell = cell;
        _floorTile = cell?.Type;
        _floorGrid = cell?.Map.AttachedCollider?.Grid;
        FollowSteps();
    }

    // Clears the riding link both ways.
    internal void Unride() => Ride(null, null);

    private void LeaveFloor()
    {
        if (_floor is { } floor)
        {
            _floor = null;
            floor.RemoveRider(this);
        }
    }
}
