using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.UI;

namespace Capsule.Scenes;

// Parenting: linking an entity under another, and every check a parent write makes before the link.
public partial class Entity
{
    /// <summary>Reserves space for at least <paramref name="capacity"/> children and returns the resulting capacity.</summary>
    /// <remarks>
    /// Entities start with four slots. Reserve the peak during construction if more children can attach during play.
    /// This never shrinks the list. Development builds report the first growth during play per parent type.
    /// </remarks>
    public int EnsureChildCapacity(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        return _children.EnsureCapacity(capacity);
    }

    // Clears the parent, skipping the checks a public parent write makes.
    internal void Unparent()
    {
        Unlink();
        _parent = null;
        Invalidate(previous: true);
    }

    private void Link(Entity? parent)
    {
        Unlink();
        _parent = parent;

        if (parent is not null)
        {
            // Children that come and go unread would otherwise grow the parent's list by a slot each time.
            if (parent._firstChildHole >= 0)
            {
                parent.CompactChildren();
            }

            if (Development.IsSupported && parent._started && parent._children.Count == parent._children.Capacity)
            {
                ChildGrowth.Report(parent);
            }

            _childSlot = parent._children.Count;
            parent._children.Add(this);
            parent.TrackMovement(_movementTrackers);

            if (OnScreen)
            {
                ScreenEntity.Reflow(parent);
            }
        }
    }

    // Every refusal comes before the first link.
    private void Reparent(Scene scene, Entity? parent)
    {
        scene.Drawing.ThrowIfDrawing("reparented an entity");

        // A removal asked of an ancestor refuses only once it lands. Until then the write takes this entity out of it.
        if (scene.IsRemovalRequested(this))
        {
            throw new InvalidOperationException(
                $"This {GetType().Name} cannot be reparented after Scene.Remove was called on it. Reparent it before requesting its removal, or let the removal take it.");
        }

        if (scene.IsDetaching(this))
        {
            throw new InvalidOperationException(
                $"The removal that takes this {GetType().Name} is already landing and would detach it. Reparent it before the step's removals land, or let the removal take it.");
        }

        if (parent is not null)
        {
            if (!ReferenceEquals(parent.SceneOrNull, scene))
            {
                throw new InvalidOperationException(parent.SceneOrNull is null
                    ? $"A {GetType().Name} is in a scene and cannot be placed by a {parent.GetType().Name} that is in none. Parent it once the {parent.GetType().Name} has joined this scene, or set the parent to null."
                    : $"A {GetType().Name} is in one scene and cannot be placed by a {parent.GetType().Name} in another. Parent it under an entity of its own scene, or set the parent to null.");
            }

            if (scene.IsRemovalPending(parent) || scene.IsDetaching(parent))
            {
                throw TakenAlong(parent);
            }

            RequireParentable(parent);
        }
        else
        {
            RequireRootable();
        }

        Transform2D local = _local;
        Transform2D previousLocal = _previousLocal;
        bool held = SceneOrNull is not null;
        if (held)
        {
            local = Beneath(parent, previous: false, World);
            previousLocal = Beneath(parent, previous: true, _previousWorld);
            if (!IsFinite(local) || !IsFinite(previousLocal))
            {
                throw new InvalidOperationException(
                    $"A {GetType().Name} cannot keep its world transform under that parent: a world scale has a zero axis, or a value is too large. Give the parent a scale on both axes, reduce the scales or positions in its ancestry, or set the parent to null.");
            }
        }

        Link(parent);
        _local = local;
        _previousLocal = previousLocal;
        Invalidate(previous: true);

        if (held)
        {
            scene.Reparented(this);
        }
    }

    private InvalidOperationException TakenAlong(Entity parent) =>
        new($"A {parent.GetType().Name} is being removed and would take a {GetType().Name} placed by it along. Parent it under an entity that stays, or set the parent to null.");

    // The local transform that composes under `parent`, or under none, into `world`.
    private static Transform2D Beneath(Entity? parent, bool previous, in Transform2D world) =>
        parent is null ? world : Within(previous ? parent._previousWorld : parent.World, world);

    private static bool IsFinite(in Transform2D transform) =>
        float.IsFinite(transform.Position.X) && float.IsFinite(transform.Position.Y)
        && float.IsFinite(transform.Rotation) && float.IsFinite(transform.Scale.X) && float.IsFinite(transform.Scale.Y);

