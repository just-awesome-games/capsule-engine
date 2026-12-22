using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Capsule.Diagnostics;
using Capsule.Scenes;
using Capsule.UI;

namespace Capsule.Rendering;

// A scene's draw pass and the cached draw order it walks. The pass refuses a change to the order while
// it runs, which keeps the order valid for the whole pass.
//
// A renderer standing still out of view goes to rest: it leaves the order for the scene's rest grid, and
// frames pass it by without reading it. It comes back into the order awake when the view reaches it or a
// write wakes it. A world standing still out of view then costs a frame nothing.
internal sealed class SceneDrawing
{
    // The widest span of bands a rebuild groups by counting. A wider one sorts by comparison.
    private const int MostCountedBands = 4096;

    // Whether a frame draws each renderer at rest into a view of its own and throws where the renderer
    // would have drawn. The engine's tests run with it on.
    private static readonly bool ChecksRests = AppContext.TryGetSwitch("Capsule.CheckRests", out bool on) && on;

    private readonly Scene _scene;

    // The view a renderer at rest is drawn into under ChecksRests.
    private FrameView? _restCheck;

    // The renderers at rest, and those taken back from the grid since the order was last read, which
    // rejoin it at that read.
    private readonly RestGrid _rests = new();
    private readonly List<Renderer> _returning = [];

    // The scroll factors renderers have gone to rest under, which each names by its place here. One under a
    // scroll offset rests under its factor with its reach moved by the offset, and an offset write wakes it.
    // A scene scrolls a handful of layers. Past RestGrid.Layers of them, a renderer under a new factor draws every
    // frame and never rests.
    private readonly List<Vector2> _restFactors = new(16);
    private List<Renderer> _renderers = [];
    private List<DrawKey> _keys = [];

    // Where a rebuild groups the order by band, and where a patch sorts its arrivals. Empty between reads.
    private List<Renderer> _spareRenderers = [];
    private List<DrawKey> _spareKeys = [];

    // How many keys a rebuild found in each band, then where each band starts.
    private int[] _bandStarts = [];

    // The entities that joined the tree since the order was last read. One that left again no longer
    // awaits the order, and one that left and came back is here twice.
    private readonly List<Entity> _arrived = [];

    // The lowest slot a leaving renderer nulled since the order was last read.
    private int? _firstVacated;

    // An entity left a Y-sorted order since it was last read. Its keys stand wherever their Y last put
    // them, and the next read looks for them.
    private bool _leftUnfound;
    private bool _renderersStale = true;
    private bool _drawing;

    // How many times the whole order was worked out from the tree, which a patch avoids.
    internal int Rebuilds { get; private set; }

