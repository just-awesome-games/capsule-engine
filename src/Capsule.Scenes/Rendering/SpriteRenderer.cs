using System.Globalization;
using System.Numerics;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.UI;

namespace Capsule.Rendering;

/// <summary>
/// Draws its entity as one sprite, or that sprite tiled across <see cref="Tiling"/>, at one texel
/// per unit of the entity's space.
/// </summary>
/// <remarks>
/// The frame's pivot lands on <see cref="Offset"/> as placed by the entity's world transform, and
/// the frame turns about that point and takes its scale from the transform. A negative scale axis
/// mirrors the frame about the pivot, the same way a flip does, and <see cref="FlipX"/> and
/// <see cref="FlipY"/> mirror it again over any flip the frame carries. A frame's
/// sockets are placed the same way, as child entities bound through <see cref="Socket"/>, and its
/// boxes as colliders bound through <see cref="Box"/>. Detaching the renderer disables its boxes, and
/// attaching it to the same entity again re-places them. Attaching a renderer with bound boxes to any
/// other entity throws <see cref="InvalidOperationException"/>. On a <see cref="ScreenEntity"/>, the
/// entity's rect fits from its top-left corner to the far corner of the rect the frame covers, as placed
/// by its pivot at <see cref="Offset"/>, mirrored by its flips and extended by a finite
/// <see cref="Tiling"/>. An axis tiled without bound or by a negative or NaN extent asks for nothing, as
/// does a frame that draws nothing. An unflipped, untiled frame pivoted at its top-left corner with no
/// offset sizes the rect to itself.
/// </remarks>
public sealed class SpriteRenderer(Sprite sprite) : Renderer(restsWhenStill: true)
{
    private Sprite _sprite = sprite;
    private Vector2 _offset;
    private bool _flipX;
    private bool _flipY;

    // The first Socket, Box or Variant call allocates this, because most renderers use none of them.
    private Extras? _extras;

    /// <summary>The frame this renderer holds, which it draws unless <see cref="Variant"/> maps it.</summary>
    /// <remarks>
    /// Writing it re-places every bound socket the new frame carries and every bound box, under the
    /// rules <see cref="Socket"/> and <see cref="Box"/> describe, before returning. Sockets and boxes
    /// always come from this frame, whatever <see cref="Variant"/> draws in its place.
    /// </remarks>
    public Sprite Sprite
    {
        get => _sprite;

        set
        {
            // An animation whose frames share a size and a pivot covers the same rect on each of them. A sprite
            // at rest stays there, and a screen rect keeps its fit.
            Sprite? drawn = DrawnFrame;
            _sprite = value;
            Resolve();
            if (!SameCover(drawn, DrawnFrame))
            {
                Wake();
                ScreenEntity.Remeasure(Entity);
            }

            Place(frameChanged: true);
        }
    }

    /// <summary>
    /// The other look this renderer draws <see cref="Sprite"/> through, and null by default, which
    /// draws <see cref="Sprite"/> itself.
    /// </summary>
    /// <remarks>
    /// A frame the variant maps draws as its mapped sprite, or draws nothing where the variant maps it
    /// to nothing. A frame it does not map draws as itself. <see cref="Sprite"/>, sockets and boxes
    /// still read the held frame. A variant never moves a socket or a box. <see cref="Bounds"/>
    /// covers the frame drawn. A variant held when the scene collects its assets is preloaded with
    /// the scene, and so is one its owner's class reads from <c>CapsuleAssets</c>. Any other set later
    /// loads each texture on its first draw unless its owner adds the variant in its own <c>CollectAssets</c>.
    /// </remarks>
    /// <example>
    /// A hat drawn over an avatar, one drawing for each of the avatar's frames:
    /// <code>
    /// SpriteRenderer hat = new(CapsuleAssets.Sprites.AvatarSheet.Frames.Idle0)
    /// {
    ///     Variant = CapsuleAssets.Sprites.AvatarHatSheet.Variant,
    /// };
    /// </code>
    /// </example>
    public SpriteVariant? Variant
    {
        get => _extras?.Variant;

        set
        {
            Wake();
            if (value is not null)
            {
                (_extras ??= new()).Variant = value;
                Resolve();
            }
            else if (_extras is { } extras)
            {
                extras.Variant = null;
                extras.Drawn = null;
            }

            ScreenEntity.Remeasure(Entity);
        }
    }

