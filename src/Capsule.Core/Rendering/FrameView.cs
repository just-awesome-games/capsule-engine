using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Capsule.Assets;

namespace Capsule.Rendering;

/// <summary>
/// Mutable render intent, built from a scene on the first read after each step and on the first read
/// before any step. It holds two ordered layers of sprites, polygons and lines, one in world units and one
/// in canvas pixels, and the screen layer draws over the world layer.
/// </summary>
/// <remarks>
/// Each <c>Add</c> draws onto the layer of the running renderer's entity, or onto the world outside
/// a renderer, and culls against the camera in world space and against <see cref="Canvas"/> in
/// screen space. Screen intent from under a root that sorts with the world lands on the world's list in
/// canvas pixels, at its place in the world's draw order.
/// <para>
/// World intent sits at its authored position whatever scroll factor and offset its entity carries. The
/// host moves each entity's intent by its factor and offset at draw time.
/// </para>
/// </remarks>
public sealed class FrameView
{
    // A rect that overlaps nothing, which an empty one does not guarantee: a crossed rect still overlaps
    // a rect that straddles it.
    private static readonly Rect Nothing = Rect.FromEdges(float.PositiveInfinity, float.PositiveInfinity, float.NegativeInfinity, float.NegativeInfinity);

    // A store under no clip. The clip's own serials count up from zero.
    private const int Unclipped = -1;

    private readonly List<PlacementRun> _placements = [];
    private readonly List<LightIntent> _lights = [];
    private readonly List<StoredLightPolygon> _lightPolygons = [];

    // Every stored polygon's outline, back to back: its previous points, then its current ones.
    private readonly List<Vector2> _points = [];

    // Every level of every clip set this frame, which both lists' clip runs name.
    private readonly List<ClipRegion> _clipLevels = [];

    // The tile chunks both lists' polygons that hold tiles name.
    private readonly List<TileRun> _tileRuns = [];

    // Where each space's intent lands, each from its own list. Each is rewritten as the state behind it
    // changes, never per store.
    private readonly Route _worldRoute = new(new Layer(Unclipped), Unclipped);
    private readonly Route _screenRoute = new(new Layer(0), 0);

    // Where the levels of the clip screen intent is stored under start, and how many there are. Zero
    // levels is no clip.
    private int _clipStart;
    private int _clipCount;

    private ColorRgba _ambient = ColorRgba.White;

    private int _submitted;

    // How many sprites, polygons, lines and lights the frame has kept.
    private int _stores;

    // What the running renderer has offered since OpenOffer that the frame dropped: how many offers, the
    // world rect they reach together, and whether one reaches past any rect this can state.
    private Rect _offerReach = Nothing;
    private int _offerDropped;
    private bool _offerUnbounded;

    // Whether the running renderer's offers are kept account of. The scene asks only for one that may rest.
    private bool _offerOpen;

    private CameraView _camera;
    private CameraView _layerCamera;
    private Vector2 _scrollFactor = Vector2.One;
    private Vector2 _scrollOffset;
    private ColorRgba _tint = ColorRgba.White;
    private bool _tinted;
    private ColorRgba _flash;
    private bool _flashing;

    // Whether a stored sprite takes the tint or the flash. An unstyled store costs one flag test.
    private bool _styled;

    private bool _unlit;

    private Vector2 _canvas;

    /// <summary>
    /// The world region on screen. A non-positive <see cref="CameraView.Size"/> draws nothing.
    /// </summary>
    /// <remarks>
    /// Inside a renderer on an entity whose scroll factor is not one or whose scroll offset is not zero,
    /// this is the view that entity is drawn by: the swept region moved by the factor about the camera's
    /// scroll centre and back by the offset, widened where the factor holds the layer back from the frame. Its <see cref="CameraView.SweptBounds"/>
    /// cover everything the frame can draw of that entity.
    /// </remarks>
    public CameraView Camera
    {
        get => Layered ? _layerCamera : _camera;
        internal set
        {
            _camera = value;
            UpdateCullBounds();
        }
    }

    // The scroll factor of the entity whose renderer is running, and one outside a renderer.
    internal Vector2 ScrollFactor => _scrollFactor;

    // Whether the running renderer's entity draws at its own colour in a lit frame, and false outside a renderer.
    // Each change opens a run in PlacementRuns.
    internal bool Unlit
    {
        get => _unlit;
        set
        {
            if (value == _unlit)
            {
                return;
            }

            _unlit = value;
            OpenPlacementRun(WorldList.RunCanvas);
        }
    }

    // Whether the running renderer's root sorts with the world, and false outside a renderer. While it
    // does, screen intent lands on the world's list under a run placed in canvas pixels.
    internal bool SortsWithWorld
    {
        get => _screenRoute.Canvas;
        set
        {
            if (value == _screenRoute.Canvas)
            {
                return;
            }

            _screenRoute.Canvas = value;
            _screenRoute.List = value ? WorldList : ScreenList;
        }
    }

    /// <summary>
    /// The screen layer's extent in canvas pixels, with the origin at its top-left corner.
    /// </summary>
    /// <remarks>
    /// Screen intent is culled against it. A non-positive canvas disables that culling. Inside a renderer
    /// under a <c>ClipRect</c>, screen intent is also culled against the region that clip shows.
    /// </remarks>
    public Vector2 Canvas
    {
        get => _canvas;
        internal set
        {
            _canvas = value;
            UpdateScreenBounds();
        }
    }

    // Clips the screen intent stored after EndClip until the next BeginClip or ClearClip. A clip is the
    // intersection of its levels, one per nested ClipRect, each a rect in canvas pixels that moves from
    // previous to current across the step. BeginClip starts one, AddClipLevel adds a level, and EndClip
    // puts it in force. An unchanged clip between two renderers is never set again. Each change opens a clip run
    // on the list screen intent next lands on, and narrows the screen space's cull bounds to the canvas and
    // the clip's reach. World intent is never clipped.
    internal void BeginClip()
    {
        if (_clipCount > 0)
        {
            _screenRoute.ClipSerial++;
        }

        _clipStart = _clipLevels.Count;
        _clipCount = 0;
    }

    internal void AddClipLevel(in Rect previous, in Rect current)
    {
        _clipLevels.Add(new ClipRegion(previous, current));
        _clipCount++;
    }

    internal void EndClip()
    {
        if (_clipCount > 0)
        {
            _screenRoute.ClipSerial++;
        }

        UpdateScreenBounds();
    }

