using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.UI;

namespace Capsule.Scenes;

/// <summary>One object in a scene, in world units with Y-down.</summary>
/// <remarks>
/// What <see cref="Position"/> anchors differs by subclass.
/// <para>
/// Under a <see cref="Parent"/>, local <see cref="Position"/>, <see cref="Rotation"/> and
/// <see cref="Scale"/> combine to <see cref="WorldTransform"/>. Rotation and scale reach
/// presentation only. Collision follows position. <see cref="ScreenEntity"/> is the screen-layer
/// counterpart.
/// </para>
/// </remarks>
public partial class Entity
{
    // The half-length of the origin cross's arms, in world units.
    private const float OriginArm = 1.5f;

    // Each entity type's name, read once and held. The runtime's own cache of a type's name can be
    // collected and rebuilt on the next read, which allocates, and a join reads the name.
    private static readonly ConcurrentDictionary<Type, string> TypeNames = new();

    private readonly List<Component> _components = [];

    // Construction reserves four child slots, and EnsureChildCapacity more. A pooled entity's first link in play then
    // allocates no list and no array.
    private readonly List<Entity> _children = new(4);
    private Entity? _parent;

    // This entity's index in its parent's child list.
    private int _childSlot;

    // The lowest slot an unlink emptied in _children, or -1 when none is empty. The list compacts
    // before it is next read. Unlinking many siblings then costs one pass instead of one shift each.
    private int _firstChildHole = -1;

    // The root of this entity's chain. Render space, space origin, and scroll factor are read from it.
    private Entity _root;

    // Count of colliders in this subtree, used to avoid redundant writes.
    private int _movementTrackers;

    // Counts of attached components that take the step and the late step. A walk skips the components
    // when its count is zero. Two ushorts keep an entity at its old size.
    private ushort _steppers;
    private ushort _lateSteppers;

    // What the scene's bookkeeping holds for the entity, packed together.
    private StepMarks _stepMarks;
    private bool _started;

    // Whether a renderer here may be at rest. Whatever moves the entity or changes how it shows wakes them.
    private bool _holdsRest;
    private Vector2 _scrollFactor = Vector2.One;
    private Vector2 _scrollOffset;

    // The name the game or its scene document asked for, null for the type name. Name spells a numbered one
    // on each read, and a find by name compares this one without allocating.
    private string? _requestedName;

    // The sequences CreateSequence made, stopped as the entity leaves its scene. Null until the first.
    private List<Sequence>? _sequences;

    // Facts a subclass fixes at construction, packed into one byte. Every entity carries them.
    private Traits _traits;

    // The pool that owns this entity for life, or null when the entity was never built by one.
    internal IEntityPool? Pool { get; set; }

    // Whether this entity is idle in Pool right now, refused by Scene.Add until it is taken.
    internal bool IdleInPool { get; set; }

    // The number the scene gave the name as the entity joined or was renamed, 0 for none.
    internal int NameNumber { get; set; }

    /// <summary>
    /// The entity's name in its scene: the name set here or by its scene document entry, or the type name
    /// while none is set.
    /// </summary>
    /// <remarks>
    /// The debug overlay, a trace and the game's logs show the name, and
    /// <see cref="Scene.FindFirst{T}(string)"/> finds an entity by it without its number.
    /// <para>
    /// Joining a scene numbers the name when the scene has held it before: the first <c>Avatar</c> stays
    /// <c>Avatar</c>, and later ones are <c>Avatar (1)</c>, <c>Avatar (2)</c> and on. A number is never
    /// reused in that scene, and an entity keeps its name while others come and go. A
    /// pooled entity taken again joins as a new one with a new number. Setting another name while in a scene
    /// numbers it the same way at once, and setting the name it already asks for changes nothing. A number
    /// in parentheses ending a name is the scene's to give, and setting a name that ends in one throws.
    /// <c>Scene</c> and <c>Camera</c> name the scene's own panel and its camera's in the debug overlay and a
    /// trace, and an entity asking for either is numbered from <c>(1)</c>.
    /// </para>
    /// </remarks>
    [AllowNull]
    public string Name
    {
        get => NameNumber == 0
            ? RequestedName
            : string.Create(CultureInfo.InvariantCulture, $"{RequestedName} ({NameNumber})");

        set
        {
            if (value is not null && EndsInNumber(value))
            {
                throw new ArgumentException(
                    $"'{value}' ends in a number in parentheses, which the scene gives to a name it has held before. Set the name without it.",
                    nameof(value));
            }

            string previous = RequestedName;
            _requestedName = value;
            if (!Joined || SceneOrNull is not { } scene)
            {
                NameNumber = 0;
            }
            else if (!string.Equals(RequestedName, previous, StringComparison.Ordinal))
            {
                NameNumber = scene.NextNameNumber(RequestedName);
            }
        }
    }

