using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Capsule.Physics.Internal;

namespace Capsule.Physics;

/// <summary>
/// Every collider a game can hit, and the queries and sweeps that ask about them.
/// </summary>
/// <remarks>
/// A world detects collision only, with no dynamics and no solver. A scene's colliders and its
/// <c>TileMapCollider2D</c> register in it. A world is single-threaded, and a query allocates nothing
/// once its mask has been used in the world. The same colliders under the same handles give the same
/// results in the same order.
/// <para>
/// A world accepts only the handles and layers it issued. A query matches by the mask it is given, never
/// by what a collider detects.
/// </para>
/// </remarks>
public sealed partial class CollisionWorld2D
{
    /// <summary>
    /// The name of the layer every world interns at creation, at index 0.
    /// </summary>
    public const string DefaultLayerName = "default";

    /// <summary>How many distinct layers one world may intern.</summary>
    public const int MaxLayers = 64;

    // How many colliders the slot table and the shove gather hold before either first grows.
    private const int StartingSlots = 16;

    // Worlds are numbered from one. A default handle or layer carries world zero and belongs to no
    // world. The interlock covers test hosts that build worlds on several threads.
    private static int WorldsCreated;

    private readonly int _id = Interlocked.Increment(ref WorldsCreated);
    // Sized for every layer a world can intern. Interning never grows them.
    private readonly Dictionary<string, int> _layerIndices = new(MaxLayers, StringComparer.Ordinal);
    private readonly List<string> _layerNames = new(MaxLayers);
    private readonly List<CollisionGrid2D> _grids = [];
    private readonly List<int> _freeSlots = [];
    private readonly DynamicTree2D _tree = new();

    // The slots the last SlotsNear query met. It is sized with the slot table, which no gather outgrows.
    private readonly List<int> _near = new(StartingSlots);

    private ColliderSlot[] _slots = new ColliderSlot[StartingSlots];
    private int _slotsUsed;

    // What each CollisionMask resolved to here, indexed by the mask's id. A resolved entry stays
    // right because interned layers never move. It starts with room for every mask already queried.
    // A later scene then resolves those masks without growing it during play.
    private CollisionFilter?[] _masks = new CollisionFilter?[CollisionMask.QueryMaskCount];

    // How many masks this world's table has room for.
    internal int MaskTableLength => _masks.Length;

    // The slot a MovePast sweep passes through, or -1. Only one sweep runs at a time.
    private int _passThrough = -1;

    // The running sweep's hits within FractionBand of its nearest so far, in the order they arrived.
    // Each sweep starts it empty. A band that outgrows it is written by a second walk instead.
    private readonly BandHit[] _band = new BandHit[32];
    private int _bandCount;

    // How many colliders and collision grids the world holds.
    internal int ColliderCount { get; private set; }

    // How many grid cells this world's queries have reached since the last ResetDiagnostics, empty
    // ones included. No query result depends on it.
    internal long GridCellsTested { get; private set; }

    // A world holding nothing, with only DefaultLayerName interned.
    internal CollisionWorld2D() => Layer(DefaultLayerName);

    // How many distinct layers have been interned, DefaultLayerName included.
    internal int LayerCount => _layerIndices.Count;

    // The collision grids the world holds, in slot order. Every grid walk visits them in this order.
    internal ReadOnlySpan<CollisionGrid2D> Grids => CollectionsMarshal.AsSpan(_grids);

    // The layer `name` interned to, interning it the first time it is seen. The same order of names gives the
    // same indices. A world that already holds MaxLayers throws.
    internal CollisionLayer Layer(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (_layerIndices.TryGetValue(name, out int index))
        {
            return new CollisionLayer(_id, index);
        }

        if (_layerNames.Count == MaxLayers)
        {
            throw new InvalidOperationException($"The world already holds its {MaxLayers} layers and cannot add '{name}'. Reuse an existing layer.");
        }

        CollisionLayer layer = new(_id, _layerNames.Count);
        _layerIndices.Add(name, _layerNames.Count);
        _layerNames.Add(name);

        return layer;
    }

    /// <summary>The name <paramref name="layer"/> was interned under.</summary>
    /// <exception cref="ArgumentException">The layer was interned by no world, or by another one.</exception>
    public string NameOf(CollisionLayer layer)
    {
        RequireOwn(layer);

        return _layerNames[layer.Index];
    }

    // The filter a mask stands for in this world. The first call per mask interns its names and
    // stores the result. Later calls read it back by index. Every query validates its other arguments
    // first. A refused query then interns nothing. A mask that outgrows the room left throws partway
    // and may leave its earlier names interned.
    internal CollisionFilter Resolve(CollisionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);

        // A mask with no names needs no slot in the table.
        if (mask.Names.IsEmpty)
        {
            return CollisionFilter.None;
        }

        int id = mask.Id;
        if (id < _masks.Length && _masks[id] is { } resolved)
        {
            return resolved;
        }