    // Ends the clip. The screen intent stored from here on is cut by none.
    internal void ClearClip()
    {
        if (_clipCount == 0)
        {
            return;
        }

        _clipCount = 0;
        _screenRoute.ClipSerial++;
        UpdateScreenBounds();
    }

    // The running renderer's material, and null for the engine's own shader outside a renderer. A
    // sprite stored under a material other than its layer's last opens a run in MaterialRuns.
    internal Material? Material { get; set; }

    // The scene's shader globals, which the host reads when it applies a material. A view built outside
    // a scene holds an empty set.
    internal ShaderGlobals ShaderGlobals { get; set; } = new();

    // The layer the Add overloads draw onto when none is named. The scene sets it to the running
    // renderer's entity's layer before each Draw, and to the world outside a renderer.
    internal RenderSpace Space { get; set; }

    /// <summary>The colour behind world render intent. Black by default.</summary>
    public ColorRgba ClearColor { get; internal set; } = ColorRgba.Black;

    /// <summary>
    /// The colour the world is lit by where no light reaches. White by default, the world at its
    /// authored colour.
    /// </summary>
    /// <remarks>
    /// A frame with white ambient and no light runs no lighting pass, and every sprite draws at its own colour.
    /// </remarks>
    public ColorRgba Ambient
    {
        get => _ambient;
        internal set
        {
            _ambient = value;

            if (value != ColorRgba.White)
            {
                LitWorld = true;
            }
        }
    }

    // Whether every world draw keeps its own colour, the clear colour among them, though the frame may still run the
    // lighting pass for SampleLight. Rewritten from false by every Clear.
    internal bool UnlitWorld { get; set; }

    // Whether this frame runs the lighting pass: a non-white ambient or a light added. Rewritten from
    // false by every Clear. A scene that set up no lighting keeps its unlit look and pays nothing.
    internal bool LitWorld { get; private set; }

    /// <summary>
    /// Whether the frame snaps its sprites to the render surface's pixel grid and presents the surface in
    /// even, crisp blocks, as <c>EngineBuilder.WithPixelPerfect</c> asks. False by default.
    /// </summary>
    /// <remarks>
    /// Each frame rounds every sprite's offset from its layer's unsnapped corner once, at the frame's fraction of the
    /// step. A sprite holding a fixed offset in surface pixels from the camera holds its pixel, and things on the
    /// world's pixel grid a whole number of pixels apart move as one. An unturned sprite, or one turned by whole quarter turns, snaps all four edges, and
    /// abutting tiles share their edges at any zoom. A game's texture filters as its asset config says, linear
    /// unless it sets point. The engine's own textures, such as the default font, and the picture a material
    /// samples take point sampling on a pixel-perfect frame and linear otherwise.
    /// </remarks>
    public bool PixelPerfect { get; internal set; }

    // Display.IntegerScaling as the build read it. The frame is laid out and presented by the value its
    // step read, whatever the setting is by the time it draws.
    internal bool IntegerScaling { get; set; }

    /// <summary>The world layer's sprites to draw, in the order added, under the screen sprites. Invalidated by the next mutation.</summary>
    /// <remarks>
    /// Those a screen root that sorts with the world draws are in canvas pixels, and the rest in world units. In a
    /// window, a tile map's tiles are kept on the device in chunks and are not among them.
    /// </remarks>
    public ReadOnlySpan<SpriteIntent> Sprites => CollectionsMarshal.AsSpan(WorldList.Sprites);

    /// <summary>
    /// The sprite lights to draw into the frame's light, in the order added. World-only: the screen
    /// layer is never lit.
    /// </summary>
    /// <remarks>Invalidated by the next mutation.</remarks>
    public ReadOnlySpan<LightIntent> Lights => CollectionsMarshal.AsSpan(_lights);

    /// <summary>
    /// The screen-space sprites to draw, in canvas pixels and in the order added, over every sprite
    /// in <see cref="Sprites"/>. Invalidated by the next mutation.
    /// </summary>
    public ReadOnlySpan<SpriteIntent> ScreenSprites => CollectionsMarshal.AsSpan(ScreenList.Sprites);

    /// <summary>
    /// The world layer's lines to draw, in the order added, over the world sprites and under the
    /// screen sprites, placed as <see cref="Sprites"/> are. Invalidated by the next mutation.
    /// </summary>
    public ReadOnlySpan<LineIntent> Lines => CollectionsMarshal.AsSpan(WorldList.Lines);

    /// <summary>
    /// The screen-space lines to draw, in canvas pixels and in the order added, over every sprite in
    /// <see cref="ScreenSprites"/>. Invalidated by the next mutation.
    /// </summary>
    public ReadOnlySpan<LineIntent> ScreenLines => CollectionsMarshal.AsSpan(ScreenList.Lines);

    // The world layer's polygons in the order added, each drawn among Sprites before the sprite its Before
    // names, and the tile chunks stored among them. Invalidated by the next mutation.
    internal ReadOnlySpan<StoredPolygon> Polygons => CollectionsMarshal.AsSpan(WorldList.Polygons);

    internal ReadOnlySpan<StoredPolygon> ScreenPolygons => CollectionsMarshal.AsSpan(ScreenList.Polygons);

    // The tile chunks both lists' polygons that hold tiles name, in the order added. Invalidated by the next mutation.
    internal ReadOnlySpan<TileRun> TileRuns => CollectionsMarshal.AsSpan(_tileRuns);

    // Whether the host drawing this view keeps what it drew on the device from frame to frame, which a presenting
    // host sets. A source that can be kept then names what it shows in place of writing its sprites, as a tile map
    // names its chunks. False by default, and every tile is then a sprite of Sprites. It outlives Clear.
    internal bool RetainsDrawState { get; set; }

    // The polygon lights, in the order added. Invalidated by the next mutation.
    internal ReadOnlySpan<StoredLightPolygon> LightPolygons => CollectionsMarshal.AsSpan(_lightPolygons);

    // The outlines both lists' polygons and the polygon lights name, each one's previous points then its current
    // ones. Invalidated by the next mutation.
    internal ReadOnlySpan<Vector2> PolygonPoints => CollectionsMarshal.AsSpan(_points);

    // The runs of Sprites, Polygons, Lines and Lights drawn by one placement, in list order and back-to-back: a scroll
    // factor, or canvas pixels for a screen root sorted with the world. A run opens where the placement
    // changed and closes where the next one opens. Intent before the first run draws with the world.
    // Invalidated by the next mutation.
    internal ReadOnlySpan<PlacementRun> PlacementRuns => CollectionsMarshal.AsSpan(_placements);