    /// <summary>
    /// The point in the entity's own space where the frame's pivot lands, placed by the entity's
    /// world transform. Zero by default, which puts it on the entity.
    /// </summary>
    /// <remarks>Bound sockets and boxes follow it.</remarks>
    public Vector2 Offset
    {
        get => _offset;

        set
        {
            _offset = value;
            Wake();
            ScreenEntity.Remeasure(Entity);
            Place(frameChanged: false);
        }
    }

    /// <summary>
    /// How far the frame tiles on each axis, in the entity's own units. Zero, the default, draws it
    /// once.
    /// </summary>
    /// <remarks>
    /// A finite extent covers that distance from the frame's low edge towards +X or +Y, repeating
    /// at the frame's drawn size and cropping the last copy at the far edge.
    /// <see cref="float.PositiveInfinity"/> repeats without bound on both sides. A negative or NaN
    /// component draws nothing. On a turned entity the frame tiles in its own axes and the whole run
    /// turns about the pivot.
    /// </remarks>
    public Vector2 Tiling
    {
        get;

        set
        {
            field = value;
            Wake();
            ScreenEntity.Remeasure(Entity);
        }
    }

    /// <summary>Whether the frame is mirrored horizontally about its pivot. Bound sockets and boxes mirror with it.</summary>
    public bool FlipX
    {
        get => _flipX;

        set
        {
            _flipX = value;
            Wake();
            ScreenEntity.Remeasure(Entity);
            Place(frameChanged: false);
        }
    }

    /// <summary>Whether the frame is mirrored vertically about its pivot. Bound sockets and boxes mirror with it.</summary>
    public bool FlipY
    {
        get => _flipY;

        set
        {
            _flipY = value;
            Wake();
            ScreenEntity.Remeasure(Entity);
            Place(frameChanged: false);
        }
    }

    /// <summary>A tint multiplied into every texel. White by default, which draws the texture unchanged.</summary>
    public ColorRgba Color { get; set; } = ColorRgba.White;

    /// <summary>How the frame's colour combines with what is already drawn. Alpha by default.</summary>
    public BlendMode Blend { get; set; }

    internal override float MeasureWidth(float cap) => Reach.X;

    internal override float MeasureHeight(float width) => Reach.Y;

    /// <summary>
    /// The rect the frame covers: its region at the entity's world scale, placed by the mirrored
    /// pivot and extended to a finite <see cref="Tiling"/>, in the space and under the rules
    /// <see cref="Renderer.Bounds"/> states. An unbounded axis reports the frame's own extent.
    /// </summary>
    /// <remarks>
    /// On an entity with a non-zero world rotation this reports the box of the frame's bounding
    /// circle about the pivot, which covers it at every angle, instead of the tighter rect it
    /// draws, and a tiled frame reports the circle around its whole run. It measures the frame drawn,
    /// which <see cref="Variant"/> may replace. Reads empty whenever the frame draws nothing: a variant
    /// mapping it to nothing, a region with no texels, an invalid tiling, or a world scale with a zero axis.
    /// </remarks>
    public override Rect Bounds
    {
        get
        {
            if (Entity is null || DrawnFrame is null || !(Tiling.X >= 0f) || !(Tiling.Y >= 0f))
            {
                return default;
            }

            // Bounds describe the entity's current transform. This is the rect at rest, not the swept one.
            Transform2D at = RenderTransform;
            SpriteIntent intent = Intent(at, at);
            if (!intent.TryGetSweptBounds(out Rect frame))
            {
                return default;
            }

            if (at.Rotation != 0f && Tiling != Vector2.Zero)
            {
                return intent.TurnedRunBounds(Tiling);
            }

            return Rect.FromEdges(
                frame.Left,
                frame.Top,
                Tiling.X > 0f && float.IsFinite(Tiling.X) ? frame.Left + Tiling.X : frame.Right,
                Tiling.Y > 0f && float.IsFinite(Tiling.Y) ? frame.Top + Tiling.Y : frame.Bottom);
        }
    }