    // Whether renderers in one band order by their root's Y. A change invalidates the order.
    internal bool YSort
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            ThrowIfDrawing("changed YSort");
            field = value;
            _renderersStale = true;
        }
    }

    internal SceneDrawing(Scene scene)
    {
        _scene = scene;
    }

    // Rewrites view from the scene as it stands, calling every visible renderer's Draw in draw order.
    // A change to the scene from inside Draw throws. A frame is then the same however often it is built.
    // A host's camera, when one is passed, frames it in place of the scene's. runs, when passed, is
    // rewritten with the entity that stored each run of the frame's world sprites.
    internal void DrawFrame(FrameView view, CameraView? camera = null, List<DrawRun>? runs = null)
    {
        Scene scene = _scene;
        runs?.Clear();
        view.Clear();
        CameraView framed = camera ?? scene.Camera.ToView();
        view.Camera = framed;
        view.Canvas = scene.Run.Canvas;
        view.ClearColor = scene.ClearColor;
        view.Ambient = scene.Ambient;
        view.PixelPerfect = scene.Run.PixelPerfect;
        view.IntegerScaling = scene.Run.Display.IntegerScaling;
        view.ShaderGlobals = scene.ShaderGlobals;

        // An unlit scene is the unlit root of every entity. No entity's own setting then opens a run.
        bool unlitWorld = scene.Unlit;
        view.UnlitWorld = unlitWorld;

        _drawing = true;
        try
        {
            RecallReached(view);
            ReadOnlySpan<Renderer> renderers = GetDrawOrder(scene.Entities);
            int filedOffers = _rests.Offers;
            ClipRect? clip = null;

            for (int index = 0; index < renderers.Length; index++)
            {
                Renderer renderer = renderers[index];
                if (!renderer.Visible)
                {
                    continue;
                }

                // The only place the render space, draw order, scroll factor and offset, tint, flash, lighting and material
                // are chosen.
                Entity entity = renderer.Entity!;
                if (entity.TryGetDrawStyle(out ColorRgba tint, out ColorRgba flash, out bool unlit))
                {
                    view.Space = entity.Space;
                    view.SortsWithWorld = entity.InWorldOrder;
                    view.Scroll(entity.ScrollFactor, entity.ScrollOffset);
                    view.Unlit = unlit || unlitWorld;
                    view.SetStyle(tint, flash);
                    view.Material = renderer.Material ?? entity.Material;

                    // A clip is per renderer state, and only screen space has one. A world renderer
                    // between two clipped ones leaves it alone, and a subtree computes its region once.
                    if (view.Space == RenderSpace.Screen && !ReferenceEquals(entity.NearestClip, clip))
                    {
                        clip = entity.NearestClip;
                        if (clip is null)
                        {
                            view.ClearClip();
                        }
                        else
                        {
                            view.BeginClip();
                            ClipRect.AddLevels(clip, view);
                            view.EndClip();
                        }
                    }

                    if (runs is not null && (runs.Count == 0 || !ReferenceEquals(runs[^1].Entity, entity)))
                    {
                        runs.Add(new DrawRun(entity, view.Sprites.Length, view.Polygons.Length));
                    }

                    // A renderer the frame keeps something of pays one comparison here.
                    if (renderer.MayRest)
                    {
                        DrawToRest(index, renderer, entity, view, framed.Size);
                    }
                    else
                    {
                        int stores = view.Stores;
                        renderer.Draw(view);
                        if (view.Stores == stores && entity.Still)
                        {
                            renderer.NoteDropped();
                        }
                    }
                }
            }

            // What rested before the walk counts as the frame dropping it.
            view.CountDropped(filedOffers);
            if (Development.IsSupported && ChecksRests)
            {
                CheckFiled(in framed, view.Canvas);
            }
        }
        finally
        {
            view.OpenOffer(open: false);
            view.Space = RenderSpace.World;
            view.SortsWithWorld = false;
            view.Scroll(Vector2.One, Vector2.Zero);
            view.Unlit = false;
            view.SetStyle(ColorRgba.White, default);
            view.Material = null;
            view.ClearClip();
            _drawing = false;
        }
    }

    // Draws a renderer the frame before dropped whole. Where it stands still in the world and the frame drops
    // all it offers again, it goes to rest, and the reach then holds until the entity moves, something hides
    // it or the renderer wakes itself. The frame keeps account of the offers of no other renderer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DrawToRest(int slot, Renderer renderer, Entity entity, FrameView view, Vector2 viewSize)
    {
        if (!entity.Still)
        {
            renderer.Draw(view);
            return;
        }

        int stores = view.Stores;
        int submitted = view.Submitted;
        view.OpenOffer(open: true);
        renderer.Draw(view);
        // A laid-out renderer never rests. Layout can move it while its entity stands still.
        if (view.TryCloseOffer(stores, out Rect reach) && entity.Space == RenderSpace.World && !entity.Laid
            && LayerOf(entity.ScrollFactor, _restFactors) is var layer and >= 0)
        {
            Rect drawn = reach.Translated(entity.ScrollOffset);
            _rests.File(renderer, in drawn, layer, view.Submitted - submitted, viewSize);
            _renderers[slot] = null!;
            _firstVacated = Math.Min(_firstVacated ?? slot, slot);
            entity.HoldRest();
        }
        else if (view.Stores != stores)
        {
            renderer.Wake();
        }

        view.OpenOffer(open: false);
    }

    // Takes back every renderer at rest that the view now reaches, and every one under a scroll factor the
    // view does not cull. An offer with no rect meets no region, but a view that culls nothing keeps it.
    private void RecallReached(FrameView view)
    {
        if (_rests.Count == 0)
        {
            return;
        }

        for (int layer = 0; layer < _restFactors.Count; layer++)
        {
            if (view.TryGetWorldCull(_restFactors[layer], out Rect region))
            {
                _rests.TakeReached(layer, in region, _returning);
            }
            else
            {
                _rests.TakeAll(_returning, layer);
            }
        }
    }

    // A renderer at rest woke, and rejoins the order at its next read.
    internal void Recall(Renderer renderer)
    {
        _rests.Take(renderer);
        _returning.Add(renderer);
    }

    // Draws every renderer at rest as the frame would have, under ChecksRests.
    private void CheckFiled(in CameraView framed, Vector2 canvas)
    {
        foreach (ref readonly RestGrid.Entry entry in _rests.Entries)
        {
            if (entry.Renderer is { } renderer)
            {
                CheckRest(renderer, entry.Offers, entry.Layer, in framed, canvas);
            }
        }
    }

    // A scroll factor's place among those renderers rest under, added where it is new, or -1 past RestGrid.Layers.
    private static int LayerOf(Vector2 scrollFactor, List<Vector2> factors)
    {
        int layer = factors.IndexOf(scrollFactor);
        if (layer < 0 && factors.Count < RestGrid.Layers)
        {
            layer = factors.Count;
            factors.Add(scrollFactor);
        }

        return layer;
    }

    // Draws a renderer at rest as the frame would have, and throws where it is not dropped whole.
    private void CheckRest(Renderer renderer, int offers, int layer, in CameraView framed, Vector2 canvas)
    {
        FrameView check = _restCheck ??= new FrameView();
        check.Clear();
        check.Camera = framed;
        check.Canvas = canvas;

        Entity entity = renderer.Entity!;
        bool shown = entity.TryGetDrawStyle(out _, out _, out _);
        check.Space = entity.Space;
        check.Scroll(entity.ScrollFactor, entity.ScrollOffset);
        if (shown)
        {
            renderer.Draw(check);
        }

        if (!shown || !renderer.Visible || check.Stores != 0 || check.Submitted != offers || entity.ScrollFactor != _restFactors[layer])
        {
            throw new InvalidOperationException(
                $"A {renderer.GetType().Name} on a {entity.GetType().Name} was left at rest, and drawn now it offers {check.Submitted} and the frame keeps {check.Stores}, where it rested on {offers} offered and none kept. A write that changes what it draws did not wake it.");
        }
    }

    // Guards every change that reaches the draw order. The draw pass holds no deferral queue.
    internal void ThrowIfDrawing(string change)
    {
        if (_drawing)
        {
            throw new InvalidOperationException(
                $"A Renderer.Draw {change} in a {_scene.GetType().Name}. Draw only writes the FrameView it is handed. Make the change in a Step or LateStep.");
        }
    }

    // The order brought up to date.
    private ReadOnlySpan<Renderer> GetDrawOrder(ReadOnlySpan<Entity> entities)
    {
        if (!_renderersStale)
        {
            // Departures and gaps close first. A re-sort moves slots, which would leave a gap's recorded place
            // stale, and the order then counts only what it holds.
            DropDeparted();
            if (_firstVacated is { } first)
            {
                CloseVacated(first);
            }

            // Most of the world coming back at once costs less to walk again than to sort and merge. Those coming
            // back still wait for a frame that drops them whole before they rest again.
            _renderersStale = _returning.Count > entities.Length / 2;
        }

        if (_renderersStale)
        {
            RebuildRenderers(entities);
        }
        else
        {
            if (YSort)
            {
                Resort();
            }

            if (_arrived.Count > 0 || _returning.Count > 0)
            {
                Patch();
            }
        }

        return CollectionsMarshal.AsSpan(_renderers);
    }

    // An entity's band or renderers are about to change. Its keys leave as they stand, and it enters the
    // order again as an arrival, read as it then stands. One still waiting to enter is read as it
    // enters anyway. A band also moves every descendant's, and the order rebuilds unless they all wait
    // to enter it too.
    internal void Changing(Entity entity, bool band)
    {
        if (_renderersStale)
        {
            return;
        }

        if (band && HoldsKeysBelow(entity))
        {
            _renderersStale = true;
            return;
        }

        if (entity.AwaitsDrawOrder)
        {
            return;
        }

        if (YSort)
        {
            _renderersStale = true;
            return;
        }

        Left(entity);
        entity.AwaitsDrawOrder = true;
        _arrived.Add(entity);
    }

    // A parent write is about to move the subtree from the entity through `last` in tree order. Each of
    // its entities takes a new label and perhaps a new band. Each leaves the order and arrives again,
    // which reaches every descendant without the rebuild a band change alone would need.
    internal void Moving(Entity entity, Entity last)
    {
        // A stale order rebuilds whole on its next read and reads no word of any entity.
        for (Entity at = entity; !_renderersStale; at = at.OrderNext!)
        {
            Changing(at, band: false);
            if (ReferenceEquals(at, last))
            {
                return;
            }
        }
    }

    // The entity joined the tree, and every entity already held kept its label.
    internal void Arrived(Entity entity)
    {
        if (!_renderersStale)
        {
            entity.AwaitsDrawOrder = true;
            _arrived.Add(entity);
        }
    }

    // The entity left, and every other entity kept its label. One still waiting holds no key to take out.
    // In a Y-sorted order a key's Y has moved since it was placed and a search cannot find it, and the
    // next read drops the keys of whatever left.
    internal void Left(Entity entity)
    {
        entity.WakeRenderers();
        bool awaited = entity.AwaitsDrawOrder;
        entity.AwaitsDrawOrder = false;
        if (_renderersStale)
        {
            return;
        }

        if (YSort)
        {
            _leftUnfound = true;
            return;
        }

        if (awaited)
        {
            return;
        }

        // A renderer at rest, or on its way back, holds no key.
        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        int ordinal = 0;
        foreach (Component component in entity.Components)
        {
            if (component is Renderer renderer)
            {
                int slot = keys.BinarySearch(new DrawKey(entity.DrawBand + renderer.ZIndex, entity.Order, ordinal++));
                if (slot >= 0)
                {
                    _renderers[slot] = null!;
                    _firstVacated = Math.Min(_firstVacated ?? slot, slot);
                }
            }
        }
    }

    // Whether a descendant of the entity may hold a key in the order: a child that waits for no read of
    // it, or one with children of its own, which this does not look under.
    private bool HoldsKeysBelow(Entity entity)
    {
        foreach (Entity child in entity.Children)
        {
            if (ReferenceEquals(child.SceneOrNull, _scene) && (!child.AwaitsDrawOrder || child.Children.Length > 0))
            {
                return true;
            }
        }

        return false;
    }

    // The tree spread its labels again and kept its order. Each key takes its entity's new label where
    // it stands.
    internal void Respaced()
    {
        if (_renderersStale)
        {
            return;
        }

        DropDeparted();
        if (_firstVacated is { } first)
        {
            CloseVacated(first);
        }

        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        ReadOnlySpan<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = keys[index] with { Order = renderers[index].Entity!.Order };
        }
    }

    // Sizes the order for renderers held at once and the entities that hold them. A read after pooled
    // entities attach or move then grows nothing, and the patch sorts their keys in the spare lists.
    internal void Reserve(int renderers, int entities)
    {
        _renderers.EnsureCapacity(renderers);
        _keys.EnsureCapacity(renderers);
        _spareRenderers.EnsureCapacity(renderers);
        _spareKeys.EnsureCapacity(renderers);
        _returning.EnsureCapacity(renderers);
        _rests.Reserve(renderers);
        _arrived.EnsureCapacity(entities);
    }

    internal void Clear()
    {
        // A renderer at rest names a scroll factor by its place in this scene's list.
        _rests.TakeAll(_returning);
        _returning.Clear();
        _renderers.Clear();
        _keys.Clear();
        _arrived.Clear();
        _firstVacated = null;
        _leftUnfound = false;
        _renderersStale = false;
    }

    // The walk runs in tree order. Each entity's band is its parent's already-summed band plus its own
    // ZIndex, or its own ZIndex alone where that is absolute.
    private void RebuildRenderers(ReadOnlySpan<Entity> entities)
    {
        // Renderers at rest stay in the grid and hold no key. Those coming back are awake, and the walk finds them.
        _returning.Clear();
        _renderers.Clear();
        _keys.Clear();
        _arrived.Clear();
        _firstVacated = null;
        _leftUnfound = false;
        Rebuilds++;

        bool ySort = YSort;
        long lowest = 0;
        long highest = 0;
        foreach (Entity entity in entities)
        {
            long band = entity.SumDrawBand();

            // An entity takes another root only by a parent write, which rebuilds a Y-sorted order. The key can hold it.
            Entity? root = SortRoot(entity, ySort);
            entity.AwaitsDrawOrder = false;
            int ordinal = 0;
            foreach (Component component in entity.Components)
            {
                if (component is not Renderer renderer)
                {
                    continue;
                }

                // A renderer at rest keeps its place among its entity's renderers.
                if (!renderer.Resting)
                {
                    long key = band + renderer.ZIndex;
                    lowest = Math.Min(lowest, key);
                    highest = Math.Max(highest, key);
                    _keys.Add(new DrawKey(key, entity.Order, ordinal, root));
                    _renderers.Add(renderer);
                }

                ordinal++;
            }
        }

        _renderersStale = false;

        // The walk yields entity order and then attachment order, which equal keys preserve. A scene
        // that bands nothing and sorts nothing by Y needs no sort.
        if (ySort)
        {
            CollectionsMarshal.AsSpan(_keys).Sort(CollectionsMarshal.AsSpan(_renderers), DrawKeyOrder.Instance);
        }
        else if (lowest != highest)
        {
            GroupByBand(lowest, highest);
        }
    }

    // Sorts an order that stands in tree order by band. Keeping the keys of each band in the order they
    // stand is the whole sort, and counting them does that without comparing two keys.
    private void GroupByBand(long lowest, long highest)
    {
        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        Span<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);
        if ((ulong)(highest - lowest) >= MostCountedBands)
        {
            keys.Sort(renderers, DrawKeyOrder.Instance);
            return;
        }

        int bands = (int)(highest - lowest) + 1;
        if (_bandStarts.Length < bands)
        {
            _bandStarts = new int[bands];
        }

        Span<int> starts = _bandStarts.AsSpan(0, bands);
        starts.Clear();
        foreach (ref readonly DrawKey key in keys)
        {
            starts[(int)(key.Band - lowest)]++;
        }

        int start = 0;
        foreach (ref int band in starts)
        {
            (band, start) = (start, start + band);
        }

        _spareKeys.EnsureCapacity(_keys.Capacity);
        _spareRenderers.EnsureCapacity(_renderers.Capacity);
        CollectionsMarshal.SetCount(_spareKeys, keys.Length);
        CollectionsMarshal.SetCount(_spareRenderers, keys.Length);
        Span<DrawKey> groupedKeys = CollectionsMarshal.AsSpan(_spareKeys);
        Span<Renderer> groupedRenderers = CollectionsMarshal.AsSpan(_spareRenderers);
        for (int index = 0; index < keys.Length; index++)
        {
            int slot = starts[(int)(keys[index].Band - lowest)]++;
            groupedKeys[slot] = keys[index];
            groupedRenderers[slot] = renderers[index];
        }

        (_keys, _spareKeys) = (_spareKeys, _keys);
        (_renderers, _spareRenderers) = (_spareRenderers, _renderers);
        _spareKeys.Clear();
        _spareRenderers.Clear();
    }

    // Merges in the renderers that arrived or came back from rest, with no comparison among the rest. Each
    // renderer held moves at most once, however many arrive below it.
    private void Patch()
    {
        bool inOrder = true;
        bool ySort = YSort;

        // A returning renderer whose entity left the scene stays out. One whose entity awaits the order comes
        // back with it below.
        foreach (Renderer renderer in CollectionsMarshal.AsSpan(_returning))
        {
            if (renderer.Entity is { AwaitsDrawOrder: false } entity && ReferenceEquals(entity.SceneOrNull, _scene))
            {
                Admit(new DrawKey(entity.DrawBand + renderer.ZIndex, entity.Order, OrdinalOf(renderer, entity), SortRoot(entity, ySort)), renderer, ref inOrder);
            }
        }

        _returning.Clear();
        foreach (Entity entity in CollectionsMarshal.AsSpan(_arrived))
        {
            if (!entity.AwaitsDrawOrder || !ReferenceEquals(entity.SceneOrNull, _scene))
            {
                continue;
            }

            // A parent that arrived too may stand later in the list, its own band not yet summed.
            entity.AwaitsDrawOrder = false;
            long band = entity.SumDrawBandFromAncestors();
            Entity? root = SortRoot(entity, ySort);
            int ordinal = 0;
            foreach (Component component in entity.Components)
            {
                if (component is Renderer renderer)
                {
                    Admit(new DrawKey(band + renderer.ZIndex, entity.Order, ordinal++, root), renderer, ref inOrder);
                }
            }
        }

        _arrived.Clear();

        Span<DrawKey> arrivedKeys = CollectionsMarshal.AsSpan(_spareKeys);
        Span<Renderer> arrivedRenderers = CollectionsMarshal.AsSpan(_spareRenderers);
        if (!inOrder)
        {
            arrivedKeys.Sort(arrivedRenderers, DrawKeyOrder.Instance);
        }

        int held = _keys.Count;
        CollectionsMarshal.SetCount(_keys, held + arrivedKeys.Length);
        CollectionsMarshal.SetCount(_renderers, held + arrivedKeys.Length);
        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        Span<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);

        // From the last arrival down. The held keys above an arrival move up by the arrivals still to
        // place, in one block.
        for (int arrival = arrivedKeys.Length - 1; arrival >= 0; arrival--)
        {
            int slot = ~keys[..held].BinarySearch(arrivedKeys[arrival]);
            keys[slot..held].CopyTo(keys[(slot + arrival + 1)..]);
            renderers[slot..held].CopyTo(renderers[(slot + arrival + 1)..]);
            keys[slot + arrival] = arrivedKeys[arrival];
            renderers[slot + arrival] = arrivedRenderers[arrival];
            held = slot;
        }

        _spareKeys.Clear();
        _spareRenderers.Clear();
    }

    // Lines a renderer up to merge into the order, noting whether the line still stands sorted.
    private void Admit(in DrawKey key, Renderer renderer, ref bool inOrder)
    {
        inOrder &= _spareKeys.Count == 0 || _spareKeys[^1].CompareTo(key) < 0;
        _spareKeys.Add(key);
        _spareRenderers.Add(renderer);
    }

    // The root whose Y orders an entity's renderers, and null where Y takes no part.
    private static Entity? SortRoot(Entity entity, bool ySort) => ySort && entity.Space == RenderSpace.World ? entity.Root : null;

    // The renderer's place among its entity's renderers, the last part of its key.
    private static int OrdinalOf(Renderer renderer, Entity entity)
    {
        int ordinal = 0;
        foreach (Component component in entity.Components)
        {
            if (ReferenceEquals(component, renderer))
            {
                break;
            }

            if (component is Renderer)
            {
                ordinal++;
            }
        }

        return ordinal;
    }

    private void CloseVacated(int first)
    {
        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        Span<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);
        int kept = first;
        for (int slot = first + 1; slot < renderers.Length; slot++)
        {
            if (renderers[slot] is { } renderer)
            {
                keys[kept] = keys[slot];
                renderers[kept++] = renderer;
            }
        }

        _keys.RemoveRange(kept, keys.Length - kept);
        _renderers.RemoveRange(kept, renderers.Length - kept);
        _firstVacated = null;
    }

    // Takes out the keys of the entities that left a Y-sorted order, which hold their renderers still.
    // One that left and came back awaits the order again, and its old keys go too.
    private void DropDeparted()
    {
        if (!_leftUnfound)
        {
            return;
        }

        _leftUnfound = false;
        Span<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);
        for (int slot = 0; slot < renderers.Length; slot++)
        {
            if (renderers[slot]?.Entity is not { AwaitsDrawOrder: false } entity || !ReferenceEquals(entity.SceneOrNull, _scene))
            {
                renderers[slot] = null!;
                _firstVacated = Math.Min(_firstVacated ?? slot, slot);
            }
        }

        if (_firstVacated is { } first)
        {
            CloseVacated(first);
        }
    }

    // Repair small crossings in the last frame's order. A reversal would cost quadratic work.
    private void Resort()
    {
        Span<DrawKey> keys = CollectionsMarshal.AsSpan(_keys);
        Span<Renderer> renderers = CollectionsMarshal.AsSpan(_renderers);

        for (int index = 0; index < keys.Length; index++)
        {
            if (keys[index].Root is { } root)
            {
                keys[index] = keys[index] with { Y = root.Position.Y };
            }
        }

        // Each renderer visited adds to the shift budget. A dense prefix can exhaust it
        // before the pass reaches the rest of a large scene.
        const int shiftsPerRenderer = 24;
        long shiftsLeft = 256;
        for (int index = 1; index < keys.Length; index++)
        {
            shiftsLeft += shiftsPerRenderer;
            DrawKey key = keys[index];
            if (keys[index - 1].CompareTo(key) <= 0)
            {
                continue;
            }

            int slot = index - 1;
            while (slot > 0 && keys[slot - 1].CompareTo(key) > 0)
            {
                slot--;
            }

            shiftsLeft -= index - slot;
            if (shiftsLeft < 0)
            {
                keys.Sort(renderers, DrawKeyOrder.Instance);
                return;
            }

            Renderer renderer = renderers[index];
            keys[slot..index].CopyTo(keys[(slot + 1)..]);
            renderers[slot..index].CopyTo(renderers[(slot + 1)..]);
            keys[slot] = key;
            renderers[slot] = renderer;
        }
    }

    // Each key carries its entity's label in tree order and its renderer's place among that entity's,
    // beside the band and the root's Y. No two keys compare equal, and the runtime's unstable sort
    // produces the same order a stable sort would. Root is null where Y takes no part: with Y-sorting off,
    // and in screen space, whose Y stays below every root's. A screen root sorted with the world then
    // draws first in its band.
    private readonly record struct DrawKey(long Band, long Order, int Ordinal, float Y = float.NegativeInfinity, Entity? Root = null)
        : IComparable<DrawKey>
    {
        // A key whose Y is its root's, or below every root's where it has none.
        internal DrawKey(long band, long order, int ordinal, Entity? root)
            : this(band, order, ordinal, root?.Position.Y ?? float.NegativeInfinity, root)
        {
        }

        // The re-sort of a Y-sorted order compares in its inner loop, where a call costs more than the comparison.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CompareTo(DrawKey other)
        {
            int band = Band.CompareTo(other.Band);
            if (band != 0)
            {
                return band;
            }

            int y = Y.CompareTo(other.Y);

            if (y != 0)
            {
                return y;
            }

            int order = Order.CompareTo(other.Order);

            return order != 0 ? order : Ordinal.CompareTo(other.Ordinal);
        }
    }

    // NativeAOT allocates on each paired sort without a cached comparer.
    private sealed class DrawKeyOrder : IComparer<DrawKey>
    {
        internal static readonly DrawKeyOrder Instance = new();

        public int Compare(DrawKey x, DrawKey y) => x.CompareTo(y);
    }
}