    // The runs of each list's sprites and polygons drawn by one material, in list order and back-to-back. A
    // run opens where the material changed and closes where the next one opens. Invalidated by the
    // next mutation.
    internal ReadOnlySpan<MaterialRun> MaterialRuns => CollectionsMarshal.AsSpan(WorldList.Runs);

    internal ReadOnlySpan<MaterialRun> ScreenMaterialRuns => CollectionsMarshal.AsSpan(ScreenList.Runs);

    // Whether a sprite this frame draws through a shader that reads the picture. A frame with none copies
    // nothing and may draw straight into the window.
    internal bool ReadsScreen { get; private set; }

    // The runs of each list drawn under one clip, in list order and back-to-back. A run opens where the
    // clip changed and closes where the next one opens. The world's list has runs only where a screen root
    // sorted with the world stores under a clip. Invalidated by the next mutation.
    internal ReadOnlySpan<ClipRun> ClipRuns => CollectionsMarshal.AsSpan(WorldList.ClipRuns);

    internal ReadOnlySpan<ClipRun> ScreenClipRuns => CollectionsMarshal.AsSpan(ScreenList.ClipRuns);

    // The levels both lists' clip runs name, back-to-back, in the order they were added. Invalidated by the
    // next mutation.
    internal ReadOnlySpan<ClipRegion> ClipLevels => CollectionsMarshal.AsSpan(_clipLevels);

    /// <summary>Submission counts from the current rewrite, across both layers.</summary>
    public RenderMetrics Metrics => new(
        _submitted,
        WorldList.Sprites.Count + ScreenList.Sprites.Count + WorldList.Polygons.Count + ScreenList.Polygons.Count
            + WorldList.Lines.Count + ScreenList.Lines.Count,
        _lights.Count + _lightPolygons.Count);

    // The colour the running renderer's entity is tinted by, and white outside a renderer, with its
    // composed flash, the colour in RGB and the amount in alpha, transparent outside a renderer. The
    // scene sets both before each Draw. Only the leaves that store an intent apply them, and an
    // expansion such as text is tinted once. The flash applies to sprites only, because only a
    // sprite draws through the shader that mixes it. White and transparent cost one flag test.
    internal void SetStyle(ColorRgba tint, ColorRgba flash)
    {
        _tint = tint;
        _tinted = tint != ColorRgba.White;
        _flash = flash;
        _flashing = flash.A != 0;
        _styled = _tinted || _flashing;
    }

    // The running renderer's tint and flash, as SetStyle last set them.
    internal (ColorRgba Tint, ColorRgba Flash) Style => (_tint, _flash);

    // How many times the frame has been cleared to be rewritten. A host that draws one build on several
    // display frames knows by it that the intent has not changed since it last read it.
    internal int Builds { get; private set; }

    // How many sprites, polygons, lines and lights the frame has kept, and how many it was offered.
    internal int Stores => _stores;

    internal int Submitted => _submitted;

    // Starts the account of what the next renderer offers and the frame drops, or keeps none for it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void OpenOffer(bool open)
    {
        _offerOpen = open;
        if (open)
        {
            _offerReach = Nothing;
            _offerDropped = 0;
            _offerUnbounded = false;
        }
    }

    // Whether the frame kept nothing since it held stores, of a renderer that offered something, and the
    // world rect outside which the same offers are dropped again. False where an offer has no such rect.
    internal bool TryCloseOffer(int stores, out Rect reach)
    {
        reach = _offerReach;

        return _stores == stores && _offerDropped > 0 && !_offerUnbounded;
    }

    // Sets the scroll factor and offset of the entity whose renderer runs next, one and zero outside a renderer.
    // A change of either opens one run in PlacementRuns.
    internal void Scroll(Vector2 factor, Vector2 offset)
    {
        if (factor == _scrollFactor && offset == _scrollOffset)
        {
            return;
        }

        _scrollFactor = factor;
        _scrollOffset = offset;
        OpenPlacementRun(canvas: false);
        UpdateCullBounds();
    }

    // The region world intent under a scroll factor and no offset is culled against, and whether it is culled
    // at all. Intent under an offset is culled against this region less the offset.
    internal bool TryGetWorldCull(Vector2 scrollFactor, out Rect region)
    {
        CameraView camera = scrollFactor == Vector2.One ? _camera : _camera.ScrolledBy(scrollFactor, Vector2.Zero);
        region = camera.SweptBounds;

        return camera.Size.X > 0f && camera.Size.Y > 0f && !region.IsEmpty;
    }

    // Counts the submissions of renderers the scene left out, each of which the frame would have dropped.
    internal void CountDropped(int submissions) => _submitted += submissions;

    // An offer the frame dropped. One with no rect draws nothing wherever the camera stands. One culled by
    // the screen layer answers to the canvas and its clips, which no world rect states.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Drop(Route route, bool bounded, in Rect reach)
    {
        if (!_offerOpen)
        {
            return;
        }

        _offerDropped++;
        if (!ReferenceEquals(route, _worldRoute))
        {
            _offerUnbounded = true;
        }
        else if (bounded)
        {
            _offerReach = Rect.Union(_offerReach, reach);
        }
    }

    // The region the running renderer's space culls against, and whether it culls at all. A
    // bulk-drawing renderer tests its own bounds against this once instead of paying an Add
    // overload's per-sprite test.
    internal bool TryGetCullRegion(out Rect region)
    {
        Route route = RouteOf(Space);
        region = route.Bounds;

        return route.Culls;
    }

    // Adds a sprite with no bounds test, for a caller that already tested its own bounds.
    internal void AddUnculled(in SpriteIntent sprite)
    {
        _submitted++;
        Store(RouteOf(Space), in sprite);
    }

    // Makes room for up to count sprites with no bounds test, for a caller that tested its own bounds. The
    // caller writes them from the front and then calls Keep with how many it wrote. Nothing else is stored
    // in between.
    internal Span<SpriteIntent> Reserve(int count)
    {
        List<SpriteIntent> sprites = RouteOf(Space).List.Sprites;
        int first = sprites.Count;
        CollectionsMarshal.SetCount(sprites, first + count);

        return CollectionsMarshal.AsSpan(sprites)[first..];
    }

