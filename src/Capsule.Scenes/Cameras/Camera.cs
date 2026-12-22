using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Rendering;

namespace Capsule.Scenes;

/// <summary>
/// A scene's world-space viewport. Its centre, zoom and offset interpolate between steps, and
/// <see cref="Teleport"/> cuts without interpolating.
/// </summary>
/// <example>
/// <code>
/// public sealed class GameCamera : Camera
/// {
///     public GameCamera()
///     {
///         ViewportSize = World.ViewportSize;
///         Deadzone = new Vector2(32f, 24f);
///         SmoothTime = 0.25f;
///     }
///
///     protected override void OnStart() =&gt; Follow(Scene.FindSingle&lt;Avatar&gt;());
/// }
/// </code>
/// </example>
public partial class Camera
{
    private bool _started;
    private Scene? _scene;

    // Whether this camera has settled in its scene. A Follow before then cuts at the first settle.
    private bool _settled;

    // Collapses the interpolated framing at the next settle.
    private bool _cut;

    private float _previousZoom = 1f;
    private Vector2 _previousOffset;

    // What the last settle framed. The region is empty until one has, and the map unset.
    private VisibilityFrame _visibility;
    private CanvasMap _canvasMap;

    /// <summary>
    /// The point the viewport is centred on, in world units. Each step settles it inside
    /// <see cref="Bounds"/>, or inside the rect easing toward them.
    /// </summary>
    /// <remarks>
    /// A frame drawn before this camera's first step reads the centre unconfined, and the renderer confines that
    /// frame to <see cref="Bounds"/>.
    /// </remarks>
    public Vector2 Center
    {
        get;
        set => field = Guard.Finite(value, nameof(value));
    }

    // Center at the previous fixed step, in world units. The engine saves it.
    internal Vector2 PreviousCenter { get; set; }

    /// <summary>
    /// How many world units the viewport spans. Zero until the scene or its camera sets it, and a
    /// non-positive span draws nothing.
    /// </summary>
    public Vector2 ViewportSize
    {
        get;
        set => field = Guard.Finite(value, nameof(value));
    }

    /// <summary>
    /// How <see cref="ViewportSize"/> adapts to an output whose aspect ratio differs from it, defaulting to
    /// <see cref="ViewportFit.Letterbox"/>.
    /// </summary>
    public ViewportFit Fit { get; set; }

    /// <summary>How many times the view magnifies the world, defaulting to 1.</summary>
    /// <remarks>At 2 it spans half of <see cref="ViewportSize"/>.</remarks>
    public float Zoom
    {
        get;
        set => field = Guard.Positive(value, nameof(value));
    } = 1f;

    /// <summary>
    /// How far the drawn view is moved after <see cref="Bounds"/> confine it, in world units. The game
    /// owns it, and the shake adds to it.
    /// </summary>
    /// <example>
    /// A recoil the game builds on it, a spring that kicks and settles:
    /// <code>
    /// private Vector2 _kick, _kickVelocity;
    ///
    /// public void Recoil(Vector2 push) =&gt; _kickVelocity += push;
    ///
    /// protected override void OnLateStep(in StepContext context)
    /// {
    ///     _kickVelocity += ((-_kick * 900f) - (_kickVelocity * 40f)) * context.DeltaSeconds;
    ///     _kick += _kickVelocity * context.DeltaSeconds;
    ///     Offset = _kick;
    /// }
    /// </code>
    /// </example>
    public Vector2 Offset
    {
        get;
        set => field = Guard.Finite(value, nameof(value));
    }