        // Intern before growing the table. A name the world has no room for leaves the table as it was.
        CollisionFilter filter = Intern(mask.Names);
        if (id >= _masks.Length)
        {
            Array.Resize(ref _masks, Math.Max(id + 1, _masks.Length * 2));
        }

        _masks[id] = filter;

        return filter;
    }

    // Resolves layer names to a filter of this world, interning each name as it goes. A name the
    // world has no room for throws here. Queries, Collider2D.Detects and KinematicBody2D's masks all
    // resolve names through this.
    internal CollisionFilter Intern(params ReadOnlySpan<string> names)
    {
        CollisionFilter filter = CollisionFilter.None;
        foreach (string name in names)
        {
            filter |= CollisionFilter.Of(Layer(name));
        }

        return filter;
    }

    // Adds a collider at position, with shape held in the collider's own space. UserDataOf returns
    // userData.
    internal ColliderHandle Add(
        in Shape2D shape,
        Vector2 position,
        CollisionLayer layer,
        object? userData = null)
    {
        Shape2D.RequireBuilt(shape, nameof(shape));
        Guard.Finite(position, nameof(position));
        RequireOwn(layer);

        // Placed before the slot is claimed. A shape that cannot be positioned leaves the world
        // unchanged.
        Shape2D placed = shape.Translated(position);

        int index = AllocateSlot();
        ref ColliderSlot slot = ref _slots[index];
        slot.Local = shape;
        slot.Position = position;
        slot.World = placed;
        slot.Layer = layer;
        slot.UserData = userData;
        slot.Grid = null;
        slot.OneWay = false;
        slot.SolidSides = false;
        slot.ProxyId = _tree.CreateProxy(slot.World.Bounds, index, CollisionFilter.Of(layer).Bits);
        NoteMoved(index);

        return HandleAt(index);
    }

    // Removes a collider. A handle to it reads as absent afterwards.
    internal void Remove(ColliderHandle handle)
    {
        int index = RequireSlot(handle);
        ref ColliderSlot slot = ref _slots[index];

        if (slot.Grid is { } grid)
        {
            _grids.Remove(grid);
        }
        else
        {
            SetContactFilter(handle, CollisionFilter.None);
            _tree.DestroyProxy(slot.ProxyId);
        }

        slot.InUse = false;
        slot.UserData = null;
        slot.Grid = null;
        _freeSlots.Add(index);
        ColliderCount--;
    }

    internal void Remove(CollisionGrid2D grid)
    {
        ArgumentNullException.ThrowIfNull(grid);

        Remove(grid.Handle);
    }

    // Sizes the slot table, the shove gather and the tree for colliders held at once, the grid list
    // for grids held at once, and the candidate lists for colliders reporting contacts at once. Adding,
    // moving and removing up to that many then allocates nothing until a collider gathers more contact
    // candidates than its list holds. Never shrinks.
    internal void Reserve(int colliders, int grids, int reporters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(colliders);
        ArgumentOutOfRangeException.ThrowIfNegative(grids);
        ArgumentOutOfRangeException.ThrowIfNegative(reporters);

        _grids.EnsureCapacity(grids);
        if (colliders > _slots.Length)
        {
            Array.Resize(ref _slots, colliders);
        }

        while (_lentLists + _spareLists.Count < reporters)
        {
            _spareLists.Push(new ColliderHandle[StartingCandidates]);
        }

        _freeSlots.EnsureCapacity(_slots.Length);
        _near.EnsureCapacity(_slots.Length);
        _moved.EnsureCapacity(colliders);
        _appended.EnsureCapacity(colliders);
        _tree.Reserve(colliders);
    }

    // Whether the handle still names a live collider of this world.
    internal bool Contains(ColliderHandle handle)
    {
        RequireOwn(handle, nameof(handle));

        return TryIndexOf(handle, out _);
    }

    // Places a collider's shape origin at position without a sweep.
    internal void SetPosition(ColliderHandle handle, Vector2 position)
    {
        Guard.Finite(position, nameof(position));

        int index = RequireShapeSlot(handle);
        ref ColliderSlot slot = ref _slots[index];

        if (slot.Position == position)
        {
            return;
        }

        // Translated before the slot is written. A rejected position leaves the collider where it was,
        // with no stale proxy.
        Shape2D placed = slot.Local.Translated(position);
        Vector2 displacement = position - slot.Position;
        Guard.Finite(displacement, nameof(position));

        slot.Position = position;
        slot.World = placed;
        if (_tree.MoveProxy(slot.ProxyId, placed.Bounds, displacement))
        {
            NoteMoved(index);
        }
    }

    // Replaces a collider's shape, keeping its position.
    internal void SetShape(ColliderHandle handle, in Shape2D shape)
    {
        Shape2D.RequireBuilt(shape, nameof(shape));

        int index = RequireShapeSlot(handle);
        ref ColliderSlot slot = ref _slots[index];

        // Same order as SetPosition. Nothing is written until the placed shape is known good.
        Shape2D placed = shape.Translated(slot.Position);
        slot.Local = shape;
        slot.World = placed;
        if (_tree.MoveProxy(slot.ProxyId, placed.Bounds, Vector2.Zero))
        {
            NoteMoved(index);
        }
    }

    // Sets whether a collider blocks only a mover landing on it from above.
    internal void SetOneWay(ColliderHandle handle, bool oneWay) => _slots[RequireShapeSlot(handle)].OneWay = oneWay;

    // Sets whether a one-way collider also blocks from the sides. Readers consult it only under one-way.
    internal void SetSolidSides(ColliderHandle handle, bool solidSides) => _slots[RequireShapeSlot(handle)].SolidSides = solidSides;

    // Whether a target's top blocks only from above, solid sides or not.
    internal bool IsOneWay(in CollisionTarget target)
    {
        ref ColliderSlot slot = ref _slots[RequireSlot(target.Collider)];
        return slot.Grid is { } grid ? (grid.StateAt(target.CellX, target.CellY) & CellState2D.OneWay) != 0 : slot.OneWay;
    }

    // Whether a target blocks only from above, as a one-way collider or cell without solid sides does.
    // No query meets its sides.
    internal bool IsTopOnly(in CollisionTarget target)
    {
        ref ColliderSlot slot = ref _slots[RequireSlot(target.Collider)];
        if (slot.Grid is { } grid)
        {
            return (grid.StateAt(target.CellX, target.CellY) & (CellState2D.OneWay | CellState2D.SolidSides)) == CellState2D.OneWay;
        }

        return slot.OneWay && !slot.SolidSides;
    }

    // Replaces the layer a collider is on.
    internal void SetLayer(ColliderHandle handle, CollisionLayer layer)
    {
        RequireOwn(layer);

        // A grid has no single layer to write. Its cells carry the layers their profiles named, and
        // tile queries read those.
        int index = RequireShapeSlot(handle);
        CountDetector(_slots[index].ContactFilter, _slots[index].Layer, -1);
        _slots[index].Layer = layer;
        _tree.SetProxyMask(_slots[index].ProxyId, CollisionFilter.Of(layer).Bits);
        CountDetector(_slots[index].ContactFilter, layer, 1);

        NoteMoved(index);
    }

    // Where a collider's shape origin sits.
    internal Vector2 PositionOf(ColliderHandle handle) => _slots[RequireShapeSlot(handle)].Position;

    // A collider's shape in world space, its local shape translated by its position.
    internal Shape2D WorldShapeOf(ColliderHandle handle) => _slots[RequireShapeSlot(handle)].World;

    /// <summary>A collider's shape, in its own space.</summary>
    /// <exception cref="ArgumentException">The handle names no live collider, or names a grid.</exception>
    public Shape2D ShapeOf(ColliderHandle handle) => _slots[RequireShapeSlot(handle)].Local;

    /// <summary>
    /// The layer a collider is on. A grid's cells carry the layers of the profiles they were painted
    /// from, and a query reports a cell's layer in its <see cref="CollisionTarget"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The handle names no live collider, or names a grid.</exception>
    public CollisionLayer LayerOf(ColliderHandle handle) => _slots[RequireShapeSlot(handle)].Layer;

    // Whatever the caller attached to a collider or grid when it was added. Throws for a handle that
    // names nothing live.
    internal object? UserDataOf(ColliderHandle handle) => _slots[RequireSlot(handle)].UserData;

    // The collision grid a handle names, or null when it names a shape collider or nothing live. The
    // per-collider accessors describe a single shape and refuse a grid's handle.
    internal CollisionGrid2D? GridOf(ColliderHandle handle)
    {
        RequireOwn(handle, nameof(handle));

        return TryIndexOf(handle, out int index) ? _slots[index].Grid : null;
    }

    // Whatever was attached to a live collider or grid, or null when the handle names nothing live.
    internal object? UserDataOrNull(ColliderHandle handle)
    {
        RequireOwn(handle, nameof(handle));

        return TryIndexOf(handle, out int index) ? _slots[index].UserData : null;
    }

    // Adds a grid anchored at the world origin whose cell collides as profile lookup[(value * stride) + variant].
    // The grid reads cells without copying them. A caller that writes a cell then calls the grid's Refresh.
    internal CollisionGrid2D AddGrid(
        int cellSize,
        CellBlocks cells,
        int[] lookup,
        int stride,
        ReadOnlySpan<CellProfile2D> profiles,
        object? userData = null)
    {
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);

        if (profiles.Length == 0)
        {
            throw new ArgumentException("profiles is empty. Supply at least one profile for the cells to index.", nameof(profiles));
        }

        for (int index = 0; index < profiles.Length; index++)
        {
            CellProfile2D profile = profiles[index];

            if (profile.Layer is { } layer)
            {
                RequireOwn(layer);
            }
            else if (profile.Shape is not null || profile.OneWay)
            {
                throw new ArgumentException(
                    $"profiles[{index}] declares a shape or one-way but no layer. Give it a layer, or drop both.",
                    nameof(profiles));
            }

            if (profile.SolidSides && !profile.OneWay)
            {
                throw new ArgumentException(
                    $"profiles[{index}] declares solid sides but is not one-way. Make it one-way, or drop solid sides.",
                    nameof(profiles));
            }

            if (profile.Shape is { } shape)
            {
                RequireCellShape(shape, cellSize, index);
            }
        }

        if (lookup.Length % stride != 0)
        {
            throw new ArgumentException($"lookup has {lookup.Length} entries, which is not a whole number of rows of {stride}.", nameof(lookup));
        }

        for (int index = 0; index < lookup.Length; index++)
        {
            if ((uint)lookup[index] >= (uint)profiles.Length)
            {
                throw new ArgumentException(
                    $"lookup[{index}] is {lookup[index]}, which is not a profile index (0..{profiles.Length - 1}).",
                    nameof(lookup));
            }
        }

        RequireLookedUp(cells, lookup.Length / stride, stride);

        // The grid keeps one state per cell in a single array.
        if ((long)cells.Width * cells.Height > Array.MaxLength)
        {
            throw new ArgumentException(
                $"cells is {cells.Width} by {cells.Height}, more than the {Array.MaxLength} cells one grid holds. Split it into smaller grids.",
                nameof(cells));
        }

        int slotIndex = AllocateSlot();
        ref ColliderSlot slot = ref _slots[slotIndex];
        slot.ProxyId = DynamicTree2D.NullNode;
        slot.Layer = Layer(DefaultLayerName);
        slot.UserData = userData;

        CollisionGrid2D grid = new(
            HandleAt(slotIndex),
            cellSize,
            cells,
            lookup,
            stride,
            profiles);

        slot.Grid = grid;

        // Kept in slot order, which a ray or sweep tie between two grids also follows. A grid may
        // take a slot freed below the ones in use.
        int at = _grids.Count;
        while (at > 0 && _grids[at - 1].Handle.Index > slotIndex)
        {
            at--;
        }

        _grids.Insert(at, grid);

        return grid;
    }

    /// <summary>
    /// The first thing a ray from <paramref name="origin"/> meets within <paramref name="distance"/>
    /// world units, passing through <paramref name="ignore"/>, typically the caster's own collider.
    /// Any non-zero <paramref name="direction"/> works.
    /// </summary>
    /// <remarks>A ray running exactly along any edge of a box or a solid tile hits it.</remarks>
    /// <returns>Whether the ray met anything. <paramref name="hit"/> is the nearest when it did.</returns>
    /// <exception cref="ArgumentException"><paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public bool Raycast(
        Vector2 origin,
        Vector2 direction,
        float distance,
        CollisionMask mask,
        out RayHit2D hit,
        ColliderHandle ignore = default)
    {
        Vector2 unit = RequireRayQuery(origin, direction, distance, ignore);

        return RaycastWalk(origin, unit, distance, Resolve(mask), ignore, out hit);
    }

    internal bool Raycast(
        Vector2 origin,
        Vector2 direction,
        float distance,
        CollisionFilter filter,
        out RayHit2D hit,
        ColliderHandle ignore = default)
    {
        Vector2 unit = RequireRayQuery(origin, direction, distance, ignore);

        return RaycastWalk(origin, unit, distance, filter, ignore, out hit);
    }

    // The nearest-hit ray walk, for a caller that has validated every argument.
    private bool RaycastWalk(Vector2 origin, Vector2 unit, float distance, CollisionFilter filter, ColliderHandle ignore, out RayHit2D hit)
    {
        hit = default;

        return RaycastAllWalk(origin, unit, distance, filter, new Span<RayHit2D>(ref hit), ignore) != 0;
    }

    // The nearest hit on the segment from one point to another, for a caller that has validated the filter: a
    // particle's move in one step. Most such moves stay inside one empty cell, clear of every collider's
    // box, and skip the walk.
    internal bool SegmentCast(Vector2 from, Vector2 to, CollisionFilter filter, out RayHit2D hit)
    {
        hit = default;
        Vector2 move = to - from;
        float distance = move.Length();

        return distance > 0f && MayMeet(from, to, filter) && RaycastWalk(from, move / distance, distance, filter, default, out hit);
    }

    // Whether a segment could meet anything: a collider on the filter's layers whose box it reaches, or a
    // grid cell other than one empty cell holding the whole segment. A segment along the cell's left or top
    // line touches the cell beyond it too.
    private bool MayMeet(Vector2 from, Vector2 to, CollisionFilter filter)
    {
        if (_tree.Holds(filter.Bits) && _tree.Overlaps(new Aabb2D(Vector2.Min(from, to), Vector2.Max(from, to)), filter.Bits))
        {
            return true;
        }

        foreach (CollisionGrid2D grid in Grids)
        {
            if ((filter & grid.Layers).IsEmpty)
            {
                continue;
            }

            int size = grid.CellSize;
            int x = CollisionGrid2D.FloorDiv(from.X, size);
            int y = CollisionGrid2D.FloorDiv(from.Y, size);
            if (x != CollisionGrid2D.FloorDiv(to.X, size)
                || y != CollisionGrid2D.FloorDiv(to.Y, size)
                || grid.StateAt(x, y) != CellState2D.None
                || (from.X == to.X && from.X == x * size)
                || (from.Y == to.Y && from.Y == y * size))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The nearest things a ray meets, cast as
    /// <see cref="Raycast(Vector2, Vector2, float, CollisionMask, out RayHit2D, ColliderHandle)"/>
    /// casts it and written into <paramref name="hits"/> nearest first. A span of <c>n</c> receives
    /// the <c>n</c> nearest hits.
    /// </summary>
    /// <returns>How many hits were written, at most the length of <paramref name="hits"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public int RaycastAll(
        Vector2 origin,
        Vector2 direction,
        float distance,
        CollisionMask mask,
        Span<RayHit2D> hits,
        ColliderHandle ignore = default)
    {
        Vector2 unit = RequireRayQuery(origin, direction, distance, ignore);

        return RaycastAllWalk(origin, unit, distance, Resolve(mask), hits, ignore);
    }

    internal int RaycastAll(
        Vector2 origin,
        Vector2 direction,
        float distance,
        CollisionFilter filter,
        Span<RayHit2D> hits,
        ColliderHandle ignore = default)
    {
        Vector2 unit = RequireRayQuery(origin, direction, distance, ignore);

        return RaycastAllWalk(origin, unit, distance, filter, hits, ignore);
    }

    /// <summary>
    /// Where <paramref name="shape"/>, held in its own space and starting at <paramref name="origin"/>,
    /// first meets something when swept <paramref name="translation"/> world units, passing through
    /// <paramref name="ignore"/>.
    /// </summary>
    /// <remarks>
    /// A shape starting more than <see cref="CollisionTolerance.ContactSkin"/> inside something reports
    /// it at fraction 0 whatever the translation. The normal is then the shortest way out, and the point
    /// is the shape's centre clamped to the bounds of what it is inside. A shape merely touching
    /// something reports it at fraction 0 only when the sweep drives into it. A one-way surface never
    /// reports a shape that starts inside it.
    /// </remarks>
    /// <returns>Whether the sweep met anything. <paramref name="hit"/> is the nearest when it did.</returns>
    /// <exception cref="ArgumentException">The shape is a default <see cref="Shape2D"/>, or <paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public bool ShapeCast(
        in Shape2D shape,
        Vector2 origin,
        Vector2 translation,
        CollisionMask mask,
        out ShapeCastHit2D hit,
        ColliderHandle ignore = default)
    {
        RequireCastQuery(shape, origin, translation, ignore);

        return ShapeCastSweep(shape, origin, translation, Resolve(mask), ignore, true, out hit);
    }

    internal bool ShapeCast(
        in Shape2D shape,
        Vector2 origin,
        Vector2 translation,
        CollisionFilter filter,
        out ShapeCastHit2D hit,
        ColliderHandle ignore = default)
    {
        RequireCastQuery(shape, origin, translation, ignore);

        return ShapeCastSweep(shape, origin, translation, filter, ignore, true, out hit);
    }

    // A body's probe, which sweeps a shape placed in world space and passes what it starts inside as
    // the body's own moves do.
    internal bool Probe(in Shape2D shape, Vector2 translation, CollisionFilter filter, out ShapeCastHit2D hit, ColliderHandle ignore) =>
        ShapeCastSweep(shape, Vector2.Zero, translation, filter, ignore, false, out hit);

    // The sweep, for a caller that has validated every argument.
    private bool ShapeCastSweep(
        in Shape2D shape,
        Vector2 origin,
        Vector2 translation,
        CollisionFilter filter,
        ColliderHandle ignore,
        bool reportsInside,
        out ShapeCastHit2D hit)
    {
        hit = default;
        Shape2D moving = shape.Translated(origin);
        CastAccumulator accumulator = new() { ReportsInside = reportsInside };
        Cast(moving, translation, filter, ignore, default, false, ref accumulator);

        if (!accumulator.Hit)
        {
            return false;
        }

        hit = new ShapeCastHit2D(accumulator.Target, accumulator.Point, accumulator.Normal, accumulator.Fraction);

        return true;
    }

    /// <summary>
    /// Everything a shape at <paramref name="origin"/> is inside or touching.
    /// </summary>
    /// <remarks>
    /// Grid cells come first, grid by grid in slot order and row-major within each grid. Colliders follow
    /// in slot order. A collider or grid added after a removal may take the freed slot.
    /// </remarks>
    /// <returns>
    /// How many overlaps were written, at most the span's length. The span holds the first that fit, in
    /// that order, and a full span means there may have been more.
    /// </returns>
    /// <exception cref="ArgumentException">The shape is a default <see cref="Shape2D"/>, or <paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public int OverlapAll(
        in Shape2D shape,
        Vector2 origin,
        CollisionMask mask,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default)
    {
        RequireOverlapQuery(shape, origin, ignore);

        return FindContacts(shape.Translated(origin), Resolve(mask), 0f, ignore, contacts);
    }

    internal int OverlapAll(
        in Shape2D shape,
        Vector2 origin,
        CollisionFilter filter,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default)
    {
        RequireOverlapQuery(shape, origin, ignore);

        return FindContacts(shape.Translated(origin), filter, 0f, ignore, contacts);
    }

    /// <summary>
    /// Everything an axis-aligned box, already placed, is inside or touching. The box form of
    /// <see cref="OverlapAll(in Shape2D, Vector2, CollisionMask, Span{Contact2D}, ColliderHandle)"/>.
    /// </summary>
    /// <returns>How many overlaps were written, at most the span's length. A full span means there may have been more.</returns>
    /// <exception cref="ArgumentException">The box is one <see cref="Shape2D.Box(in Aabb2D)"/> refuses, or <paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public int OverlapBoxAll(
        in Aabb2D box,
        CollisionMask mask,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default) =>
        OverlapAll(Shape2D.Box(box), Vector2.Zero, mask, contacts, ignore);

    internal int OverlapBoxAll(
        in Aabb2D box,
        CollisionFilter filter,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default) =>
        OverlapAll(Shape2D.Box(box), Vector2.Zero, filter, contacts, ignore);

    /// <summary>
    /// Everything that contains <paramref name="point"/> or has it on an edge. The point form of
    /// <see cref="OverlapAll(in Shape2D, Vector2, CollisionMask, Span{Contact2D}, ColliderHandle)"/>.
    /// </summary>
    /// <returns>How many overlaps were written, at most the span's length. A full span means there may have been more.</returns>
    /// <exception cref="ArgumentException"><paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public int OverlapPointAll(
        Vector2 point,
        CollisionMask mask,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default)
    {
        RequirePointQuery(point, ignore);

        return FindContacts(Shape2D.OfPoint(point), Resolve(mask), 0f, ignore, contacts);
    }

    /// <summary>
    /// Everything a registered collider is touching, meaning anything within
    /// <see cref="CollisionTolerance.ContactSkin"/> of it that matches <paramref name="mask"/>.
    /// </summary>
    /// <remarks>
    /// The collider itself is excluded. Ordering matches
    /// <see cref="OverlapAll(in Shape2D, Vector2, CollisionMask, Span{Contact2D}, ColliderHandle)"/>.
    /// </remarks>
    /// <returns>How many overlaps were written, at most the span's length. A full span means there may have been more.</returns>
    /// <exception cref="ArgumentException">The handle names no live collider, or names a grid.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public int OverlapColliderAll(ColliderHandle handle, CollisionMask mask, Span<Contact2D> contacts)
    {
        int index = RequireShapeSlot(handle);

        return FindContacts(_slots[index].World, Resolve(mask), CollisionTolerance.ContactSkin, handle, contacts);
    }

    internal int OverlapColliderAll(ColliderHandle handle, CollisionFilter filter, Span<Contact2D> contacts)
    {
        int index = RequireShapeSlot(handle);

        return FindContacts(_slots[index].World, filter, CollisionTolerance.ContactSkin, handle, contacts);
    }

    // Whether two of this world's colliders are within the contact skin of each other, and where the
    // contact on the second one is. Collider2D.Overlaps wraps this and carries the documented contract.
    internal bool OverlapPair(ColliderHandle collider, ColliderHandle other, out Contact2D contact)
    {
        int index = RequireShapeSlot(collider);
        int otherIndex = RequireShapeSlot(other);
        contact = default;

        ref ColliderSlot target = ref _slots[otherIndex];
        if (index == otherIndex)
        {
            return false;
        }

        // The same measurement the overlap walk makes. A pair test and an overlap query describe a
        // contact identically.
        float separation = Narrowphase2D.Separation(_slots[index].World, target.World, out Vector2 normal, out Vector2 point);
        if (separation > CollisionTolerance.ContactSkin)
        {
            return false;
        }

        contact = new Contact2D(CollisionTarget.ForCollider(other, target.Layer), point, normal, Narrowphase2D.DepthOf(separation));

        return true;
    }

    // Orders two targets the way an overlap query writes them, which is the order a ray or sweep breaks
    // a tie in: tiles before colliders, then by slot, then by cell. A target that has left the world keeps
    // its place by slot and generation. A query never meets two generations of one slot, and the
    // generation orders only a remembered target against a live one.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int OverlapOrder(in CollisionTarget left, in CollisionTarget right)
    {
        if (left.IsGridCell != right.IsGridCell)
        {
            return left.IsGridCell ? -1 : 1;
        }

        if (left.Collider.Index != right.Collider.Index)
        {
            return left.Collider.Index.CompareTo(right.Collider.Index);
        }

        if (left.Collider.Generation != right.Collider.Generation)
        {
            return left.Collider.Generation.CompareTo(right.Collider.Generation);
        }

        return left.CellY != right.CellY ? left.CellY.CompareTo(right.CellY) : left.CellX.CompareTo(right.CellX);
    }

    /// <summary>
    /// Moves <paramref name="shape"/>, held in its own space and starting at <paramref name="origin"/>,
    /// as far along <paramref name="translation"/> world units as it can go.
    /// </summary>
    /// <remarks>
    /// The move stops a slop short of the first surface and slides the rest along it, in at most four
    /// sweeps, and tunnels through nothing at any speed. It passes through <paramref name="ignore"/>.
    /// Nothing in the world moves, and the caller adds <see cref="MoveResult2D.Translation"/> to its own
    /// position. <paramref name="contacts"/> may be empty. Pass by pass, it receives the nearest surface
    /// and every other within a ten-thousandth of the translation of it, grid cells first and then
    /// colliders in slot order.
    /// </remarks>
    /// <returns>How far the shape actually moved, whether anything stopped it, and how many surfaces it reached.</returns>
    /// <exception cref="ArgumentException">The shape is a default <see cref="Shape2D"/>, or <paramref name="ignore"/> names no live collider of this world.</exception>
    /// <exception cref="InvalidOperationException">The world has no room left to intern a name of the mask.</exception>
    public MoveResult2D Move(
        in Shape2D shape,
        Vector2 origin,
        Vector2 translation,
        CollisionMask mask,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default)
    {
        RequireCastQuery(shape, origin, translation, ignore);

        return Slide(shape, origin, translation, Resolve(mask), contacts, ignore);
    }

    internal MoveResult2D Move(
        in Shape2D shape,
        Vector2 origin,
        Vector2 translation,
        CollisionFilter filter,
        Span<Contact2D> contacts,
        ColliderHandle ignore = default)
    {
        RequireCastQuery(shape, origin, translation, ignore);

        return Slide(shape, origin, translation, filter, contacts, ignore);
    }

    // Zeroes GridCellsTested and PairProxiesVisited and changes nothing else.
    internal void ResetDiagnostics()
    {
        GridCellsTested = 0;
        PairProxiesVisited = 0;
    }

    private static Vector2 RequireRay(Vector2 origin, Vector2 direction, float distance)
    {
        Guard.Finite(origin, nameof(origin));
        Guard.Finite(distance, nameof(distance));
        ArgumentOutOfRangeException.ThrowIfNegative(distance);

        // Above this square the larger component's square, and so the length, keeps full precision. NaN
        // fails the range.
        float squared = direction.LengthSquared();
        if (squared is >= 1e-30f and <= float.MaxValue)
        {
            return direction / MathF.Sqrt(squared);
        }

        float larger = MathF.Max(MathF.Abs(direction.X), MathF.Abs(direction.Y));
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || larger == 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "Direction is zero or not finite. Pass a non-zero finite direction.");
        }

        // A component this large or small squares out of range. Dividing by the larger one first
        // keeps the length near 1.
        Vector2 scaled = new(direction.X / larger, direction.Y / larger);
        return scaled / scaled.Length();
    }

    // The checks each query's mask and filter forms share. A mask form resolves its mask only once they
    // pass, and a refused query then interns nothing.
    private Vector2 RequireRayQuery(Vector2 origin, Vector2 direction, float distance, ColliderHandle ignore)
    {
        Vector2 unit = RequireRay(origin, direction, distance);
        RequireIgnorable(ignore);

        return unit;
    }

    // A cast or move runs from the origin to origin + translation. Every position between is finite
    // once both ends are.
    private void RequireCastQuery(in Shape2D shape, Vector2 origin, Vector2 translation, ColliderHandle ignore)
    {
        Shape2D.RequireBuilt(shape, nameof(shape));
        Guard.Finite(origin, nameof(origin));
        Guard.Finite(translation, nameof(translation));
        Guard.Finite(origin + translation, nameof(translation));
        RequireIgnorable(ignore);
    }

    private void RequireOverlapQuery(in Shape2D shape, Vector2 origin, ColliderHandle ignore)
    {
        Shape2D.RequireBuilt(shape, nameof(shape));
        Guard.Finite(origin, nameof(origin));
        RequireIgnorable(ignore);
    }

    private void RequirePointQuery(Vector2 point, ColliderHandle ignore)
    {
        Guard.Finite(point, nameof(point));
        RequireIgnorable(ignore);
    }

    // Every cell names a lookup entry. A cell outside every block holds value 0 with variant 0, which an empty
    // lookup leaves unnamed too.
    private static void RequireLookedUp(CellBlocks cells, int values, int stride)
    {
        if (values == 0)
        {
            throw new ArgumentException($"lookup is empty. Give it at least one row of {stride} variants.", "lookup");
        }

        if (cells.TryFindBeyond(values, stride, out int x, out int y))
        {
            throw new ArgumentException(
                $"The cell at ({x}, {y}) is {cells.ValueAt(x, y)} with variant {cells.VariantAt(x, y)}, which names no lookup entry ({values} values of {stride} variants).",
                nameof(cells));
        }
    }

    // A grid cell's shape is a plain convex polygon inside its cell.
    private static void RequireCellShape(in Shape2D shape, int cellSize, int index)
    {
        if (shape.Kind is not (ShapeKind2D.Polygon or ShapeKind2D.Box) || shape.Radius != 0f)
        {
            throw new ArgumentException(
                $"profiles[{index}] has a {shape.Kind} shape of radius {shape.Radius}. Use a polygon with no radius.",
                "profiles");
        }

        if (shape.Bounds.Min.X < 0f || shape.Bounds.Min.Y < 0f || shape.Bounds.Max.X > cellSize || shape.Bounds.Max.Y > cellSize)
        {
            throw new ArgumentException(
                $"profiles[{index}] has a shape reaching outside its {cellSize}-unit cell. Keep every point within [0, {cellSize}].",
                "profiles");
        }
    }

    private ColliderHandle HandleAt(int index) => new(_id, index, _slots[index].Generation);

    private void RequireOwn(ColliderHandle handle, string parameterName)
    {
        if (!handle.IsNone && handle.World != _id)
        {
            throw new ArgumentException("The handle was issued by another collision world.", parameterName);
        }
    }

    // None means no ignore and always passes. Any other handle must name a live collider, since a
    // removed collider's index may since have been reissued.
    private void RequireIgnorable(ColliderHandle ignore)
    {
        if (!ignore.IsNone)
        {
            RequireSlot(ignore, nameof(ignore));
        }
    }

    private void RequireOwn(CollisionLayer layer)
    {
        if (layer.World != _id)
        {
            throw new ArgumentException("The layer was interned by another collision world, or by none.", nameof(layer));
        }
    }

    private int AllocateSlot()
    {
        int index;
        if (_freeSlots.Count > 0)
        {
            index = _freeSlots[^1];
            _freeSlots.RemoveAt(_freeSlots.Count - 1);
        }
        else
        {
            if (_slotsUsed == _slots.Length)
            {
                Array.Resize(ref _slots, _slots.Length * 2);
                _freeSlots.EnsureCapacity(_slots.Length);
                _near.EnsureCapacity(_slots.Length);
            }

            index = _slotsUsed++;
        }

        ref ColliderSlot slot = ref _slots[index];
        slot.Generation++;
        slot.InUse = true;
        ColliderCount++;

        return index;
    }

    private bool TryIndexOf(ColliderHandle handle, out int index)
    {
        index = handle.Index;

        return !handle.IsNone
            && (uint)index < (uint)_slotsUsed
            && _slots[index].InUse
            && _slots[index].Generation == handle.Generation;
    }

    private int RequireSlot(ColliderHandle handle, string parameterName = "handle")
    {
        RequireOwn(handle, parameterName);

        return TryIndexOf(handle, out int index)
            ? index
            : throw new ArgumentException(
                "Handle names no collider in this world. It was never added, or it has been removed.",
                parameterName);
    }

    private int RequireShapeSlot(ColliderHandle handle)
    {
        int index = RequireSlot(handle);

        return _slots[index].Grid is null
            ? index
            : throw new ArgumentException("Handle names a grid, which has no single shape or position.", nameof(handle));
    }

    private struct ColliderSlot
    {
        internal Shape2D Local;
        internal Shape2D World;
        internal Vector2 Position;
        internal CollisionLayer Layer;
        internal object? UserData;
        internal CollisionGrid2D? Grid;
        internal int ProxyId;
        internal int Generation;
        internal bool InUse;
        internal bool OneWay;
        internal bool SolidSides;

        // What this collider's settled contacts detect, and the colliders whose fat boxes are within
        // the skin of its own, sorted by slot, in a list held only while the filter is non-empty. Moved
        // marks the slot as listed in _moved. While FindNewPairs runs, AppendedCount unsorted candidates
        // follow the sorted ones, and outside it there are none.
        internal CollisionFilter ContactFilter;
        internal ColliderHandle[]? Candidates;
        internal int CandidateCount;
        internal int AppendedCount;
        internal bool Moved;
    }

    private struct CastAccumulator
    {
        // The translation's length, and how far below zero a normal's dot with the translation must
        // reach for the sweep to drive into it. Both are set once per cast.
        internal float Length;
        internal float Lean;

        // Whether a target the shape starts more than a skin inside reports at fraction 0. Only the
        // public cast sets it. A body's moves and probes pass such a target.
        internal bool ReportsInside;

        // The nearest hit, which is the band's primary.
        internal float Fraction;
        internal Vector2 Normal;
        internal Vector2 Point;
        internal CollisionTarget Target;
        internal bool Hit;

        // How many contacts the band holds, how many of them the caller's span had room for, and
        // where in the span the colliders after the last grid cell begin.
        internal int Found;
        internal int Written;
        internal int FirstCollider;

        // Whether the band outgrew the world's scratch, and whether this is the second walk, which
        // knows the primary and writes the band as it goes.
        internal bool Overflowed;
        internal bool Anchored;
    }

    private readonly record struct BandHit(float Fraction, Contact2D Contact);
}