    // Keeps the first written of the reserved sprites, each of which counts as a sprite added does. The runs
    // they are stored under open here, at the first of them, and a caller that wrote none opens no run.
    internal void Keep(int reserved, int written)
    {
        Route route = RouteOf(Space);
        Layer layer = route.List;
        if (written > 0)
        {
            layer.Reserved = reserved;
            OpenMaterialRun(layer);
            Enter(route);
            layer.Reserved = 0;
        }

        List<SpriteIntent> sprites = layer.Sprites;
        int first = sprites.Count - reserved;
        CollectionsMarshal.SetCount(sprites, first + written);
        _submitted += written;
        _stores += written;

        if (_styled)
        {
            foreach (ref SpriteIntent sprite in CollectionsMarshal.AsSpan(sprites)[first..])
            {
                sprite = Styled(in sprite);
            }
        }
    }

    // Adds a chunk of tiles with no bounds test, placed among the sprites as a polygon is and styled by the running
    // tint and flash. bounds is the world rect the chunk covers. It counts as one sprite added does.
    internal void AddTiles(in TileRun run, in Rect bounds)
    {
        _submitted++;
        Route route = RouteOf(Space);
        Layer layer = route.List;
        OpenMaterialRun(layer);
        Enter(route);
        _stores++;
        layer.Polygons.Add(new StoredPolygon(layer.Sprites.Count, _tileRuns.Count, 0, _tint, BlendMode.Alpha, _flash, bounds));
        _tileRuns.Add(run);
    }

    /// <summary>Adds a sprite. An unset camera or canvas disables culling.</summary>
    public void Add(in SpriteIntent sprite) => Add(in sprite, Space);

    /// <summary>Adds a sprite to <paramref name="space"/>'s list, culled as that space culls.</summary>
    public void Add(in SpriteIntent sprite, RenderSpace space)
    {
        _submitted++;

        Route route = RouteOf(space);
        if (route.Culls)
        {
            bool bounded = sprite.TryGetSweptBounds(out Rect swept);
            if (!(bounded && swept.Intersects(route.Bounds)))
            {
                Drop(route, bounded, in swept);
                return;
            }
        }

        Store(route, in sprite);
    }

    /// <summary>Adds a light, culled through its swept region against the world layer as a sprite is.</summary>
    /// <remarks>
    /// Attach a <c>PointLight</c> to a world entity. A light whose <see cref="LightIntent.Intensity"/> is
    /// not positive and finite is dropped. Adding one makes the frame lit, and every world sprite not drawn
    /// unlit is then multiplied by the light at its pixel.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The running renderer's space is the screen layer.</exception>
    public void Add(in LightIntent light)
    {
        if (Space == RenderSpace.Screen)
        {
            throw new InvalidOperationException(
                "A light is world-only: the screen layer is never lit. Attach the PointLight to a world entity.");
        }

        if (!(light.Intensity > 0f) || !float.IsFinite(light.Intensity) ||
            !light.ToSprite().TryGetSweptBounds(out Rect swept))
        {
            Drop(_worldRoute, bounded: false, default);
            return;
        }

        if (_worldRoute.Culls && !swept.Intersects(_worldRoute.Bounds))
        {
            Drop(_worldRoute, bounded: true, in swept);
            return;
        }

        EnterLight();
        _lights.Add(_tinted ? light with { Color = ColorRgba.Multiply(light.Color, _tint) } : light);
    }

    /// <summary>
    /// Adds a polygon of light, its colour added into the frame's light <paramref name="intensity"/> times, culled by
    /// the rect its outline sweeps against the world layer as a polygon is.
    /// </summary>
    /// <remarks>
    /// The polygon lights where it covers and draws nothing of its own, and its <see cref="PolygonIntent.Blend"/> is
    /// ignored. Attach a <c>PolygonLight</c> to a world entity for a polygon that follows it.
    /// A light whose <paramref name="intensity"/> is not positive and finite, or whose outline holds a point that is
    /// not finite, is dropped. Adding one makes the frame lit, as <see cref="Add(in LightIntent)"/> does.
    /// </remarks>
    /// <param name="polygon">The convex outline at both ends of the step, and the light's colour, added scaled by its alpha.</param>
    /// <param name="intensity">How many times the colour is added, 1 by default.</param>
    /// <example>
    /// A beam's cone from a renderer's <c>Draw</c>, as a world entity draws it:
    /// <code>
    /// view.AddLight(new PolygonIntent([tip, left, right], new ColorRgba(255, 240, 200)), intensity: 1.5f);
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">The running renderer's space is the screen layer.</exception>
    public void AddLight(in PolygonIntent polygon, float intensity = 1f)
    {
        if (Space == RenderSpace.Screen)
        {
            throw new InvalidOperationException(
                "A light is world-only: the screen layer is never lit. Add the polygon light from a renderer on a world entity, such as a PolygonLight.");
        }

        if (TryStorePoints(in polygon, _worldRoute, intensity > 0f && float.IsFinite(intensity), out int first, out _))
        {
            EnterLight();
            _lightPolygons.Add(new StoredLightPolygon(first, polygon.Points.Length, Tinted(polygon.Color), intensity));
        }
    }

    // Counts the light stored next and lights the frame. A light is placed by the world's run, never by a sorted
    // screen root's canvas run before it.
    private void EnterLight()
    {
        if (WorldList.RunCanvas)
        {
            OpenPlacementRun(canvas: false);
        }

        _stores++;
        LitWorld = true;
    }

    /// <summary>
    /// Adds <paramref name="sprite"/> repeated across <paramref name="tiling"/>, with each copy
    /// culled and counted on its own. On each axis the period is the sprite's drawn
    /// <see cref="SpriteIntent.Size"/>.
    /// </summary>
    /// <remarks>
    /// Zero draws the frame once. A finite extent covers that many units from the frame's low edge
    /// towards +X or +Y and crops the copy at the far edge. <see cref="float.PositiveInfinity"/>
    /// repeats without bound, and draws the frame once when culling is disabled. A negative or NaN
    /// extent draws nothing. A turned sprite tiles in its own frame, and the whole run turns about
    /// its pivot. At most 1024 copies are emitted per axis.
    /// </remarks>
    public void Add(in SpriteIntent sprite, Vector2 tiling) => Add(in sprite, tiling, Space);

    /// <summary>Adds <paramref name="sprite"/> repeated across <paramref name="tiling"/> onto <paramref name="space"/>'s list.</summary>
    public void Add(in SpriteIntent sprite, Vector2 tiling, RenderSpace space)
    {
        if (tiling == Vector2.Zero)
        {
            Add(in sprite, space);
            return;
        }

        AddTiled(in sprite, tiling, space, WholeRun, fromEnd: false);
    }

    // The share of a run that keeps all of it, on both axes.
    internal static readonly Vector2 WholeRun = new(float.PositiveInfinity);