    /// <summary>
    /// Returns the child entity sitting on the socket named <paramref name="name"/>. The first call
    /// creates it under this renderer's entity and every later call returns the same instance.
    /// </summary>
    /// <remarks>
    /// The renderer owns the child. Game code may read its <see cref="Entity.WorldPosition"/> or parent
    /// entities under it, but must not remove or reparent it. It leaves the scene with its parent.
    /// <para>
    /// Its local position is <see cref="Offset"/> plus the socket's point measured from the frame's
    /// pivot, mirrored by <see cref="FlipX"/> and <see cref="FlipY"/> as the frame is. Every write to
    /// <see cref="Sprite"/>, <see cref="Offset"/>, <see cref="FlipX"/> or <see cref="FlipY"/> teleports
    /// it. A frame that does not carry the socket leaves the child at the last point a frame carried,
    /// and <see cref="Carries"/> tells the two apart. Until some frame carries it, the child sits at the
    /// entity's origin. A component stepping after
    /// the animator reads the socket of the frame that will be drawn.
    /// </para>
    /// </remarks>
    /// <param name="name">The socket's name as the sheet declared it. The sheet's generated <c>Sockets</c> class lists them.</param>
    /// <exception cref="InvalidOperationException">The renderer is attached to no entity. Attach it first.</exception>
    /// <seealso cref="Sprite.Socket(string)"/>
    public Entity Socket(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (Entity is not { } entity)
        {
            throw new InvalidOperationException(
                "This renderer is attached to no entity. Attach it before binding a socket, which becomes a child of that entity.");
        }

        List<SocketBinding> sockets = (_extras ??= new()).Sockets ??= [];

        foreach (SocketBinding bound in sockets)
        {
            if (bound.Name == name)
            {
                return bound.Child;
            }
        }

        SocketBinding binding = new(name, new Entity(entity) { Name = name });
        sockets.Add(binding);
        Read(binding);
        Place(binding);

        return binding.Child;
    }