    /// <summary>
    /// The camera centre at which every entity sits where it was authored, moved by its
    /// <see cref="Entity.ScrollOffset"/>, whatever its <see cref="Entity.ScrollFactor"/>, or null for half of
    /// <see cref="ViewportSize"/>.
    /// </summary>
    /// <remarks>
    /// An entity with factor <c>f</c> and offset <c>o</c> draws moved by <c>(Centre - ScrollCenter) * (1 - f) + o</c>, where
    /// Centre is the centre of the world rect the frame places. Null reads <see cref="ViewportSize"/>
    /// before <see cref="Zoom"/> and before <see cref="Fit"/> widens it, and a camera centred on the
    /// first screen draws it as authored. Set it for a room whose first screen is elsewhere. A game that
    /// changes <see cref="ViewportSize"/> at run time sets it to keep every layer where it was.
    /// </remarks>
    [Authorable]
    public Vector2? ScrollCenter
    {
        get;

        set
        {
            if (value is { } center)
            {
                Guard.Finite(center, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// The world rect the frame draws: <see cref="ViewportSize"/> over <see cref="Zoom"/>, centred
    /// on <see cref="Center"/>, held inside <see cref="Bounds"/> or the rect easing toward them, and
    /// moved by <see cref="Offset"/> and, unless <see cref="ShakeMovesVisibleRegion"/> is false, the
    /// shake. The engine owns it and settles it once per step, after the follow and the shake.
    /// </summary>
    /// <remarks>
    /// An entity or component that reads it during its own step sees the region the previous step
    /// settled. Before this camera's first settle it answers for the camera as it stands, at the subject a
    /// <see cref="Follow"/> will cut to. It reads empty while this camera frames no scene, as in an opening scene's
    /// constructor and its entities' own starts, and whenever <see cref="ViewportSize"/> is not positive on both axes.
    /// Under every <see cref="Fit"/> it is the rect the host draws at the settled centre, less a shake that does not move
    /// it. Before the first settle, and in a step handed no output, it is the declared <see cref="ViewportSize"/> as
    /// <see cref="ViewportFit.Letterbox"/> frames it, which another fit's first settle on an output may widen or narrow.
    /// </remarks>
    public Rect VisibleRegion => Visibility.Region;

    internal VisibilityFrame Visibility
    {
        get
        {
            if (_settled || _scene is null)
            {
                return _visibility;
            }

            (Rect region, CanvasMap map) = Frame(null, shaken: ShakeMovesVisibleRegion);

            return new VisibilityFrame(region, map.Parallax);
        }
    }

    /// <summary>
    /// The <see cref="VisibleRegion"/> in a layer's world units, accounting for its scroll factor and offset.
    /// </summary>
    public Rect GetVisibleRegion(Vector2 scrollFactor, Vector2 scrollOffset = default)
    {
        Guard.Finite(scrollFactor, nameof(scrollFactor));
        Guard.Finite(scrollOffset, nameof(scrollOffset));
        return Visibility.ForLayer(scrollFactor, scrollOffset);
    }

    /// <summary>
    /// The entity positional sound is heard from, or null, the default, to hear it from the centre of
    /// <see cref="VisibleRegion"/>.
    /// </summary>
    /// <remarks>
    /// Each step hears from the entity's <see cref="Entity.WorldPosition"/> once the step has settled,
    /// whether or not the entity is paused or frozen. A step that finds it outside this camera's scene
    /// hears from the view's centre. Pan counts in widths of <see cref="VisibleRegion"/> wherever the
    /// listener stands.
    /// </remarks>
    /// <example>
    /// <code>
    /// protected override void OnStart()
    /// {
    ///     Avatar avatar = Scene.FindSingle&lt;Avatar&gt;();
    ///     Follow(avatar);
    ///     Listener = avatar;
    /// }
    /// </code>
    /// </example>
    public Entity? Listener { get; set; }

    /// <summary>
    /// When this camera steps against its scene's <see cref="Scene.Paused"/> and
    /// <see cref="Scene.Freeze"/>, defaulting to <see cref="StepMode.UnlessPaused"/>: a pause holds the
    /// framing and a freeze shakes on. A write takes effect from the next step.
    /// </summary>
    /// <remarks>
    /// A held step skips <see cref="OnLateStep"/>, and the follow, the bounds' transition and the shake
    /// stand still. A <see cref="Teleport"/> or a write to <see cref="Center"/> or <see cref="Offset"/>
    /// still lands.
    /// </remarks>
    public StepMode StepMode
    {
        get;

        set
        {
            if ((uint)value > (uint)StepMode.UnlessPaused)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The value names no StepMode. Pass one of its declared members.");
            }

            field = value;
        }
    } = StepMode.UnlessPaused;

    // Where this step hears positional sound from.
    internal Vector2 ListenerPosition =>
        Listener is { } listener && ReferenceEquals(listener.SceneOrNull, _scene) ? listener.WorldPosition : VisibleRegion.Center;

    /// <summary>The scene this camera frames.</summary>
    /// <exception cref="InvalidOperationException">This camera frames no scene.</exception>
    public Scene Scene => _scene ?? throw new InvalidOperationException(
        "This Camera frames no scene. Reach the scene from OnStart onward.");

    /// <summary>
    /// The scene this camera frames, or null while it frames none. A camera installed in a scene that
    /// has not opened its camera yet takes the handle when that scene does.
    /// </summary>
    public Scene? SceneOrNull
    {
        get => _scene;

        // Taking or losing the handle reopens framing. A camera carries no region into or out of a scene.
        internal set
        {
            _scene = value;
            _visibility = default;
            _settled = false;
        }
    }

    /// <summary>
    /// The world point drawn under <paramref name="canvasPoint"/>, a position in canvas pixels such as
    /// <see cref="Capsule.Input.InputState.Pointer"/>.
    /// </summary>
    /// <remarks>
    /// The conversion answers for the framing the last step settled, the one
    /// <see cref="VisibleRegion"/> holds. The host draws between that framing and the one before it.
    /// Before this camera's first settle it answers for the camera as it stands, letterboxed over
    /// <see cref="ViewportSize"/>. While <see cref="ViewportSize"/> is not positive on both axes nothing
    /// is drawn, and a canvas point converts to the same world point.
    /// </remarks>
    /// <example>
    /// <code>
    /// Vector2 target = Scene.Camera.CanvasToWorld(context.Input.Pointer);
    /// Vector2 toPointer = Vector2.Normalize(target - WorldPosition);
    /// </code>
    /// </example>
    public Vector2 CanvasToWorld(Vector2 canvasPoint) => CanvasToWorld(canvasPoint, Vector2.One);

    /// <summary>
    /// The point drawn under <paramref name="canvasPoint"/> on the layer of an entity whose
    /// <see cref="Entity.ScrollFactor"/> is <paramref name="scrollFactor"/>, in that entity's world units.
    /// </summary>
    /// <remarks>
    /// It answers for the settled framing, as <see cref="CanvasToWorld(Vector2)"/> does. For an entity with an
    /// <see cref="Entity.ScrollOffset"/>, subtract the offset from the result.
    /// </remarks>
    public Vector2 CanvasToWorld(Vector2 canvasPoint, Vector2 scrollFactor)
    {
        Guard.Finite(canvasPoint, nameof(canvasPoint));
        Guard.Finite(scrollFactor, nameof(scrollFactor));
        CanvasMap map = CurrentCanvasMap();

        return map.Origin + (canvasPoint * map.Scale) + LayerShift(map.Parallax, scrollFactor);
    }

    /// <summary>The position in canvas pixels at which <paramref name="worldPoint"/> is drawn.</summary>
    /// <remarks>
    /// It answers for the settled framing, as <see cref="CanvasToWorld(Vector2)"/> does, and a frame between two
    /// steps draws the view between two framings. A rect that keeps to a world point on every frame is a
    /// <see cref="UI.ScreenEntity"/> parented under the entity at that point.
    /// </remarks>
    public Vector2 WorldToCanvas(Vector2 worldPoint) => WorldToCanvas(worldPoint, Vector2.One);

    /// <summary>
    /// The position in canvas pixels at which <paramref name="worldPoint"/> is drawn on the layer of an
    /// entity whose <see cref="Entity.ScrollFactor"/> is <paramref name="scrollFactor"/>.
    /// </summary>
    /// <remarks>
    /// It answers for the settled framing, as <see cref="CanvasToWorld(Vector2)"/> does. For an entity with an
    /// <see cref="Entity.ScrollOffset"/>, add the offset to <paramref name="worldPoint"/> first.
    /// </remarks>
    public Vector2 WorldToCanvas(Vector2 worldPoint, Vector2 scrollFactor)
    {
        Guard.Finite(worldPoint, nameof(worldPoint));
        Guard.Finite(scrollFactor, nameof(scrollFactor));
        CanvasMap map = CurrentCanvasMap();

        return (worldPoint - LayerShift(map.Parallax, scrollFactor) - map.Origin) / map.Scale;
    }

    /// <summary>
    /// Cuts to <paramref name="center"/>. The frame this step draws interpolates no centre, zoom or offset.
    /// </summary>
    /// <remarks>
    /// The follow's deadzone recentres on <paramref name="center"/> and its lead restarts at zero. Then
    /// <see cref="OnTeleported"/> runs.
    /// </remarks>
    public void Teleport(Vector2 center)
    {
        Cut(center);
        OnTeleported();
    }

    /// <summary>
    /// Runs after <see cref="Teleport"/> cuts, whoever called it, but not for the cut a scene opens on.
    /// </summary>
    protected virtual void OnTeleported()
    {
    }

    private void Cut(Vector2 center)
    {
        _cutToSubject = false;
        Center = center;
        PreviousCenter = center;
        ResetFollow(center);
        _cut = true;
    }

    /// <summary>
    /// Steers this camera's framing for the step, before the follow and the shake settle it. Runs
    /// after every entity and component has stepped, after contacts settle and after the scene's own
    /// <see cref="Scene.OnLateStep"/>, before the step's deferred adds and removes land.
    /// </summary>
    /// <remarks>A step this camera's <see cref="StepMode"/> holds skips it.</remarks>
    protected internal virtual void OnLateStep(in StepContext context)
    {
    }

    /// <summary>
    /// Runs once for this camera's lifetime, before its first late step, and not again when the
    /// camera is reinstalled. Every entity its scene holds has started by then.
    /// </summary>
    /// <remarks>
    /// Find the subject to follow here. The opening camera runs this before <see cref="Scene.OnStart"/>.
    /// A camera installed in a scene that has already opened its camera runs this as it is installed.
    /// </remarks>
    protected internal virtual void OnStart()
    {
    }

    /// <summary>
    /// Fills this camera's panel in the debug overlay, as <see cref="Component.OnDebugPanel"/> describes.
    /// The engine writes <see cref="Center"/>, <see cref="Zoom"/>, <see cref="ViewportSize"/>,
    /// <see cref="Fit"/>, <see cref="Offset"/>, <see cref="Bounds"/>, <see cref="VisibleRegion"/>,
    /// <see cref="Subject"/> and <see cref="Listener"/> before this call.
    /// </summary>
    /// <example>
    /// <code>
    /// protected override void OnDebugPanel(DebugPanel panel)
    /// {
    ///     panel.Field("Lookahead", _lookahead);
    ///     panel.Command("Shake", () =&gt; Shake(1f));
    /// }
    /// </code>
    /// </example>
    protected internal virtual void OnDebugPanel(DebugPanel panel)
    {
    }

    // Draws the bounds confining the view and the deadzone on the Camera channel. The visible region is
    // the frame's own edges and says nothing.
    internal void OnDebugDraw()
    {
        DrawBounds();
        DrawDeadzone();
    }

    // The engine writes its own rows before the hook, which runs only once this camera has started.
    internal void RunDebugPanel(DebugPanel panel)
    {
        panel.Section("Camera");
        panel.Field("Center", Center);
        panel.Field("Zoom", Zoom);
        panel.Field("ViewportSize", ViewportSize);
        panel.Field("Fit", Fit);
        panel.Field("Offset", Offset);
        panel.Field("Bounds", Bounds is { } bounds ? DebugPanel.Format(bounds) : null);
        panel.Field("VisibleRegion", VisibleRegion);
        panel.Field("Subject", Subject);
        panel.Field("Listener", Listener);
        panel.Field("StepMode", StepMode);

        if (_started)
        {
            OnDebugPanel(panel);
        }
    }

    internal void SavePrevious()
    {
        PreviousCenter = Center;
        _previousConfine = _confine;
        _previousZoom = Zoom;
        _previousOffset = Offset + ShakeOffset;
    }

    // ScrollCenter, or half the declared viewport when unset.
    private Vector2 ResolvedScrollCenter => ScrollCenter ?? (ViewportSize / 2f);

    // What the renderer draws this camera as, and what the simulation measures visibility against.
    internal CameraView ToView() => new(PreviousCenter, Center, ViewportSize / Zoom, Fit, DrawnBounds, ResolvedScrollCenter)
    {
        PreviousSize = ViewportSize / _previousZoom,
        PreviousOffset = _previousOffset,
        Offset = Offset + ShakeOffset,
    };

    // The engine's half of the late step: the follow, the bounds, the shake, then the region the frame
    // will use, measured against the step's output. An empty output measures the declared span. A held
    // step keeps the follow's and the shake's state for the step that resumes, and its bounds take no time
    // but still confine a write or a snap. One host layout serves every measure. It reads only the view's
    // size and fit, and the settle changes neither.
    internal void Settle(in StepContext context, bool held)
    {
        CutToSubject();
        CameraView view = ToView();
        ScreenLayout? layout = HostLayout(view, context.Output);
        Vector2 span = layout?.Span ?? view.Size;
        if (held)
        {
            StepBounds(0f, span, context.Output);
        }
        else
        {
            StepFollow(context.DeltaSeconds, span);
            StepBounds(context.DeltaSeconds, span, context.Output);
            StepShake(context.DeltaSeconds);
        }

        if (_cut)
        {
            _cut = false;
            SavePrevious();
        }

        _settled = true;
        (Rect region, CanvasMap map) = Frame(layout, shaken: true);
        _canvasMap = map;

        // The canvas map stays the drawn picture's. A pointer lands where the player sees it.
        if (!ShakeMovesVisibleRegion && ShakeOffset != Vector2.Zero)
        {
            (region, map) = Frame(layout, shaken: false);
        }

        _visibility = new VisibilityFrame(region, map.Parallax);
    }

    private CanvasMap CurrentCanvasMap() => _settled ? _canvasMap : Frame(null, shaken: true).Map;

    // A layer at factor f is drawn as if the camera's centre sat at C + (c - C) * f, where C is the
    // resolved ScrollCenter and c the placed region's centre. A canvas point lands (C - c) * (1 - f)
    // away from its world point on that layer.
    private static Vector2 LayerShift(Vector2 parallax, Vector2 scrollFactor) =>
        parallax * (Vector2.One - scrollFactor);

    internal readonly record struct VisibilityFrame(Rect Region, Vector2 Parallax)
    {
        internal bool HasArea { get; } = !Region.IsEmpty;

        internal Rect ForLayer(Vector2 factor, Vector2 offset) =>
            HasArea ? Region.Translated(LayerShift(Parallax, factor) - offset) : Region;
    }

    // The region and canvas map of the frame the host draws through its layout. The region is the camera
    // placed at the layout's quantised span. With no layout the region is the declared span, and the
    // canvas is letterboxed over it as a surface of the canvas's own size would draw it. Unshaken, it
    // frames the camera with the shake taken out. A pending cut frames where it would land.
    private (Rect Region, CanvasMap Map) Frame(ScreenLayout? hostLayout, bool shaken)
    {
        if (!(ViewportSize.X > 0f) || !(ViewportSize.Y > 0f))
        {
            return (default, CanvasMap.Identity);
        }

        CameraView view = shaken ? ToView() : ToView() with { Offset = Offset };
        if (PendingCut is { } center)
        {
            view = view with { Center = center };
        }

        if (hostLayout is not { } layout)
        {
            return Declared(view);
        }

        // An output too small to place the world on falls back to the declared letterbox for the map.
        Rect region = view.Place(1f, layout.Span);

        return (region, CanvasMap.Resolve(layout, region, ResolvedScrollCenter) ?? Declared(view).Map);
    }

    // The host's layout of the frame on an output of this extent, or null when the output or the
    // viewport has no area. Its span is quantised to whole surface pixels.
    private ScreenLayout? HostLayout(in CameraView view, Vector2 output)
    {
        int width = (int)output.X;
        int height = (int)output.Y;

        if (width <= 0 || height <= 0 || !(view.Size.X > 0f) || !(view.Size.Y > 0f))
        {
            return null;
        }

        Run? run = _scene?.RunOrNull;

        return FrameLayout.Layout(run?.RenderResolution, view, Canvas, width, height, run?.Display.IntegerScaling ?? false);
    }

    // The declared span, with the canvas letterboxed over it.
    private (Rect Region, CanvasMap Map) Declared(in CameraView view)
    {
        Vector2 canvas = Canvas;
        ScreenLayout fitted = FrameLayout.Layout(
            null,
            view with { Fit = ViewportFit.Letterbox },
            canvas,
            Pixels(canvas.X),
            Pixels(canvas.Y),
            integerScaling: false);
        Rect region = view.Place(1f, fitted.Span);

        return (region, CanvasMap.Resolve(fitted, region, ResolvedScrollCenter) ?? CanvasMap.Identity);
    }

    private Vector2 Canvas => _scene?.RunOrNull?.Canvas ?? Run.StandardCanvas;

    private static int Pixels(float extent) => Math.Max(1, (int)MathF.Round(extent));

    // A canvas point c lands on the world at Origin + c * Scale. Origin is the world point under the
    // canvas's top-left corner, Scale the world units one canvas pixel spans, and Parallax the settled
    // scroll centre less the placed region's centre.
    private readonly record struct CanvasMap(Vector2 Origin, float Scale, Vector2 Parallax)
    {
        internal static CanvasMap Identity => new(Vector2.Zero, 1f, Vector2.Zero);

        // Canvas to surface: a screen layer drawn on the surface lands at OnSurface. Otherwise it lands
        // in the window at Layer, and the surface's present is undone from there. Surface to world:
        // the world's fit on the surface, from the region's corner.
        internal static CanvasMap? Resolve(in ScreenLayout layout, in Rect region, Vector2 scrollCenter)
        {
            ScreenPlacement onSurface = layout.ScreenOnSurface
                ? layout.OnSurface
                : layout.Present.Scale > 0f
                    ? new ScreenPlacement(
                        (layout.Layer.Origin - layout.Present.Origin) / layout.Present.Scale,
                        layout.Layer.Scale / layout.Present.Scale)
                    : default;
            Letterbox world = layout.World;

            if (!(onSurface.Scale > 0f) || world.IsEmpty || !(world.Scale > 0f))
            {
                return null;
            }

            Vector2 corner = new(region.Left, region.Top);

            return new CanvasMap(
                corner + ((onSurface.Origin - new Vector2(world.X, world.Y)) / world.Scale),
                onSurface.Scale / world.Scale,
                scrollCenter - (corner + (layout.Span / 2f)));
        }
    }

    internal void RunStart()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        OnStart();
    }
}