    // Adds a run that keeps only kept of itself on each axis, rounded once to whole texels, from its drawn far end
    // when fromEnd is set and from its start otherwise. A share kept from the end cuts into the run's first copy as
    // the extent cuts into its last. A share shorter than its axis's run needs a finite axis.
    internal void Add(in SpriteIntent sprite, Vector2 tiling, Vector2 kept, bool fromEnd)
    {
        if (tiling == Vector2.Zero)
        {
            Add(in sprite, Space);
            return;
        }

        AddTiled(in sprite, tiling, Space, kept, fromEnd);
    }

    private void AddTiled(in SpriteIntent sprite, Vector2 tiling, RenderSpace space, Vector2 kept, bool fromEnd)
    {
        // Negated comparisons refuse a NaN extent along with the negative ones.
        if (!(tiling.X >= 0f) || !(tiling.Y >= 0f) || !sprite.TryGetSweptBounds(out Rect swept))
        {
            return;
        }

        // Only the copies that reach the region are offered, and the rest have no account here.
        _offerUnbounded = true;

        Route route = RouteOf(space);
        if (sprite.PreviousRotation != 0f || sprite.Rotation != 0f)
        {
            AddTurnedTiled(in sprite, tiling, route, kept, fromEnd);
            return;
        }

        bool culls = route.Culls;
        Rect against = route.Bounds;
        TextureRegion region = sprite.Sprite.Region;
        TileRange columns = TileRange.ForAxis(tiling.X, sprite.Size.X, swept.Left, swept.Right, culls, against.Left, against.Right, kept.X, fromEnd, region.Width);
        TileRange rows = TileRange.ForAxis(tiling.Y, sprite.Size.Y, swept.Top, swept.Bottom, culls, against.Top, against.Bottom, kept.Y, fromEnd, region.Height);
        EmitTiled(in sprite, route, space, (columns, rows), turned: false);
    }

    // Tiles a turned sprite in its own frame, with the pivot at the origin, and turns the run about the pivot.
    // Every copy shares the sprite's positions and rotations and carries its own pivot. The run then turns as one
    // rigid piece at every point of the step. The copies are culled together, in the frame's own axes.
    private void AddTurnedTiled(in SpriteIntent sprite, Vector2 tiling, Route route, Vector2 kept, bool fromEnd)
    {
        if (!route.Culls)
        {
            EmitTurned(in sprite, route, TurnedRanges(in sprite, tiling, kept, fromEnd, culls: false, default));
            return;
        }

        Transform2D start = new(sprite.PreviousPosition, sprite.PreviousRotation, Vector2.One);
        Transform2D end = new(sprite.Position, sprite.Rotation, Vector2.One);
        float turn = MathF.Abs(StepInterpolation.Interpolate(sprite.PreviousRotation, sprite.Rotation, 1f) - sprite.PreviousRotation);
        (TileRange Columns, TileRange Rows) swept = TurnedRanges(in sprite, tiling, kept, fromEnd, culls: true, LocalCullBox(route.Bounds, start, end, turn));
        if (!swept.Columns.Truncated && !swept.Rows.Truncated)
        {
            EmitTurned(in sprite, route, swept);
            return;
        }

        // A fast turn seen from far along the run can sweep more copies than the cap holds, and the cap keeps
        // the low ones whether seen or not. The copies seen at either end of the step are kept instead, and a
        // frame between the ends may miss some.
        (TileRange Columns, TileRange Rows) atStart = TurnedRanges(in sprite, tiling, kept, fromEnd, culls: true, LocalCullBox(route.Bounds, start, start, 0f));
        EmitTurned(in sprite, route, atStart);
        EmitTurned(in sprite, route, TurnedRanges(in sprite, tiling, kept, fromEnd, culls: true, LocalCullBox(route.Bounds, end, end, 0f)), skip: atStart);
    }

    private static (TileRange Columns, TileRange Rows) TurnedRanges(in SpriteIntent sprite, Vector2 tiling, Vector2 kept, bool fromEnd, bool culls, Rect cull)
    {
        Vector2 size = sprite.Size;
        Vector2 corner = sprite.DrawOrigin * new Vector2(size.X / sprite.Sprite.Region.Width, size.Y / sprite.Sprite.Region.Height);

        return (
            Axis(tiling.X, size.X, -corner.X, kept.X, fromEnd, sprite.Sprite.Region.Width, culls, cull.Left, cull.Right),
            Axis(tiling.Y, size.Y, -corner.Y, kept.Y, fromEnd, sprite.Sprite.Region.Height, culls, cull.Top, cull.Bottom));

        // An untiled axis is culled here too, since the copies are stored without a cull of their own.
        static TileRange Axis(float extent, float period, float low, float kept, bool fromEnd, int texels, bool culls, float cullLow, float cullHigh) =>
            extent == 0f && culls && !(low + period > cullLow && low < cullHigh)
                ? new TileRange(1, 0, period, period)
                : TileRange.ForAxis(extent, period, low, low + period, culls, cullLow, cullHigh, kept, fromEnd, texels);
    }

    private void EmitTurned(in SpriteIntent sprite, Route route, (TileRange Columns, TileRange Rows) ranges, (TileRange Columns, TileRange Rows)? skip = null) =>
        EmitTiled(in sprite, route, default, ranges, turned: true, skip);