    /// <summary>
    /// Whether <see cref="Sprite"/> carries the socket named <paramref name="socket"/>. It reads the held frame, as
    /// <see cref="Socket"/> does, whatever <see cref="Variant"/> draws in its place.
    /// </summary>
    /// <example>
    /// An exhaust flame that burns only on the frames that place it:
    /// <code>
    /// flame.Visible = sprite.Carries(CapsuleAssets.Sprites.Actors.ShipSheet.Sockets.Exhaust);
    /// </code>
    /// </example>
    /// <param name="socket">The socket's name as the sheet declared it. The sheet's generated <c>Sockets</c> class lists them.</param>
    public bool Carries(string socket)
    {
        ArgumentException.ThrowIfNullOrEmpty(socket);

        foreach (ref readonly SpriteSocket carried in _sprite.Marks is { } marks ? marks.Sockets : [])
        {
            if (carried.Name == socket)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the collider covering the box named <paramref name="name"/>. The first call attaches it
    /// to this renderer's entity, and every later call returns the same instance.
    /// </summary>
    /// <remarks>
    /// A contact with the box reports that entity. The renderer writes the collider's <see cref="Collider2D.Enabled"/>,
    /// <see cref="Collider2D.Offset"/> and <see cref="BoxCollider2D.Size"/>, and a game's own write to
    /// those lasts until the renderer next places the box. The game sets the rest, such as
    /// <see cref="Collider2D.Layer"/>, <see cref="Collider2D.Detects"/> and the handlers.
    /// <para>
    /// On a frame carrying the box the collider is enabled and covers the box's rect, measured from the
    /// frame's pivot, moved by <see cref="Offset"/> and mirrored by <see cref="FlipX"/> and
    /// <see cref="FlipY"/> in the entity's own space. On a frame without the box, and before any frame
    /// carries it, the collider is disabled. Every write to <see cref="Sprite"/>, <see cref="Offset"/>,
    /// <see cref="FlipX"/> or <see cref="FlipY"/> re-places it. The box reports a contact on the step
    /// the animator enters its frame.
    /// </para>
    /// </remarks>
    /// <example>
    /// A door's reach box that reports what walks into it:
    /// <code>
    /// BoxCollider2D reach = sprite.Box(CapsuleAssets.Sprites.Props.DoorSheet.Boxes.Reach);
    /// reach.Layer = CollisionLayers.Triggers;
    /// reach.Detects = new(CollisionLayers.Actors);
    /// reach.ReportsContacts = true;
    /// reach.ContactEntered += OnApproached;
    /// </code>
    /// </example>
    /// <param name="name">The box's name as the sheet declared it. The sheet's generated <c>Boxes</c> class lists them.</param>
    /// <exception cref="InvalidOperationException">The renderer is attached to no entity. Attach it first.</exception>
    /// <seealso cref="Sprite.Box(string)"/>
    public BoxCollider2D Box(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (Entity is not { } entity)
        {
            throw new InvalidOperationException(
                "This renderer is attached to no entity. Attach it before binding a box, whose collider sits on that entity.");
        }

        List<BoxBinding> boxes = (_extras ??= new()).Boxes ??= [];

        foreach (BoxBinding bound in boxes)
        {
            if (bound.Name == name)
            {
                return bound.Collider;
            }
        }

        // A turned ancestry refuses the collider before the binding is kept, and nothing is left behind.
        BoxBinding binding = new(name);
        Read(binding);
        binding.Collider = new BoxCollider2D(Spans(binding) ? Extent(binding.Area) : Vector2.One) { Enabled = false };
        entity.Add(binding.Collider);

        boxes.Add(binding);
        Place(binding);

        return binding.Collider;
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        if (DrawnFrame is { } drawn)
        {
            assets.Add(drawn);
        }

        if (_extras?.Variant is { } variant)
        {
            assets.Add(variant);
        }
    }

    /// <inheritdoc/>
    protected internal override void Draw(FrameView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        // Every sprite in a frame passes here. Copying the nullable frame per draw, and the code that grows
        // this method past what the JIT inlines, cost the frame build about a quarter.
        if (_extras is { Variant: not null, Drawn: null })
        {
            return;
        }

        view.Add(Intent(PreviousRenderTransform, RenderTransform), Tiling);
    }

    // The far corner of the rect the frame covers in its entity's own space, which a screen rect fits from its
    // top-left corner. A frame tiled without bound, or drawn nowhere, asks for nothing on that axis.
    private Vector2 Reach
    {
        get
        {
            Transform2D at = Transform2D.Identity;
            if (DrawnFrame is null || !Intent(at, at).TryGetSweptBounds(out Rect frame))
            {
                return Vector2.Zero;
            }

            return new Vector2(Far(frame.Left, frame.Right, Tiling.X), Far(frame.Top, frame.Bottom, Tiling.Y));

            static float Far(float low, float high, float tiling) => tiling switch
            {
                0f => Math.Max(high, 0f),
                > 0f and < float.PositiveInfinity => Math.Max(low + tiling, 0f),
                _ => 0f,
            };
        }
    }

    // The frame drawn: the held one, or what Variant maps it to, and null where that is nothing.
    private Sprite? DrawnFrame => _extras is { Variant: not null } extras ? extras.Drawn : _sprite;

    // Whether two frames drawn from one place cover the same rect, whatever texels they show.
    private static bool SameCover(Sprite? before, Sprite? after) =>
        before is { } was && after is { } now
            ? was.Region.Width == now.Region.Width && was.Region.Height == now.Region.Height && was.Pivot == now.Pivot
                && was.FlipX == now.FlipX && was.FlipY == now.FlipY
            : before is null && after is null;

    // Settled on every write to Sprite or Variant, and never by a draw.
    private void Resolve()
    {
        if (_extras is not { Variant: { } variant } extras)
        {
            return;
        }

        extras.Drawn = variant.TryGet(_sprite, out Sprite? drawn) ? drawn : _sprite;
    }

    // A negative world scale axis mirrors the frame about the pivot as a flip does.
    private SpriteIntent Intent(in Transform2D previous, in Transform2D current)
    {
        Sprite frame = _extras is { Variant: not null } extras ? extras.Drawn.GetValueOrDefault() : _sprite;
        Vector2 size = new Vector2(frame.Region.Width, frame.Region.Height) * current.Scale;

        return SpriteIntent.Signed(frame, previous.TransformPoint(Offset), current.TransformPoint(Offset), previous.Rotation, current.Rotation, size, FlipX, FlipY, Color, Blend);
    }

    // Names are interned literals in a generated sheet. The comparison usually matches on reference
    // without reading a character.
    private void Read(SocketBinding binding)
    {
        ReadOnlySpan<SpriteSocket> carried = _sprite.Marks is { } marks ? marks.Sockets : [];
        binding.Carried = false;

        foreach (ref readonly SpriteSocket socket in carried)
        {
            if (socket.Name == binding.Name)
            {
                binding.Point = socket.Point;
                binding.Pivot = _sprite.Pivot;
                binding.Carried = true;
                binding.Placed = true;
                break;
            }
        }
    }

    private void Read(BoxBinding binding)
    {
        ReadOnlySpan<SpriteBox> carried = _sprite.Marks is { } marks ? marks.Boxes : [];
        binding.Carried = false;

        foreach (ref readonly SpriteBox box in carried)
        {
            if (box.Name == binding.Name)
            {
                binding.Area = box.Area;
                binding.Pivot = _sprite.Pivot;
                binding.Carried = true;
                break;
            }
        }
    }

    private void Place(bool frameChanged)
    {
        if (_extras?.Sockets is { } sockets)
        {
            foreach (SocketBinding binding in sockets)
            {
                if (frameChanged)
                {
                    Read(binding);
                }

                Place(binding);
            }
        }

        if (_extras?.Boxes is { } boxes)
        {
            foreach (BoxBinding binding in boxes)
            {
                if (frameChanged)
                {
                    Read(binding);
                }

                Place(binding);
            }
        }
    }

    // Bound boxes return to the world with the renderer. Their colliders never left the entity.
    internal override void OnAttachedTo(Entity entity)
    {
        base.OnAttachedTo(entity);
        if (_extras?.Boxes is not { } boxes)
        {
            return;
        }

        foreach (BoxBinding binding in boxes)
        {
            if (!ReferenceEquals(binding.Collider.Entity, entity))
            {
                throw new InvalidOperationException(
                    $"This renderer's box '{binding.Name}' sits on the entity it was bound on, not this one. Bind boxes on a new renderer for this entity.");
            }
        }

        foreach (BoxBinding binding in boxes)
        {
            Place(binding);
        }
    }

    // Bound boxes leave the world with the renderer. Sockets stay where they are.
    internal override void OnDetachingFrom(Entity entity)
    {
        base.OnDetachingFrom(entity);
        if (_extras?.Boxes is not { } boxes)
        {
            return;
        }

        foreach (BoxBinding binding in boxes)
        {
            binding.Collider.Enabled = false;
        }
    }

    // Writes the rect in the entity's own space, mirrored about the pivot as the frame is drawn, and
    // the collider scales it from the entity's origin. Only changed values are written.
    private void Place(BoxBinding binding)
    {
        BoxCollider2D collider = binding.Collider;
        if (Entity is null || !Spans(binding))
        {
            collider.Enabled = false;
            return;
        }

        Rect area = binding.Area;
        Vector2 size = Extent(area);
        Vector2 offset = _offset + FromPivot(new Vector2(area.Left, area.Top), new Vector2(area.Right, area.Bottom), binding.Pivot);

        if (size != collider.Size)
        {
            collider.Size = size;
        }

        if (offset != collider.Offset)
        {
            collider.Offset = offset;
        }

        collider.Enabled = true;
    }

    // A hand-built frame may carry a rect too thin to be a box. It leaves the collider disabled.
    private static bool Spans(BoxBinding binding)
    {
        Vector2 size = Extent(binding.Area);
        return binding.Carried && size.X > CollisionTolerance.LinearSlop && size.Y > CollisionTolerance.LinearSlop;
    }

    private static Vector2 Extent(Rect area) => new(area.Right - area.Left, area.Bottom - area.Top);

    // The entity tree composes the parent's scale and turn, which keeps a facing written as a negative
    // scale from folding in twice.
    private void Place(SocketBinding binding)
    {
        if (!binding.Placed)
        {
            return;
        }

        Vector2 local = _offset + FromPivot(binding.Point, binding.Point, binding.Pivot);

        if (local != binding.Child.Position)
        {
            binding.Child.Teleport(local);
        }
    }

    // The low corner of the span from `low` to `high`, measured from `pivot` and mirrored about it on a
    // flipped axis as the drawn frame is. A point is a span whose two corners coincide.
    private Vector2 FromPivot(Vector2 low, Vector2 high, Vector2 pivot) => new(
        _flipX ? pivot.X - high.X : low.X - pivot.X,
        _flipY ? pivot.Y - high.Y : low.Y - pivot.Y);

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        base.OnDebugPanel(panel);
        TextureRegion region = Sprite.Region;
        panel.Field("Sprite", string.Create(CultureInfo.InvariantCulture, $"({region.X}, {region.Y}) {region.Width}x{region.Height}"));
        panel.Field("Frame flips X", Sprite.FlipX);
        panel.Field("Frame flips Y", Sprite.FlipY);
        if (_extras is { Variant: not null } extras)
        {
            panel.Field(
                "Variant draws",
                extras.Drawn is { Region: var drawn } ? string.Create(CultureInfo.InvariantCulture, $"({drawn.X}, {drawn.Y}) {drawn.Width}x{drawn.Height}") : "nothing");
        }

        panel.Field("Offset", Offset);
        panel.Field("Tiling", Tiling);
        panel.Field("Color", Color);
        panel.Field("Blend", Blend.ToString());
        panel.Toggle("FlipX", FlipX, on => FlipX = on);
        panel.Toggle("FlipY", FlipY, on => FlipY = on);

        foreach (SocketBinding binding in _extras?.Sockets ?? [])
        {
            panel.Field(
                "Socket " + binding.Name,
                DebugPanel.Format(binding.Child.Position)
                    + (binding.Carried ? " on this frame" : binding.Placed ? " held from an earlier frame" : " on no frame yet"));
        }

        foreach (BoxBinding binding in _extras?.Boxes ?? [])
        {
            panel.Field("Box " + binding.Name, binding.Carried ? "on this frame" : "off");
        }
    }

    // One bound socket: the child it places and the last point a frame carried for it. The stored point
    // lets an offset or flip re-place the child even while the current frame lacks the socket.
    private sealed class SocketBinding(string name, Entity child)
    {
        internal readonly string Name = name;
        internal readonly Entity Child = child;
        internal Vector2 Point;
        internal Vector2 Pivot;
        internal bool Placed;
        internal bool Carried;
    }

    // What a renderer holds only once it binds a socket or a box or draws through a variant.
    private sealed class Extras
    {
        internal List<SocketBinding>? Sockets;
        internal List<BoxBinding>? Boxes;
        // The variant set, and what it resolves the held frame to, null where that is nothing. Clearing the
        // variant keeps this object. A renderer that switches its variant on and off allocates once.
        internal SpriteVariant? Variant;
        internal Sprite? Drawn;
    }

    // One bound box: the collider it places and the rect the current frame carries for it, if any.
    private sealed class BoxBinding(string name)
    {
        internal readonly string Name = name;
        internal BoxCollider2D Collider = null!;
        internal Rect Area;
        internal Vector2 Pivot;
        internal bool Carried;
    }
}
