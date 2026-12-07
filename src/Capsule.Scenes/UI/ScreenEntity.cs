using System.Numerics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.UI;

/// <summary>
/// An entity placed as a rect by an anchor, Y-down: in canvas pixels on the screen layer under a screen entity
/// root, or in world units in the world under a plain one.
/// </summary>
/// <remarks>
/// A screen entity is placed by its <see cref="Anchor"/> and its <see cref="Entity.Position"/> in the slot
/// its parent gives it. A root's slot is the canvas, the run's (<see cref="Run.Canvas"/>) and not the
/// window's. A screen entity parent's slot is its rect inset by its <see cref="Padding"/>, and a container's
/// is the child's cell. A container gives a cell only to a screen entity child whose own
/// <see cref="Entity.Visible"/> is true, and a child's position never moves a sibling. A child's preferred
/// extent is its <see cref="Size"/> grown to fit what it holds, up to <see cref="MaxSize"/>. A plain entity
/// parented under one joins the group and draws from this entity's top-left corner.
/// <para>
/// Under a plain entity the slot is the point at that entity's origin, and the anchor names the point of the
/// rect that stands there. That anchor cannot span. A tree whose root is a plain entity draws in the world: it
/// moves, snaps, culls and is lit as world renderers do, takes its band from <see cref="Entity.ZIndex"/>, and
/// zooms with the camera. It stands a whole number of units from the entity it stands on and crosses each pixel
/// with it. It holds no <see cref="ClipRect"/>. Its renderers and focusables are laid out, and any other
/// component sits at the entity's transform as on a plain entity.
/// </para>
/// <para>
/// Under a screen entity root every renderer draws over the world layer whatever the two layers' bands are,
/// unless the root <see cref="SortsWithWorld"/>.
/// </para>
/// </remarks>
/// <example>
/// A panel centred on the canvas, with a caption along the top of its padded inside:
/// <code>
/// ScreenEntity panel = new(Anchor.Center, Vector2.Zero) { Size = new Vector2(120f, 60f), Padding = new Insets(6f) };
/// panel.Add(new ColorRect { Color = PanelColor });
/// ScreenEntity title = new(Anchor.TopWide, Vector2.Zero) { Parent = panel, Size = new Vector2(0f, 12f) };
/// title.Add(new Label(font, "Paused") { HorizontalAlignment = HorizontalAlignment.Center });
/// </code>
/// A caption standing centred 12 units above an avatar, in the world:
/// <code>
/// ScreenEntity tag = new(Anchor.Bottom, new Vector2(0f, -12f)) { Parent = avatar };
/// tag.Add(new Label(font, "north"));
/// </code>
/// </example>
public class ScreenEntity : Entity
{
    // Bumped by every layout write and every scroll offset write, in any scene. A cached extent or origin read
    // under an older version recomputes. A write then takes effect on the next read, with no layout pass between.
    private protected static long LayoutVersion = 1;
    private static long OriginVersion = 1;

    // The last Measure result and the inputs it read.
    private MeasureKey _measureKey;
    private Vector2 _measureExtent;
    private float _measureGiven;

    // The last Origin results for the current step and the previous one, apart because a draw reads both in turn.
    private OriginCache _origin;
    private OriginCache _previousOrigin;

    /// <summary>
    /// Where this entity sits in the slot its parent gives it, or in the canvas for a root,
    /// <see cref="Anchor.TopLeft"/> by default.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set to an anchor that spans while the parent is a plain entity.</exception>
    public Anchor Anchor
    {
        get;

        set
        {
            if (field != value)
            {
                RequireSlotFor(value, Parent);
                field = value;
                Reflow(Parent);
            }
        }
    }

    /// <summary>
    /// Whether this root and everything beneath it draw at their band among the world layer's renderers,
    /// rather than over the whole world.
    /// </summary>
    /// <remarks>
    /// The tree stays placed, clipped and pixel-snapped in canvas pixels, and the camera never moves or
    /// zooms it. It draws at the render surface's resolution, is lit with the world, and takes no part in
    /// <see cref="Scene.YSort"/>: it draws first in its band. A rect that stands at a point in the world is
    /// parented under a plain entity instead.
    /// </remarks>
    /// <example>
    /// A panel the world's actors pass in front of, over the background at band -10:
    /// <code>
    /// ScreenEntity panel = new(Anchor.Center, Vector2.Zero) { Size = new Vector2(160f, 48f), SortsWithWorld = true, ZIndex = -5 };
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">Set on an entity that has a parent.</exception>
    public bool SortsWithWorld
    {
        get => SortedWithWorld;

        set
        {
            if (value && Parent is not null)
            {
                throw new InvalidOperationException(
                    $"A {GetType().Name} has a parent and draws in its root's order. Set SortsWithWorld on the root.");
            }

            SortedWithWorld = value;
        }
    }