    // Stores the copies in ranges, passing over those skip already stored. An unturned copy sits at its own place in
    // the run and is culled on its own in space. A turned copy shares the sprite's pivot and was culled with the run.
    private void EmitTiled(in SpriteIntent sprite, Route route, RenderSpace space, (TileRange Columns, TileRange Rows) ranges, bool turned, (TileRange Columns, TileRange Rows)? skip = null)
    {
        TextureRegion region = sprite.Sprite.Region;
        Vector2 texelSize = new(sprite.Size.X / region.Width, sprite.Size.Y / region.Height);
        (TileRange columns, TileRange rows) = ranges;

        // The drawn rect's corner, which places an unturned copy at both ends of the step.
        Vector2 corner = sprite.Position - (sprite.DrawOrigin * texelSize);
        Vector2 travel = sprite.PreviousPosition - sprite.Position;

        for (int row = rows.First; row <= rows.Last; row++)
        {
            (int sourceY, int sourceHeight, int droppedY) = rows.Crop(row, region.Y, region.Height, texelSize.Y, sprite.MirrorsY);
            if (sourceHeight <= 0)
            {
                continue;
            }

            for (int column = columns.First; column <= columns.Last; column++)
            {
                if (skip is { } stored && stored.Rows.Holds(row) && stored.Columns.Holds(column))
                {
                    continue;
                }

                (int sourceX, int sourceWidth, int droppedX) = columns.Crop(column, region.X, region.Width, texelSize.X, sprite.MirrorsX);
                if (sourceWidth <= 0)
                {
                    continue;
                }

                // Where the pivot falls in this copy's drawn rect, in texels: the shared pivot for a turned copy, and
                // the drawn rect's corner otherwise, which anchoring at the position would swing across it on a
                // flipped axis. A copy drawn mirrored measures its pivot from the far side, and the anchor is
                // mirrored back to land there. A copy whose near texels are dropped starts that much further on.
                Vector2 dropped = new(droppedX, droppedY);
                Vector2 origin = turned ? sprite.DrawOrigin - new Vector2(column * (float)region.Width, row * (float)region.Height) - dropped : Vector2.Zero;
                Vector2 at = corner + new Vector2(column * sprite.Size.X, row * sprite.Size.Y) + (dropped * texelSize);
                SpriteIntent copy = new(
                    new Sprite(
                        sprite.Sprite.Texture,
                        new TextureRegion(sourceX, sourceY, sourceWidth, sourceHeight),
                        new Vector2(sprite.MirrorsX ? sourceWidth - origin.X : origin.X, sprite.MirrorsY ? sourceHeight - origin.Y : origin.Y)),
                    turned ? sprite.PreviousPosition : at + travel,
                    turned ? sprite.Position : at,
                    sprite.PreviousRotation,
                    sprite.Rotation,
                    new Vector2(sourceWidth * texelSize.X, sourceHeight * texelSize.Y),
                    sprite.MirrorsX,
                    sprite.MirrorsY,
                    sprite.Color,
                    sprite.Blend);

                if (!turned)
                {
                    Add(in copy, space);
                    continue;
                }

                _submitted++;
                Store(route, in copy);
            }
        }
    }

    // The cull region in a turned sprite's own frame, with its pivot at the origin: the box of the region's
    // corners placed by from and by to. Between the two a corner strays from the straight line joining them by
    // at most its distance from the pivot times half the turn, and the box grows by that much.
    private static Rect LocalCullBox(Rect region, Transform2D from, Transform2D to, float turn)
    {
        Vector2 low = new(float.PositiveInfinity);
        Vector2 high = new(float.NegativeInfinity);
        float reach = 0f;
        ReadOnlySpan<Vector2> corners =
        [
            new(region.Left, region.Top),
            new(region.Right, region.Top),
            new(region.Left, region.Bottom),
            new(region.Right, region.Bottom),
        ];
        foreach (Vector2 point in corners)
        {
            Vector2 before = from.InverseTransformPoint(point);
            Vector2 after = to.InverseTransformPoint(point);
            low = Vector2.Min(low, Vector2.Min(before, after));
            high = Vector2.Max(high, Vector2.Max(before, after));
            reach = MathF.Max(reach, MathF.Max(before.Length(), after.Length()));
        }

        float pad = reach * turn * 0.5f;

        return Rect.FromEdges(low.X - pad, low.Y - pad, high.X + pad, high.Y + pad);
    }

    /// <summary>Adds a line, culled by the rect it covers as a sprite is.</summary>
    public void Add(in LineIntent line) => Add(in line, Space);

    /// <summary>Adds a line to <paramref name="space"/>'s list, culled as that space culls.</summary>
    public void Add(in LineIntent line, RenderSpace space)
    {
        _submitted++;

        Route route = RouteOf(space);
        bool bounded = line.TryGetBounds(out Rect bounds);
        if (!bounded || (route.Culls && !bounds.Intersects(route.Bounds)))
        {
            Drop(route, bounded, in bounds);
            return;
        }

        Enter(route);
        route.List.Lines.Add(_tinted ? line with { Color = ColorRgba.Multiply(line.Color, _tint) } : line);
        _stores++;
    }

    /// <summary>Adds a polygon, culled by the rect its outline sweeps as a sprite is.</summary>
    public void Add(in PolygonIntent polygon) => Add(in polygon, Space);

    /// <summary>Adds a polygon to <paramref name="space"/>'s list, culled as that space culls.</summary>
    public void Add(in PolygonIntent polygon, RenderSpace space)
    {
        _submitted++;

        Route route = RouteOf(space);
        if (!TryStorePoints(in polygon, route, valid: true, out int first, out Rect swept))
        {
            return;
        }

        Layer layer = route.List;
        OpenMaterialRun(layer);
        Enter(route);
        _stores++;
        layer.Polygons.Add(new StoredPolygon(
            layer.Sprites.Count,
            first,
            polygon.Points.Length,
            Tinted(polygon.Color),
            polygon.Blend,
            _flashing ? _flash : default,
            swept));
    }

    // Appends polygon's outline at both ends of the step to the frame's points, from first, where it is valid, its
    // points are finite and route keeps the rect it sweeps. Otherwise drops it and returns false.
    private bool TryStorePoints(in PolygonIntent polygon, Route route, bool valid, out int first, out Rect swept)
    {
        ReadOnlySpan<Vector2> previous = polygon.PreviousPoints;
        ReadOnlySpan<Vector2> current = polygon.Points;
        Vector2 low = current[0];
        Vector2 high = current[0];
        bool bounded = valid && TryWiden(ref low, ref high, previous) && TryWiden(ref low, ref high, current);
        swept = Rect.FromEdges(low.X, low.Y, high.X, high.Y);
        first = _points.Count;
        if (!bounded || (route.Culls && !swept.Intersects(route.Bounds)))
        {
            Drop(route, bounded, in swept);
            return false;
        }

        _points.AddRange(previous);
        _points.AddRange(current);

        return true;

        static bool TryWiden(ref Vector2 low, ref Vector2 high, ReadOnlySpan<Vector2> outline)
        {
            foreach (Vector2 point in outline)
            {
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                {
                    return false;
                }

                low = Vector2.Min(low, point);
                high = Vector2.Max(high, point);
            }

            return true;
        }
    }

    /// <summary>
    /// Lays <paramref name="text"/> out and adds one sprite per glyph, each culled and counted on
    /// its own.
    /// </summary>
    /// <remarks>
    /// Glyphs are added in reading order. Where two overlap, the later one covers the earlier. A run
    /// whose measured box is wholly outside the culled region is rejected before layout.
    /// </remarks>
    public void Add(in TextIntent text) => Add(in text, Space);