    // Checks every reason a parent write can fail, before any link is made.
    private void RequireParentable(Entity parent)
    {
        if (Anchored)
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} is anchored at the world origin and cannot be placed by a parent.");
        }

        if (this is ScreenEntity screen)
        {
            screen.RequireSlotFor(screen.Anchor, parent);
        }

        if (parent.Space == RenderSpace.World && MayHoldScreenOnly)
        {
            RequireNothingScreenOnly(parent);
        }

        // The entity's own settings, not its current root's: a child of a scrolled root may move to another parent.
        if (HasScroll)
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} carrying a scroll factor or offset cannot be placed by a parent. Set the scroll factor and offset on the root instead.");
        }

        if (SortedWithWorld)
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} that sorts with the world cannot be placed by a parent. Set SortsWithWorld on the root instead.");
        }

        if (parent.Scrolled)
        {
            RequireScrollable();
        }

        for (Entity? above = parent; above is not null; above = above._parent)
        {
            if (ReferenceEquals(above, this))
            {
                throw new InvalidOperationException(
                    $"A {GetType().Name} cannot be placed by itself or by one of its own descendants.");
            }

            RequireTurnable(above, above._local.Rotation);
            RequireScalable(above, above._local.Scale);
        }
    }

    // Throws where this entity cannot draw apart from its authored place: on a child, on the screen layer, or over a
    // component that answers at the authored position. setting names the write, and fix how to leave it unset.
    private void RequireScrolledRoot(string setting, string fix)
    {
        if (_parent is not null)
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} has a parent and scrolls with its root. Set the {setting} on the root.");
        }

        if (Space == RenderSpace.Screen)
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} is on the screen layer and cannot carry a {setting}. {fix}");
        }

        RequireScrollable();
    }

    // Throws if anything in this subtree forbids a scroll factor other than one or an offset other than zero.
    private void RequireScrollable()
    {
        if (FirstRefuser(TransformSupport.Scroll) is var (component, _))
        {
            throw Unscrollable(component);
        }
    }

    // Whether this tree may hold what only the screen layer applies: it draws there now, or it has children, which a
    // branch a scene removed from a screen tree keeps.
    private bool MayHoldScreenOnly => Space == RenderSpace.Screen || _children.Count > 0;

    // Throws where this entity would become a root drawn in the world holding what only the screen layer applies.
    internal void RequireRootable()
    {
        if (!OnScreen && MayHoldScreenOnly)
        {
            RequireNothingScreenOnly(parent: null);
        }
    }

    // Throws where this subtree, about to draw in the world, holds a clip or a scroll container, which only the screen
    // layer applies. `parent` is where it would draw from, or null as a root. The message is built only to throw, since
    // a parent write passes here on every success.
    private void RequireNothingScreenOnly(Entity? parent)
    {
        if (FirstScreenOnly() is { } holder)
        {
            string where = parent is null ? "as a root" : $"under the {parent.GetType().Name}";
            throw new InvalidOperationException(
                $"A {GetType().Name} would draw in the world {where}, where the {holder.GetType().Name} beneath it cannot clip or scroll. Remove its {nameof(ClipRect)} or scroll container, or keep the tree under a screen root.");
        }
    }

    // The first entity in this subtree that holds a clip or scrolls.
    private Entity? FirstScreenOnly()
    {
        if (this is ScrollContainer)
        {
            return this;
        }

        foreach (Component component in Components)
        {
            if (component is ClipRect)
            {
                return this;
            }
        }

        foreach (Entity child in Children)
        {
            if (child.FirstScreenOnly() is { } holder)
            {
                return holder;
            }
        }

        return null;
    }

    // Removes this entity from its parent's child list. Does not clear _parent.
    private void Unlink()
    {
        if (_parent is { } parent)
        {
            parent._children[_childSlot] = null!;
            parent._firstChildHole = parent._firstChildHole < 0 ? _childSlot : Math.Min(parent._firstChildHole, _childSlot);
            parent.TrackMovement(-_movementTrackers);

            if (OnScreen)
            {
                ScreenEntity.Reflow(parent);
            }
        }
    }

    // Closes the holes unlinks left, keeping parenting order, and renumbers what moved.
    private void CompactChildren()
    {
        Span<Entity> children = CollectionsMarshal.AsSpan(_children);
        int kept = _firstChildHole;
        for (int index = kept + 1; index < children.Length; index++)
        {
            Entity child = children[index];
            if (child is not null)
            {
                child._childSlot = kept;
                children[kept++] = child;
            }
        }

        _children.RemoveRange(kept, _children.Count - kept);
        _firstChildHole = -1;
    }

    private InvalidOperationException Unscrollable(Component component) =>
        new($"A {component.GetType().Name} answers at its authored position while a scroll factor or offset draws this {GetType().Name} elsewhere. Remove the {component.GetType().Name}, or set the scroll factor to one and the offset to zero.");

    private static class ChildGrowth
    {
        private static readonly ConcurrentDictionary<Type, byte> Reported = new();

        public static void Report(Entity parent)
        {
            Type type = parent.GetType();
            if (Reported.TryAdd(type, 0))
            {
                Log.Write(LogLevel.Debug, $"{type.Name} exceeded {parent._children.Capacity} children in play. Reserve its peak with {nameof(EnsureChildCapacity)}.");
            }
        }
    }
}