    /// <summary>
    /// The least extent this entity's rect takes in its tree's units, zero by default. The rect grows past it to
    /// fit what the entity holds.
    /// </summary>
    /// <remarks>
    /// The rect fits its own renderers, and a container's fits its children too, up to <see cref="MaxSize"/>.
    /// An entity that holds nothing to measure keeps this extent, and at zero it is a point. An axis the
    /// <see cref="Anchor"/> spans takes the span's extent and ignores this one.
    /// </remarks>
    public Vector2 Size
    {
        get;

        set
        {
            Guard.NonNegative(value, nameof(value));
            if (field == value)
            {
                return;
            }

            field = value;
            Remeasure(this);
        }
    }

    /// <summary>
    /// The most extent this entity's rect grows to in its tree's units while it fits what it holds, unbounded by
    /// default.
    /// </summary>
    /// <remarks>
    /// Wrapped text inside the rect wraps at this width, less the padding between. Content past it overflows
    /// the rect, and a <see cref="ScrollContainer"/> scrolls it. <see cref="Size"/> outranks it, and an axis
    /// the <see cref="Anchor"/> spans ignores it.
    /// </remarks>
    public Vector2 MaxSize
    {
        get;

        set
        {
            if (!(value.X >= 0f) || !(value.Y >= 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A MaxSize component is negative or NaN. Pass zero or more, or float.PositiveInfinity for no bound.");
            }

            if (field == value)
            {
                return;
            }

            field = value;
            Remeasure(this);
        }
    } = new(float.PositiveInfinity);

    /// <summary>
    /// The insets from this entity's rect to the inner rect its child screen entities are placed in, where
    /// the default of zero places them in the whole rect.
    /// </summary>
    /// <remarks>
    /// The entity's own components fill its outer rect. An inner extent smaller than zero is zero.
    /// </remarks>
    public Insets Padding
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Reflow(this);
        }
    }

    // The tracks a container places its children with, or null on any other screen entity.
    internal Tracks? Layout { get; private protected init; }

    // This entity's cell in its container parent's last solve, or -1 while it is hidden and takes none.
    internal int Cell { get; set; }

    // The nearest clip on this entity or above, as Entity.ResolveClip last composed it.
    internal ClipRect? TreeClip { get; set; }

    /// <param name="anchor">Where this entity sits in the slot its parent gives it, or in the canvas for a root.</param>
    /// <param name="offset">
    /// The distance from the anchor to the same point of this entity's rect, in canvas pixels on the screen
    /// layer and world units in the world. A negative component measures back towards the top-left.
    /// </param>
    public ScreenEntity(Anchor anchor, Vector2 offset)
        : base(offset)
    {
        Anchor = anchor;
        OnScreen = true;
    }

    // The rect's extent in this entity's units. It reads the canvas through the root's scene, and an
    // entity in no scene places its root in a canvas of zero.
    internal Vector2 Extent => Measure(out _);

    // The rect's extent, and the width cap its parent hands it, which is unbounded for a root.
    internal Vector2 Measure(out float given)
    {
        Run? run = SceneOrNull?.RunOrNull;
        MeasureKey key = new(Volatile.Read(ref LayoutVersion), run, run?.Canvas ?? Vector2.Zero, run?.TextVersion ?? 0, Parent, World.Scale);
        if (key == _measureKey)
        {
            given = _measureGiven;

            return _measureExtent;
        }

        Vector2 extent;
        if (Parent is not ScreenEntity parent)
        {
            given = float.PositiveInfinity;
            extent = Within(Parent is null ? key.Canvas : Vector2.Zero, given);
        }
        else
        {
            Vector2 outer = parent.Measure(out float above);
            given = parent.Inner(above);
            extent = Within(parent.SlotExtent(this, outer, above), given);
        }

        (_measureKey, _measureExtent, _measureGiven) = (key, extent, given);

        return extent;
    }

    // The rect's extent in `slot`. A spanned axis takes its share of the slot, and a point axis what the entity
    // prefers, the width first and then the height at that width.
    internal Vector2 Within(Vector2 slot, float given)
    {
        float width = WidthIn(slot.X, given);

        return new Vector2(width, Anchor.SpansY ? Anchor.Extent(slot, Vector2.Zero).Y : PreferredHeight(width, given));
    }

    // The rect's width in a slot `slot` wide: its share of the slot where the anchor spans X, and its own otherwise.
    internal float WidthIn(float slot, float given) => Anchor.SpansX ? Anchor.ShareX * slot : PreferredWidth(given);

    // The width this entity's rect fits under the width cap `given` from above. A wrapping renderer here
    // prefers no more than the tighter of that cap and this entity's own.
    internal float PreferredWidth(float given)
    {
        float content = 0f;
        float cap = Math.Min(MaxSize.X, given);

        foreach (Component component in Components)
        {
            if (component is Renderer { Visible: true } renderer)
            {
                content = Math.Max(content, renderer.MeasureWidth(cap));
            }
        }

        if (Layout is { } tracks)
        {
            content = Math.Max(content, tracks.Width(this, given));
        }
        else if (this is ScrollContainer scroll)
        {
            content = Math.Max(content, scroll.ContentWidth(Inner(given)) + Padding.Left + Padding.Right);
        }

        return Math.Max(Size.X, Math.Min(content, MaxSize.X));
    }

    // The height this entity's rect fits once it is `width` wide.
    internal float PreferredHeight(float width, float given)
    {
        float content = 0f;

        foreach (Component component in Components)
        {
            if (component is Renderer { Visible: true } renderer)
            {
                content = Math.Max(content, renderer.MeasureHeight(width));
            }
        }

        if (Layout is { } tracks)
        {
            content = Math.Max(content, tracks.Height(this, width, given));
        }
        else if (this is ScrollContainer scroll)
        {
            float inside = Math.Max(width - Padding.Left - Padding.Right, 0f);
            content = Math.Max(content, scroll.ContentHeight(inside, Inner(given)) + Padding.Top + Padding.Bottom);
        }

        return Math.Max(Size.Y, Math.Min(content, MaxSize.Y));
    }

    // The width cap this entity hands its children under the cap `given` from above: the tighter of that and
    // its own, but never under its Size, less its padding.
    internal float Inner(float given) =>
        Math.Max(Math.Max(Size.X, Math.Min(MaxSize.X, given)) - Padding.Left - Padding.Right, 0f);

    // Returns `size` with each zero axis taken from the rect of the screen entity holding the component.
    // A component on a plain entity keeps its size.
    internal static Vector2 Fill(Entity? entity, Vector2 size)
    {
        if ((size.X != 0f && size.Y != 0f) || entity is not ScreenEntity screen)
        {
            return size;
        }

        Vector2 extent = screen.Extent;

        return new Vector2(size.X == 0f ? extent.X : size.X, size.Y == 0f ? extent.Y : size.Y);
    }

    // The extent of the slot `child` is placed in, as Slot gives it, without the corner a scroll offset moves.
    private Vector2 SlotExtent(ScreenEntity child, Vector2 extent, float given)
    {
        if (Layout is { } tracks)
        {
            tracks.Slot(this, child, extent, given, out Vector2 cell);

            return cell;
        }

        return this is ScrollContainer ? ScrollContainer.Grown(child, Padding.Inside(extent), Inner(given)) : Padding.Inside(extent);
    }

    // The space origin of `entity`, which a screen entity at or above it holds. The anchors resolve on read and
    // never interpolate, as the canvas does not. The transforms are read from the step `previous` names.
    internal static Vector2 OriginOf(Entity entity, bool previous)
    {
        // The nearest screen entity holds every anchor above, through any plain entity between it and the next.
        Entity holder = entity;
        while (holder is not ScreenEntity)
        {
            holder = holder.Parent!;
        }

        Vector2 origin = ((ScreenEntity)holder).Origin(previous, out _, out _);

        // A tree drawn in the world stands whole units from the transform that places it. It then crosses each
        // pixel on the same frame as the entity it stands on.
        return entity.Space == RenderSpace.World ? new Vector2(MathF.Floor(origin.X + 0.5f), MathF.Floor(origin.Y + 0.5f)) : origin;
    }

    // Throws where `anchor` spans and `parent` is a plain entity, whose origin is a point with nothing to span.
    internal void RequireSlotFor(Anchor anchor, Entity? parent)
    {
        if (parent is not null and not ScreenEntity && (anchor.SpansX || anchor.SpansY))
        {
            throw new InvalidOperationException(
                $"A {GetType().Name} under the plain {parent.GetType().Name} stands at the point of its origin, which the anchor {anchor} cannot span. Give it a point anchor such as Anchor.Bottom, or parent it under a ScreenEntity.");
        }
    }

    // Marks the container `from` stale and walks up while its parent fits its children too. A walk that meets
    // a stale container stops there, because a stale container's container ancestors are stale too. A scroll
    // container keeps no solve and passes the walk on.
    internal static void Reflow(Entity? from)
    {
        Interlocked.Increment(ref LayoutVersion);

        while (from is ScreenEntity screen && (screen.Layout is { } tracks ? tracks.Invalidate() : screen is ScrollContainer))
        {
            from = screen.Parent;
        }
    }

    // Announces a scroll offset write, which moves children without changing any rect's extent.
    internal static void InvalidateOrigins() => Interlocked.Increment(ref OriginVersion);

    // Reflows what reads `entity`'s fit after a write that changes it: the entity itself where it fits its
    // children, as a container and a scroll container do, and its parent otherwise.
    internal static void Remeasure(Entity? entity)
    {
        if (entity is ScreenEntity screen)
        {
            Reflow(screen.Layout is not null || screen is ScrollContainer ? screen : screen.Parent);
        }
    }

    // Returns the top-left corner of the slot `child` is placed in, in this entity's units, and writes the
    // slot's extent. `extent` is this entity's own, `given` the width cap above it, and `previous` reads the
    // scroll offset of the step before. A container's layout picks the slot, a scroll container's is its
    // padded inside grown to the child and moved back by the offset, and any other entity's slot is its
    // padded inside.
    internal Vector2 Slot(ScreenEntity child, Vector2 extent, float given, bool previous, out Vector2 slot)
    {
        if (Layout is { } tracks)
        {
            return tracks.Slot(this, child, extent, given, out slot);
        }

        if (this is ScrollContainer scroll)
        {
            return scroll.Place(child, extent, Inner(given), previous, out slot);
        }

        slot = Padding.Inside(extent);

        return new Vector2(Padding.Left, Padding.Top);
    }

    // The canvas point the rect's top-left corner lands on before this entity's own transform, and the
    // rect's extent and the width cap its parent hands it. The entity's world turn and scale carry the corner
    // about the anchor point.
    private Vector2 Origin(bool previous, out Vector2 extent, out float given)
    {
        Scene? scene = SceneOrNull;
        Run? run = scene?.RunOrNull;
        Vector2 canvas = run?.Canvas ?? Vector2.Zero;
        ScreenEntity? parent = Parent as ScreenEntity;
        Vector2 outer = Vector2.Zero;
        float cap = float.PositiveInfinity;
        Transform2D placed = parent is null ? default : previous ? parent.PreviousWorld : parent.World;
        ref readonly Transform2D own = ref previous ? ref PreviousWorld : ref World;

        // A plain parent's origin is placed by whatever space origin it has itself, and is none in the world.
        Vector2 above = parent is not null ? parent.Origin(previous, out outer, out cap)
            : Parent is null ? Vector2.Zero
            : previous ? Parent.PreviousSpaceOrigin : Parent.SpaceOrigin;

        OriginKey key = new(Volatile.Read(ref LayoutVersion), Volatile.Read(ref OriginVersion), run, canvas, run?.TextVersion ?? 0,
            previous ? scene?.StepsBegun ?? 0 : 0, Parent, above, outer, cap, placed.Rotation, placed.Scale, own.Rotation, own.Scale);
        ref OriginCache cache = ref previous ? ref _previousOrigin : ref _origin;
        if (key == cache.Key)
        {
            extent = cache.Extent;
            given = cache.Given;

            return cache.Origin;
        }

        Vector2 origin;
        if (parent is null)
        {
            given = float.PositiveInfinity;
            Vector2 room = Parent is null ? canvas : Vector2.Zero;
            origin = above + Anchor.Place(Vector2.Zero, room, Within(room, given), out extent) - Lean(previous, extent);
        }
        else
        {
            Vector2 corner = parent.Slot(this, outer, cap, previous, out Vector2 slot);
            given = parent.Inner(cap);
            Vector2 point = Anchor.Place(corner, slot, Within(slot, given), out extent);

            // The anchor point is in the parent's units. The parent's turn and scale carry it onto the canvas, and
            // the lean is already in canvas pixels.
            origin = above + placed.TransformPoint(point) - placed.Position - Lean(previous, extent);
        }

        cache = new OriginCache(key, origin, extent, given);

        return origin;
    }

    // The anchor point's offset from the rect's top-left corner after this entity's world turn and scale,
    // which is the transform its renderers draw by.
    private Vector2 Lean(bool previous, Vector2 extent)
    {
        ref readonly Transform2D own = ref previous ? ref PreviousWorld : ref World;

        return own.TransformPoint(Anchor.Pivot(extent)) - own.Position;
    }

    // Everything a Measure reads that no Reflow announces. A default key matches no read, because the versions start at one.
    private readonly record struct MeasureKey(long Layout, Run? Run, Vector2 Canvas, int Text, Entity? Parent, Vector2 Scale);

    // Everything an Origin reads that no Reflow announces. Steps is zero for the current step's read.
    private readonly record struct OriginKey(
        long Layout, long Scroll, Run? Run, Vector2 Canvas, int Text, int Steps, Entity? Parent, Vector2 ParentOrigin,
        Vector2 ParentExtent, float ParentGiven, float ParentRotation, Vector2 ParentScale, float OwnRotation, Vector2 OwnScale);

    private readonly record struct OriginCache(OriginKey Key, Vector2 Origin, Vector2 Extent, float Given);
}