    /// <summary>Lays <paramref name="text"/> out onto <paramref name="space"/>'s list.</summary>
    public void Add(in TextIntent text, RenderSpace space)
    {
        // Negated comparisons reject a NaN scale with the non-positive ones, and a non-positive visible count draws nothing.
        if (!(text.Scale.X > 0f)
            || !(text.Scale.Y > 0f)
            || text.VisibleCharacters <= 0
            || !text.TryPlace(out TextPlacement placed)
            || Rejects(TextBox.Reach(text.PreviousPosition, text.Position, text.Size, text.Scale, placed.Font.Overhang, placed.Box), space))
        {
            return;
        }

        BitmapFont font = placed.Font;
        int lineHeight = font.LineHeight;
        ReadOnlySpan<TextureHandle> pages = font.Pages;

        // The run is laid out in full whatever the visible count. Revealing it never moves a glyph.
        int visible = text.VisibleCharacters ?? int.MaxValue;

        // The box is the same shape at both ends of the step. The previous origin differs by travel.
        Vector2 travel = text.PreviousPosition - text.Position;

        foreach (GlyphPlacement glyphPlacement in new GlyphRun(font, text.Text.Span, placed.BoxWidth, placed.Wrap, placed.Alignment))
        {
            if (glyphPlacement.Index >= visible)
            {
                return;
            }

            Glyph glyph = glyphPlacement.Glyph;
            Vector2 origin = placed.Origin + (new Vector2(
                glyphPlacement.PenX + glyph.XOffset,
                (glyphPlacement.Line * lineHeight) + glyph.YOffset) * text.Scale);

            Add(
                new SpriteIntent(
                    new Sprite(pages[glyph.Page], glyph.Region),
                    origin + travel,
                    origin,
                    PreviousRotation: 0f,
                    Rotation: 0f,
                    new Vector2(glyph.Region.Width, glyph.Region.Height) * text.Scale,
                    FlipX: false,
                    FlipY: false,
                    text.Color),
                space);
        }
    }