    /// <summary>
    /// The render band: an ordering key applied to all attached renderers. Each renderer's draw
    /// order is the sum of this band up the ancestry plus its own
    /// <see cref="Rendering.Renderer.ZIndex"/>.
    /// </summary>
    /// <remarks>
    /// Higher sums draw later. Equal sums use tree order, then attachment order. The sum stops at an
    /// entity whose <see cref="ZIndexIsAbsolute"/> is set.
    /// </remarks>
    /// <exception cref="InvalidOperationException">It is changed inside a <see cref="Rendering.Renderer.Draw"/>.</exception>
    public int ZIndex
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            SceneOrNull?.Drawing.ThrowIfDrawing("set an entity's ZIndex");
            SceneOrNull?.Drawing.Changing(this, band: true);
            field = value;
        }
    }

    /// <summary>
    /// Whether <see cref="ZIndex"/> is this entity's whole band, with no ancestor's added to it.
    /// </summary>
    /// <remarks>
    /// A child that sets it keeps one band while its parent changes its own. Its descendants sum from
    /// it, and each renderer's <see cref="Rendering.Renderer.ZIndex"/> still adds. The band is absolute
    /// within the entity's layer, which is its root's. A root's band is its own already, and the flag
    /// changes nothing until the entity takes a parent. Among equal bands it keeps its place in tree order,
    /// under its parent.
    /// </remarks>
    /// <example>
    /// <code>
    /// Entity glow = new(lantern) { ZIndex = 40, ZIndexIsAbsolute = true };
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">It is changed inside a <see cref="Rendering.Renderer.Draw"/>.</exception>
    public bool ZIndexIsAbsolute
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            SceneOrNull?.Drawing.ThrowIfDrawing("set an entity's ZIndexIsAbsolute");
            SceneOrNull?.Drawing.Changing(this, band: true);
            field = value;
        }
    }

    /// <summary>The scene holding this entity, or null before addition or after removal.</summary>
    public Scene? SceneOrNull { get; internal set; }

    // The scene queued for this entity, between deferred add and drain.
    internal Scene? PendingScene { get; set; }

    // The scene running this entity's removal hooks, after it has stopped holding the entity.
    internal Scene? LeavingScene { get; set; }

    // This entity's index in its scene's step-order list, kept by the scene while it holds the entity.
    internal int SceneSlot { get; set; }

    // The entity's draw band: ZIndex summed up the ancestry as far as an absolute one, before children read it.
    internal long DrawBand { get; private set; }

    // Sums the band from the parent's, which the order's walk has already summed.
    internal long SumDrawBand() => DrawBand = (ZIndexIsAbsolute ? 0 : Parent?.DrawBand ?? 0) + ZIndex;

    // Sums the band up the ancestry, trusting no ancestor's sum.
    internal long SumDrawBandFromAncestors()
    {
        long band = 0;
        for (Entity? above = this; above is not null; above = above.ZIndexIsAbsolute ? null : above.Parent)
        {
            band += above.ZIndex;
        }

        return DrawBand = band;
    }

    // This entity's place in its scene's tree order: higher than every entity before it and lower than
    // every one after. It stands until the scene spreads its labels again.
    internal long Order { get; set; }

    // The entities before and after this one in its scene's tree order.
    internal Entity? OrderPrev { get; set; }

    internal Entity? OrderNext { get; set; }

    // Whether the entity joined its scene since the draw order was last read, and holds no key in it yet.
    internal bool AwaitsDrawOrder { get; set; }

    // Whether a parent write moved the entity along its scene's tree order and its slot in the list has
    // not followed yet. The scene keeps one entry for it while this is set.
    internal bool AwaitsSlot
    {
        get => (_traits & Traits.AwaitsSlot) != 0;
        set => _traits = value ? _traits | Traits.AwaitsSlot : _traits & ~Traits.AwaitsSlot;
    }

    // Whether a write reached the entity's transform since its scene's last step began, and the next saves
    // it as the previous transform. The scene keeps one entry for it while this is set.
    internal bool AwaitsSave
    {
        get => Marked(StepMarks.AwaitsSave);
        set => Mark(StepMarks.AwaitsSave, value);
    }

    // Whether Remove was called on this entity during a step and the drain has not yet taken it.
    internal bool RemovalQueued
    {
        get => Marked(StepMarks.RemovalQueued);
        set => Mark(StepMarks.RemovalQueued, value);
    }

    // Whether the join hooks of the entity's latest join are running.
    internal bool Joining
    {
        get => Marked(StepMarks.Joining);
        set => Mark(StepMarks.Joining, value);
    }

    // The marks a step list keeps on the entity.
    internal bool Marked(StepMarks mark) => (_stepMarks & mark) != 0;

    internal void Mark(StepMarks mark, bool on) => _stepMarks = on ? _stepMarks | mark : _stepMarks & ~mark;

    /// <summary>
    /// A marker or pivot at <paramref name="parent"/>'s origin. It has a place in the world and no
    /// behaviour of its own.
    /// </summary>
    /// <remarks>It joins the parent's scene as <see cref="Parent"/> describes.</remarks>
    public Entity(Entity parent)
        : this(parent, Vector2.Zero)
    {
    }

    /// <summary>A marker or pivot under <paramref name="parent"/> at <paramref name="position"/> in parent space.</summary>
    public Entity(Entity parent, Vector2 position)
        : this(position)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Parent = parent;
    }

    // A plain root at the origin, for an engine child that must hold its components before it is
    // parented. Parenting then checks them against the ancestry before the child is linked. It stays
    // internal because a subclass that forgot : base(position) would otherwise compile and stand at the origin.
    internal Entity()
        : this(Vector2.Zero)
    {
    }

    /// <summary>A root entity at <paramref name="position"/>, in world units.</summary>
    /// <remarks>A plain one groups the entities parented to it, or is the pivot they turn about.</remarks>
    /// <param name="position">
    /// The starting position. A spawn does not interpolate from the origin.
    /// </param>
    /// <example>
    /// Two lanterns that move, fade and leave as one:
    /// <code>
    /// Entity pair = Scene.Add(new Entity(position));
    /// new Lantern(new Vector2(-16f, 0f)).Parent = pair;
    /// new Lantern(new Vector2(16f, 0f)).Parent = pair;
    /// </code>
    /// </example>
    public Entity(Vector2 position)
    {
        _root = this;
        _stepMarks = (StepMarks)ClassTraits.Walks(GetType());

        Position = position;
        _previousLocal = _local;
        _previousWorld = _local;
    }

    /// <summary>
    /// Places the entity from a document placement or a spawn built in code. The position,
    /// <see cref="Rotation"/>, <see cref="Scale"/>, <see cref="Name"/>, <see cref="ZIndex"/>, <see cref="ZIndexIsAbsolute"/>,
    /// <see cref="ScrollFactor"/>, <see cref="ScrollOffset"/>, <see cref="Visible"/>, <see cref="Tint"/>, <see cref="Unlit"/> and every
    /// <see cref="AuthorableAttribute"/> value except an entity reference land before the subclass constructor body
    /// runs, and writes in that body override them.
    /// </summary>
    /// <remarks>
    /// An entity with a different anchor adjusts the position: <c>spawn with { Position = spawn.Position + anchor }</c>.
    /// A class refuses a turned spawn when it adds a collider or body, and refuses a scaled one when it adds any but a
    /// <see cref="Capsule.Physics.BoxCollider2D"/>. To turn or scale only what can, it sets <c>Rotation = 0</c> or
    /// <c>Scale = Vector2.One</c> first and reads the value from the spawn.
    /// <para>
    /// An entry's parent and children in its document are linked after its constructor, and are there from
    /// <see cref="OnStart"/> on. The constructor of a nested entry reads its place as local.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The scroll factor is not one, or the scroll offset not zero, on an entity that refuses one.</exception>
    protected internal Entity(EntitySpawn spawn)
        : this(spawn.Position)
    {
        Rotation = spawn.Rotation;

        if (spawn.Scale is { } scale)
        {
            Scale = scale;
        }

        if (spawn.Name is { } name)
        {
            Name = name;
        }

        if (spawn.ZIndex is { } band)
        {
            ZIndex = band;
        }

        if (spawn.ZIndexIsAbsolute is { } absolute)
        {
            ZIndexIsAbsolute = absolute;
        }

        if (spawn.ScrollFactor is { } factor)
        {
            ScrollFactor = factor;
        }

        if (spawn.ScrollOffset is { } offset)
        {
            ScrollOffset = offset;
        }

        if (spawn.Visible is { } visible)
        {
            Visible = visible;
        }

        if (spawn.Tint is { } tint)
        {
            Tint = tint;
        }

        if (spawn.Unlit is { } unlit)
        {
            Unlit = unlit;
        }

        spawn.Apply?.Invoke(this, spawn.Members);
    }

    /// <summary>The entity this one is placed by, or null for a root.</summary>
    /// <remarks>
    /// An entity a scene holds keeps its world transform and its place in the scene, and no scene hook runs. It
    /// takes the new parent's step order and step-mode hold from the next step. An entity no scene holds keeps its
    /// local transform and joins the scene with its parent. <see cref="Scene.Remove"/> on this entity alone clears
    /// its parent.
    /// </remarks>
    /// <example>
    /// A thrown log leaves its stack where it is:
    /// <code>
    /// log.Parent = null;
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// The new ancestry makes a cycle, or holds a scroll factor, scroll offset, turn or scale a component in this
    /// subtree refuses. A root carrying its own scroll factor or offset takes no parent.
    /// For an entity in or joining a scene, the parent is outside that scene or being removed, or the entity cannot
    /// keep its world transform under it. The write is also refused during a draw, once this entity is being
    /// removed, while an ancestor waits to join a scene, under a parent whose removal is landing, and under a parent a
    /// scene holds while this entity is idle in its pool. A tree that would draw in the world holding a <see cref="ClipRect"/> or a
    /// <see cref="ScrollContainer"/>, and a <see cref="ScreenEntity"/> whose anchor spans under a plain parent, are
    /// refused.
    /// </exception>
    public Entity? Parent
    {
        get => _parent;

        set
        {
            if (ReferenceEquals(value, _parent))
            {
                return;
            }

            if (LeavingScene is not null)
            {
                throw new InvalidOperationException(
                    $"The removal that takes this {GetType().Name} is already landing and would detach it. Reparent it before the step's removals land, or let the removal take it.");
            }

            if ((SceneOrNull ?? PendingScene) is { } scene)
            {
                Reparent(scene, value);
                return;
            }

            for (Entity? above = _parent; above is not null; above = above._parent)
            {
                if (above.PendingScene is not null)
                {
                    throw new InvalidOperationException(
                        $"A {GetType().Name} is under a {above.GetType().Name} queued to join a scene, and a parent write would leave it out. Write the parent before adding the root, or once the tree has joined.");
                }
            }

            if (value is not null)
            {
                RequireParentable(value);
                value.SceneOrNull?.Drawing.ThrowIfDrawing("parented an entity");
                if (value.SceneOrNull is { } joining)
                {
                    joining.RequireEnqueueable(this);
                    if (joining.IsDetaching(value))
                    {
                        throw TakenAlong(value);
                    }
                }
            }
            else
            {
                RequireRootable();
            }

            Link(value);
            Invalidate(previous: true);
            value?.SceneOrNull?.Enqueue(this);
        }
    }

    /// <summary>
    /// The entities this one places, in parenting order. The span is invalid once a child is added or
    /// removed.
    /// </summary>
    public ReadOnlySpan<Entity> Children
    {
        get
        {
            if (_firstChildHole >= 0)
            {
                CompactChildren();
            }

            return CollectionsMarshal.AsSpan(_children);
        }
    }

    /// <summary>
    /// How far this entity's renderers move with the camera, per axis, defaulting to one. One is
    /// world speed, zero is fixed to the screen, below one is further away and above one is nearer.
    /// </summary>
    /// <remarks>
    /// The root's factor applies to its whole subtree. The factor moves the drawing and its screen notifiers. Position,
    /// colliders and bounds stay in authored space. The camera's <see cref="Camera.ScrollCenter"/>
    /// anchors every layer.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Non-one factors are forbidden on children, screen-layer entities, and subtrees holding a component
    /// that answers at the authored position: a collider, a body or a <see cref="Tiles.TileMapCollider2D"/>.
    /// </exception>
    public Vector2 ScrollFactor
    {
        get => _root._scrollFactor;

        set
        {
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A scroll factor must be finite on both axes.");
            }

            if (value != Vector2.One)
            {
                RequireScrolledRoot("scroll factor", "Leave the factor at one.");
            }

            if (value != _scrollFactor)
            {
                _scrollFactor = value;
                ScrollTree(HasScroll);
            }
        }
    }

    /// <summary>
    /// Moves where this root's subtree draws, in world units, after the <see cref="ScrollFactor"/>,
    /// defaulting to zero.
    /// </summary>
    /// <remarks>
    /// The offset moves the drawing and its screen notifiers. Position, colliders and bounds stay in authored space. A positive
    /// offset moves the drawing as the same change of <see cref="Position"/> would, and a write cuts to the
    /// new place without interpolating. Move an ordinary root by its <see cref="Position"/>. The offset is for
    /// a root that cannot move, such as a <see cref="Tiles.TileMap"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// north.ScrollFactor = new Vector2(0.5f, 0.5f);
    /// north.ScrollOffset = new Vector2(0f, -64f);
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// A non-zero offset is refused wherever a <see cref="ScrollFactor"/> other than one is.
    /// </exception>
    public Vector2 ScrollOffset
    {
        get => _root._scrollOffset;

        set
        {
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A scroll offset must be finite on both axes.");
            }

            if (value != Vector2.Zero)
            {
                RequireScrolledRoot("scroll offset", "Leave the offset at zero.");
            }

            if (value != _scrollOffset)
            {
                _scrollOffset = value;
                ScrollTree(HasScroll);
            }
        }
    }

    // Whether the subtree draws apart from its authored place, by its root's scroll factor or offset.
    internal bool Scrolled => Marked(StepMarks.Scrolled);

    private bool HasScroll => _scrollFactor != Vector2.One || _scrollOffset != Vector2.Zero;

    /// <summary>The scene holding this entity, or the one it is leaving while its removal hooks run.</summary>
    /// <exception cref="InvalidOperationException">The entity is in no scene and is not running its removal hooks.</exception>
    public Scene Scene => SceneOrNull ?? LeavingScene ?? throw new InvalidOperationException(
        $"A {GetType().Name} is in no scene. Reach the scene from OnAddedToScene onward.");

    /// <summary>Whether a removal requested during this step will take this entity out of its scene when the step ends.</summary>
    /// <remarks>
    /// The entity keeps stepping and colliding until then. A removal of its parent counts. An entity queued to
    /// join this step counts too, and it joins and leaves at the same drain.
    /// </remarks>
    public bool IsRemovalPending
    {
        get
        {
            // A tree shares one scene. An entity queued to join, or under a root queued to join, finds it
            // through the first ancestor that holds or awaits one.
            for (Entity? above = this; above is not null; above = above._parent)
            {
                if ((above.SceneOrNull ?? above.PendingScene) is { } scene)
                {
                    return scene.IsRemovalPending(this);
                }
            }

            return false;
        }
    }

    /// <summary>The run of <see cref="Scene"/>, available from <see cref="OnAddedToScene"/> on.</summary>
    /// <exception cref="InvalidOperationException">
    /// This entity is in no scene and is not running its removal hooks, or the scene has not started.
    /// </exception>
    public Run Run => (SceneOrNull ?? LeavingScene) is { } scene
        ? scene.Run
        : throw new InvalidOperationException($"{GetType().Name} is in no scene and has no run yet. {Scenes.Scene.NoRunYet}");

    /// <summary>The run's deterministic random source, <see cref="Capsule.Run.Random"/>.</summary>
    public RandomSource Random => Run.Random;

    // This entity's index in its parent's child list, current once the parent's Children has been read.
    internal int ChildSlot => _childSlot;

    // The top of this entity's chain, itself for a root.
    internal Entity Root => _root;

    // The render layer, read from the root of the chain.
    internal RenderSpace Space => _root.OwnSpace;

    // The offset the layout adds to this entity's transform to reach its draw space. An entity with no screen
    // entity at or above it has none and makes no call.
    internal Vector2 SpaceOrigin => Laid ? ScreenEntity.OriginOf(this, previous: false) : Vector2.Zero;

    // SpaceOrigin as of the previous step, which a renderer interpolates from.
    internal Vector2 PreviousSpaceOrigin => Laid ? ScreenEntity.OriginOf(this, previous: true) : Vector2.Zero;

    // The render layer this entity draws on as a root.
    internal RenderSpace OwnSpace => OnScreen ? RenderSpace.Screen : RenderSpace.World;

    // Whether this entity's screen intent draws in the world's order, read from the root of the chain.
    internal bool InWorldOrder => _root.SortedWithWorld;

    // Set by ScreenEntity.SortsWithWorld, on a root alone.
    internal bool SortedWithWorld
    {
        get => (_traits & Traits.WorldOrder) != 0;
        set => _traits = value ? _traits | Traits.WorldOrder : _traits & ~Traits.WorldOrder;
    }

    // Whether the scene has joined this entity: components entered and OnAddedToScene run. A scene that
    // has not started holds an entity composed, with SceneOrNull set and nothing joined.
    internal bool Joined
    {
        get => (_traits & Traits.Joined) != 0;
        set => _traits = value ? _traits | Traits.Joined : _traits & ~Traits.Joined;
    }

    // The name the scene numbers, before its number.
    internal string RequestedName => _requestedName ?? TypeNames.GetOrAdd(GetType(), static type => type.Name);


    // Set by ScreenEntity alone.
    internal bool OnScreen
    {
        get => (_traits & Traits.Screen) != 0;
        init => _traits = value ? _traits | Traits.Screen | Traits.Laid : _traits & ~(Traits.Screen | Traits.Laid);
    }

    // Whether a screen entity places this entity: it is one, or one is above it. Kept by the walk that keeps
    // _root.
    internal bool Laid
    {
        get => (_traits & Traits.Laid) != 0;
        private set => _traits = value ? _traits | Traits.Laid : _traits & ~Traits.Laid;
    }

    // Set by a subclass holding world coordinates, where position changes are errors.
    internal bool Anchored
    {
        get => (_traits & Traits.Anchored) != 0;
        init => _traits = value ? _traits | Traits.Anchored : _traits & ~Traits.Anchored;
    }

    // A renderer here went to rest. Whatever moves this entity reaches it while its world transform is
    // fresh, and a write that can hide it walks down to it.
    internal void HoldRest() => _holdsRest = true;

    // Whether the entity stands where the previous step left it.
    internal bool Still
    {
        get
        {
            // Compared member by member, the place first, which is what a moving entity differs in.
            ref readonly Transform2D world = ref World;

            return world.Position == _previousWorld.Position && world.Rotation == _previousWorld.Rotation && world.Scale == _previousWorld.Scale;
        }
    }

    internal void WakeRenderers()
    {
        if (!_holdsRest)
        {
            return;
        }

        _holdsRest = false;
        foreach (Component component in _components)
        {
            (component as Renderer)?.Wake();
        }
    }

    // A notifier reads this bit each step without following the root or comparing both vectors.
    private void ScrollTree(bool scrolled)
    {
        Mark(StepMarks.Scrolled, scrolled);
        if (_holdsRest)
        {
            WakeRenderers();
        }

        foreach (Entity child in Children)
        {
            child.ScrollTree(scrolled);
        }
    }

    /// <summary>
    /// Advances this entity by one fixed step, before its components and its <see cref="Children"/>
    /// step. The scene steps in tree order, and a child sees the world position its parent just
    /// moved to.
    /// </summary>
    /// <remarks>
    /// An entity and its components step only after <see cref="OnStart"/> has run, and not while
    /// <see cref="StepMode"/> holds them.
    /// </remarks>
    protected internal virtual void OnStep(in StepContext context)
    {
    }

    /// <summary>
    /// Advances the entity after stepping and contact settlement, before the frame is built. Runs
    /// before this entity's components' late step and before the scene's
    /// <see cref="Scene.OnLateStep"/>.
    /// </summary>
    /// <remarks>The scene calls this only after <see cref="OnStart"/>.</remarks>
    protected internal virtual void OnLateStep(in StepContext context)
    {
    }

    /// <summary>
    /// Draws this entity's debug geometry. The engine draws the origin cross at
    /// <see cref="WorldPosition"/> before this call, and an override cannot lose it.
    /// </summary>
    protected internal virtual void OnDebugDraw()
    {
    }

    /// <summary>
    /// Fills this entity's panel section. The engine writes <see cref="Parent"/>,
    /// <see cref="Transform"/>, <see cref="WorldTransform"/>, <see cref="ZIndex"/>,
    /// <see cref="ScrollFactor"/>, <see cref="ScrollOffset"/>, <see cref="Visible"/>, <see cref="Tint"/>, <see cref="Flash"/>,
    /// <see cref="StepMode"/> and <c>Remove</c> before this call.
    /// </summary>
    /// <remarks>Components fill their sections after.</remarks>
    protected internal virtual void OnDebugPanel(DebugPanel panel)
    {
    }

    /// <summary>
    /// Runs once before the first step, after the peers added alongside this entity have attached.
    /// A parent starts before its children, and the batch starts together.
    /// </summary>
    /// <remarks>
    /// Components start after. An entity removed during this call never steps, and its components
    /// do not start. A component that removes it as it starts leaves the ones after it unstarted.
    /// <para>
    /// An entity in the scene when it starts runs this before the scene's first frame is built. One
    /// added later runs it before the first frame that draws it: at once outside a step, or as the step
    /// that added it ends.
    /// </para>
    /// </remarks>
    protected internal virtual void OnStart()
    {
    }

    /// <summary>
    /// Runs when the scene joins this entity, before children join. Peers may not exist yet.
    /// </summary>
    /// <remarks>
    /// A scene that has not started only composes what it is given. It joins everything composed as it
    /// starts, after its assets are preloaded and before any <see cref="OnStart"/>. <see cref="Run"/> is
    /// reachable here.
    /// </remarks>
    protected internal virtual void OnAddedToScene()
    {
    }

    /// <summary>
    /// Runs when the scene releases this entity, either on removal or when the scene stops.
    /// Descendants leave first, deepest first.
    /// </summary>
    /// <remarks>
    /// An entity that never joined runs none. That covers one removed before its scene started and one
    /// held by a scene released without starting. One that a component removed as it joined runs this without
    /// <see cref="OnAddedToScene"/>. The entity has left when it runs: <see cref="SceneOrNull"/> is
    /// null, and <see cref="Scene"/> and <see cref="Run"/> reach the scene it is leaving.
    /// </remarks>
    protected internal virtual void OnRemovedFromScene()
    {
    }

    /// <summary>Creates a sequence this entity steps, which stops as the entity leaves its scene.</summary>
    /// <remarks>
    /// It stops after <see cref="OnRemovedFromScene"/> returns, and the hook can read <see cref="Sequence.IsRunning"/>
    /// to undo what the routine set. A routine that removes its own entity outside a step runs on to its next wait
    /// and stops there. The binding outlasts the scene, and a pooled entity's next life starts the sequence again.
    /// </remarks>
    /// <example>
    /// <code>
    /// private readonly Sequence _beats;
    ///
    /// public Avatar() : base(Vector2.Zero) => _beats = CreateSequence();
    /// </code>
    /// </example>
    protected Sequence CreateSequence() => Bind(ref _sequences);

    // A sequence an owner of either kind binds. Each owner makes its few at construction.
    internal static Sequence Bind(ref List<Sequence>? sequences)
    {
        Sequence sequence = new();
        (sequences ??= []).Add(sequence);

        return sequence;
    }

    // An owner that rejoined from its own removal hook keeps its sequences for the new life.
    internal static void StopAll(List<Sequence>? sequences)
    {
        if (sequences is null)
        {
            return;
        }

        foreach (Sequence sequence in sequences)
        {
            sequence.StopWithOwner();
        }
    }

    /// <summary>
    /// Appends assets this entity declares beyond those its components own and its class's code names.
    /// Collection can run before <see cref="OnStart"/>.
    /// </summary>
    /// <inheritdoc cref="Component.CollectAssets" path="/remarks"/>
    protected internal virtual void CollectAssets(AssetCollection assets)
    {
    }

    internal void CollectAssetPreloads(AssetCollection assets)
    {
        Scene? scene = assets.GatheringScene as Scene;
        if (scene is not null && !scene.Pools.FirstCollected(this))
        {
            return;
        }

        scene?.ReserveName(RequestedName);

        IEntityPool? previous = scene?.Pools.EnterDeclaringPool(OwningSharedPool());
        try
        {
            assets.AddClassAssets(this);
            CollectAssets(assets);

            if (Material is { } own)
            {
                assets.Add(own);
            }

            foreach (Component component in Components)
            {
                assets.AddClassAssets(component);
                component.CollectAssets(assets);

                if (component is Renderer { Material: { } material })
                {
                    assets.Add(material);
                }
            }
        }
        finally
        {
            scene?.Pools.RestoreDeclaringPool(previous);
        }
    }

    // The scene's shared pool holding this entity or its nearest ancestor a shared pool holds, or null.
    private IEntityPool? OwningSharedPool()
    {
        for (Entity? entity = this; entity is not null; entity = entity._parent)
        {
            if (entity.Pool is { Shared: true } pool)
            {
                return pool;
            }
        }

        return null;
    }

    // Adjusts the movement-collider count on this entity and every ancestor.
    internal void TrackMovement(int delta)
    {
        for (Entity? entity = this; entity is not null; entity = entity._parent)
        {
            entity._movementTrackers += delta;
        }
    }

    // Starts the entity once. Rejoining a scene does not restart it or its components.
    internal void RunStart()
    {
        if (!_started)
        {
            _started = true;
            OnStart();
        }

        // A component tracks its own started flag. One attached during OnStart is not started twice.
        foreach (Component component in LiveComponents)
        {
            // Stop once a start removed the entity, because a component's start expects a scene to search.
            if (SceneOrNull?.Contains(this) != true)
            {
                return;
            }

            component.RunStart();
        }
    }

    internal void EnterScene()
    {
        foreach (Component component in LiveComponents)
        {
            // Stop once a component ended the join, because the rest have no scene to enter or have entered it.
            if (!Joining)
            {
                return;
            }

            component.EnterScene();
        }
    }

    internal void LeaveScene()
    {
        List<Exception>? failures = null;
        try
        {
            OnRemovedFromScene();
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }

        // A hook that added the entity back outside a step left it and its components in the scene.
        if (!Joined)
        {
            StopAll(_sequences);
            foreach (Component component in LiveComponents)
            {
                try
                {
                    component.LeaveScene();
                }
                catch (Exception exception)
                {
                    (failures ??= []).Add(exception);
                }
            }
        }

        Scenes.Scene.ThrowCleanupFailures(failures);
    }

    // Whether the scene's step walk visits this entity, and whether its late step walk does.
    internal bool Steps => _steppers > 0 || Marked(StepMarks.Itself);

    internal bool LateSteps => _lateSteppers > 0 || Marked(StepMarks.LateItself);

    // Follows a component that took the walks `was` and now takes `now`. Neither count passes the
    // number of attached components, which Add caps at MaxComponents.
    internal void CountSteppers(StepWalks was, StepWalks now)
    {
        bool steps = Steps;
        bool lateSteps = LateSteps;
        _steppers = (ushort)(_steppers + Change(was, now, StepWalks.Step));
        _lateSteppers = (ushort)(_lateSteppers + Change(was, now, StepWalks.Late));
        if (Joined && SceneOrNull is { } scene)
        {
            if (Steps != steps)
            {
                scene.StepList.Changed(this);
            }

            if (LateSteps != lateSteps)
            {
                scene.LateStepList.Changed(this);
            }
        }

        static int Change(StepWalks was, StepWalks now, StepWalks walk) =>
            ((now & walk) != 0 ? 1 : 0) - ((was & walk) != 0 ? 1 : 0);
    }

    // An entity that has not started or is held does not step, and neither do its components.
    internal void RunStep(in StepContext context)
    {
        if (!_started || Held)
        {
            return;
        }

        OnStep(context);

        if (_steppers == 0)
        {
            return;
        }

        foreach (Component component in LiveComponents)
        {
            component.RunStep(context);
        }
    }

    // Same rule as RunStep: an entity that has not started or is held takes no late step.
    internal void RunLateStep(in StepContext context)
    {
        if (!_started || Held)
        {
            return;
        }

        OnLateStep(context);

        if (_lateSteppers == 0)
        {
            return;
        }

        foreach (Component component in LiveComponents)
        {
            component.RunLateStep(context);
        }
    }

    internal void RunDebugDraw()
    {
        if (!_started)
        {
            return;
        }

        if (Space == RenderSpace.World)
        {
            DrawOrigin();
        }

        OnDebugDraw();

        foreach (Component component in LiveComponents)
        {
            component.RunDebugDraw();
        }
    }

    // Whether name ends as the scene numbers one: a space, then digits in parentheses.
    internal static bool EndsInNumber(string name)
    {
        ReadOnlySpan<char> text = name;
        int open = text.LastIndexOf(" (", StringComparison.Ordinal);

        return open >= 0
            && text.Length > open + 3
            && text[^1] == ')'
            && !text[(open + 2)..^1].ContainsAnyExceptInRange('0', '9');
    }

    // The engine writes its own rows before any hook runs, and an override cannot lose them. Hooks
    // follow the same started-only rule as RunStep. Every component gets a heading whether or not it
    // has started, and the panel always lists the entity's components.
    internal void RunDebugPanel(DebugPanel panel)
    {
        panel.Section("Entity");
        if (_parent is not null)
        {
            panel.Field("Parent", _parent);
        }

        panel.Field("Transform", _local);
        if (_parent is not null)
        {
            panel.Field("World Transform", World);
        }

        panel.Field("ZIndex", ZIndex);
        if (_parent is not null)
        {
            panel.Toggle("ZIndexIsAbsolute", ZIndexIsAbsolute, value => ZIndexIsAbsolute = value);
        }

        panel.Field("ScrollFactor", ScrollFactor);
        panel.Field("ScrollOffset", ScrollOffset);
        panel.Toggle("Visible", Visible, value => Visible = value);
        panel.Field("Tint", Tint);
        panel.Field("Flash", Flash);
        panel.Field("StepMode", StepMode);
        panel.Command("Remove", () => SceneOrNull?.Remove(this));

        if (_started)
        {
            OnDebugPanel(panel);
        }

        foreach (Component component in LiveComponents)
        {
            panel.Section(component.GetType().Name);
            component.RunDebugPanel(panel);
        }
    }

    // Draws a cross at the entity's world position on the Origins channel, carrying this step's
    // motion. The driver calls it, and an override cannot lose it.
    private void DrawOrigin()
    {
        Vector2 position = World.Position;
        Vector2 motion = position - _previousWorld.Position;
        DebugDraw.Line(DebugDraw.Origins, position - new Vector2(OriginArm, 0f), position + new Vector2(OriginArm, 0f), null, motion);
        DebugDraw.Line(DebugDraw.Origins, position - new Vector2(0f, OriginArm), position + new Vector2(0f, OriginArm), null, motion);
    }

    [Flags]
    internal enum StepMarks : ushort
    {
        None = 0,

        // Whether the class overrides OnStep and OnLateStep, in the bits of StepWalks the constructor copies.
        Itself = (ushort)StepWalks.Step,
        LateItself = (ushort)StepWalks.Late,
        AwaitsSave = 4,

        // The marks of the step list, then the late step list.
        Listed = 8,
        Queued = 16,
        Ahead = 32,
        LateListed = 64,
        LateQueued = 128,
        LateAhead = 256,

        // Whether the running preload collection has reached the entity.
        Collected = 512,

        RemovalQueued = 1024,
        OffScreen = 2048,
        HeldOffScreen = 4096,
        Scrolled = 8192,
        Joining = 16384,
    }

    [Flags]
    private enum Traits : byte
    {
        None = 0,
        Anchored = 1,
        Screen = 2,
        Laid = 4,
        AwaitsSlot = 8,
        Joined = 16,
        ClipFresh = 32,
        WorldOrder = 64,
    }
}