    // Whether space's list culls and reach lies wholly outside what it keeps. A run is rejected whole,
    // before any of its glyphs is built.
    internal bool Rejects(in Rect reach, RenderSpace space)
    {
        Route route = RouteOf(space);
        if (route.Culls && !reach.Intersects(route.Bounds))
        {
            Drop(route, bounded: true, in reach);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Expands <paramref name="panel"/> and adds one sprite per slice that has both texels and
    /// extent, each culled and counted on its own.
    /// </summary>
    /// <remarks>
    /// Slices are added left to right then top to bottom. A panel too small for its insets overlaps
    /// slices, and the later one covers the earlier.
    /// </remarks>
    public void Add(in NineSliceIntent panel) => Add(in panel, Space);

    /// <summary>Expands <paramref name="panel"/> onto <paramref name="space"/>'s list.</summary>
    public void Add(in NineSliceIntent panel, RenderSpace space)
    {
        // Negated comparisons reject a NaN extent along with the non-positive ones. Corner slices keep
        // their own size whatever the target. Without this a panel of no extent would still draw them.
        if (!(panel.Size.X > 0f) || !(panel.Size.Y > 0f))
        {
            return;
        }

        Span<SliceSpan> columns = stackalloc SliceSpan[3];
        Span<SliceSpan> rows = stackalloc SliceSpan[3];
        panel.Slice(columns, rows);

        TextureHandle texture = panel.Sprite.Texture;
        Vector2 travel = panel.PreviousPosition - panel.Position;

        for (int row = 0; row < rows.Length; row++)
        {
            SliceSpan vertical = rows[row];
            if (vertical.SourceExtent <= 0 || !(vertical.TargetExtent > 0f))
            {
                continue;
            }

            for (int column = 0; column < columns.Length; column++)
            {
                SliceSpan horizontal = columns[column];
                if (horizontal.SourceExtent <= 0 || !(horizontal.TargetExtent > 0f))
                {
                    continue;
                }

                Vector2 corner = panel.Position + new Vector2(horizontal.TargetOffset, vertical.TargetOffset);

                Add(
                    new SpriteIntent(
                        new Sprite(
                            texture,
                            new TextureRegion(
                                horizontal.SourceOffset,
                                vertical.SourceOffset,
                                horizontal.SourceExtent,
                                vertical.SourceExtent),
                            FlipX: panel.Sprite.FlipX,
                            FlipY: panel.Sprite.FlipY),
                        corner + travel,
                        corner,
                        PreviousRotation: 0f,
                        Rotation: 0f,
                        new Vector2(horizontal.TargetExtent, vertical.TargetExtent),
                        FlipX: false,
                        FlipY: false,
                        panel.Color),
                    space);
            }
        }
    }

    // The one store point every sprite passes, where the running entity's tint and flash apply.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Store(Route route, in SpriteIntent sprite)
    {
        Layer layer = route.List;
        OpenMaterialRun(layer);
        Enter(route);
        layer.Sprites.Add(_styled ? Styled(in sprite) : sprite);
        _stores++;
    }

    // Opens a material run where the running material differs from the one layer's last run opened with.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OpenMaterialRun(Layer layer)
    {
        if (!ReferenceEquals(Material, layer.RunMaterial))
        {
            layer.Runs.Add(new MaterialRun(layer.Stored, Material, layer.Polygons.Count));
            layer.RunMaterial = Material;
            ReadsScreen |= Material is { Shader.ReadsScreen: true };
        }
    }

    // Opens the clip run and the placement run route's intent is stored under where its list's last ones
    // differ. The test is one comparison of both packed into a key. Only the world's list opens placement
    // runs, because the screen layer's route is never in canvas pixels on its own list.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Enter(Route route)
    {
        if (route.Key != route.List.RunKey)
        {
            Reenter(route);
        }
    }

    // Screen intent is stored under the running clip, and world intent under none.
    private void Reenter(Route route)
    {
        Layer layer = route.List;
        if (route.Key >> 1 != layer.RunKey >> 1)
        {
            bool clipped = route.ClipSerial != Unclipped;
            layer.ClipRuns.Add(new ClipRun(layer.Stored, layer.Lines.Count, clipped ? _clipStart : 0, clipped ? _clipCount : 0, layer.Polygons.Count));
        }

        if (route.Canvas != layer.RunCanvas)
        {
            OpenPlacementRun(route.Canvas);
        }

        layer.RunKey = route.Key;
    }

    // Opens a run on the world's list placed in canvas pixels, or by the running scroll factor and offset.
    private void OpenPlacementRun(bool canvas)
    {
        _placements.Add(new PlacementRun(WorldList.Stored, WorldList.Lines.Count, _scrollFactor, _lights.Count, canvas, WorldList.Polygons.Count, _unlit, _lightPolygons.Count, _scrollOffset));
        WorldList.RunKey = (WorldList.RunKey & ~1) | (canvas ? 1 : 0);
    }

    // A colour under the running renderer's tint.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ColorRgba Tinted(ColorRgba color) => _tinted ? ColorRgba.Multiply(color, _tint) : color;

    private SpriteIntent Styled(in SpriteIntent sprite) => Styled(in sprite, _tint, _flash);

    // A sprite as a renderer styled by tint and flash stores it. A host writing a chunk of tiles styles each as the
    // frame would have.
    internal static SpriteIntent Styled(in SpriteIntent sprite, ColorRgba tint, ColorRgba flash) => sprite with
    {
        Color = tint != ColorRgba.White ? ColorRgba.Multiply(sprite.Color, tint) : sprite.Color,
        Flash = flash.A != 0 ? flash : sprite.Flash,
    };

    // Drops the ordered intent, resets Metrics and returns the space, style, material, scroll factor and offset, lighting,
    // ambient and clip to their defaults, retaining capacity.
    internal void Clear()
    {
        Builds++;
        WorldList.Clear();
        ScreenList.Clear();
        ReadsScreen = false;
        _placements.Clear();
        _lights.Clear();
        _lightPolygons.Clear();
        _points.Clear();
        _clipLevels.Clear();
        _tileRuns.Clear();
        _clipStart = 0;
        _clipCount = 0;
        _screenRoute.ClipSerial = 0;
        _submitted = 0;
        _stores = 0;
        _offerOpen = false;
        Space = RenderSpace.World;
        SortsWithWorld = false;
        SetStyle(ColorRgba.White, default);
        Material = null;
        _scrollFactor = Vector2.One;
        _scrollOffset = Vector2.Zero;
        _unlit = false;
        LitWorld = false;
        UnlitWorld = false;
        _ambient = ColorRgba.White;
        UpdateCullBounds();
        UpdateScreenBounds();
    }

    private Layer WorldList => _worldRoute.Home;

    // Whether the running entity draws apart from its authored place, by a scroll factor or offset.
    private bool Layered => _scrollFactor != Vector2.One || _scrollOffset != Vector2.Zero;

    private Layer ScreenList => _screenRoute.Home;

    private Route RouteOf(RenderSpace space) => space == RenderSpace.Screen ? _screenRoute : _worldRoute;

    // The region world intent is culled against: the camera's swept bounds, or the layer's when the
    // running entity carries a scroll factor or offset. A camera that spans nothing culls nothing, because a sliver
    // of a rect is not a usable cull region.
    private void UpdateCullBounds()
    {
        if (Layered)
        {
            _layerCamera = _camera.ScrolledBy(_scrollFactor, _scrollOffset);
        }

        CameraView camera = Camera;
        _worldRoute.Bounds = camera.SweptBounds;
        _worldRoute.Culls = camera.Size.X > 0f && camera.Size.Y > 0f && !camera.SweptBounds.IsEmpty;
    }

    // The region screen intent is culled against: the canvas, and inside a clip also the intersection over
    // its levels of each level's union of its two ends. That region holds whatever any interpolated frame of
    // the step shows. A clip culls even where the canvas is unset, and one that shows nothing culls
    // everything.
    private void UpdateScreenBounds()
    {
        Rect canvas = new(Vector2.Zero, _canvas);
        bool bounded = !canvas.IsEmpty;

        if (_clipCount == 0)
        {
            _screenRoute.Bounds = canvas;
            _screenRoute.Culls = bounded;

            return;
        }

        Rect reach = bounded ? canvas : Rect.FromEdges(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity);
        ReadOnlySpan<ClipRegion> levels = CollectionsMarshal.AsSpan(_clipLevels).Slice(_clipStart, _clipCount);
        for (int i = 0; i < levels.Length; i++)
        {
            ClipRegion level = levels[i];
            Rect span = level.Previous.IsEmpty && level.Current.IsEmpty ? Nothing : Rect.Union(level.Previous, level.Current);
            reach = Rect.Intersection(reach, span);
        }

        _screenRoute.Bounds = reach.IsEmpty ? Nothing : reach;
        _screenRoute.Culls = true;
    }

    // One of the frame's two ordered lists, its polygons placed among its sprites, and the runs that cut it by
    // material and by clip.
    // unclipped: the clip serial the list starts under, which opens no run for intent stored under no clip.
    private sealed class Layer(int unclipped)
    {
        private readonly int _unclipped = unclipped;

        internal List<SpriteIntent> Sprites { get; } = [];

        // How many sprites at the end of the list are reserved and not yet kept, zero outside Keep.
        internal int Reserved { get; set; }

        // How many sprites the list holds for good, which is where the next run opens.
        internal int Stored => Sprites.Count - Reserved;

        internal List<StoredPolygon> Polygons { get; } = [];

        internal List<LineIntent> Lines { get; } = [];

        internal List<MaterialRun> Runs { get; } = [];

        internal List<ClipRun> ClipRuns { get; } = [];

        // The Route.Key of the last runs opened: the clip serial the clip run was opened for, and whether the
        // placement run is in canvas pixels, which only the world's list opens.
        internal int RunKey { get; set; } = unclipped << 1;

        internal bool RunCanvas => (RunKey & 1) != 0;

        // The material of the last run opened, null before the first.
        internal Material? RunMaterial { get; set; }

        internal void Clear()
        {
            Sprites.Clear();
            Polygons.Clear();
            Lines.Clear();
            Runs.Clear();
            ClipRuns.Clear();
            RunKey = _unclipped << 1;
            RunMaterial = null;
        }
    }

    // Where one space's intent lands: the list, the region it culls against, the clip serial it is stored
    // under, Unclipped for none, and whether it is placed in canvas pixels on the world's list. Key packs the
    // last two, the serial above the canvas bit. Home is the space's own list, which List leaves only for a
    // screen root sorted with the world.
    private sealed class Route(Layer home, int clipSerial)
    {
        internal Layer Home { get; } = home;

        internal Layer List { get; set; } = home;

        internal Rect Bounds { get; set; }

        internal bool Culls { get; set; }

        internal int Key { get; private set; } = clipSerial << 1;

        internal int ClipSerial
        {
            get => Key >> 1;
            set => Key = (value << 1) | (Key & 1);
        }

        internal bool Canvas
        {
            get => (Key & 1) != 0;
            set => Key = (Key & ~1) | (value ? 1 : 0);
        }
    }
}
