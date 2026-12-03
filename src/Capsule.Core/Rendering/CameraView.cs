using System.Numerics;

namespace Capsule.Rendering;

/// <summary>
/// A world-space viewport. The renderer interpolates its centre, size and offset between fixed
/// steps and resolves the size against the output's shape per <see cref="Fit"/>.
/// </summary>
/// <remarks>The scale is the same on both axes. A non-positive size draws nothing.</remarks>
/// <param name="PreviousCenter">The centre as of the previous fixed step.</param>
/// <param name="Center">
/// The centre as of the current fixed step, before <see cref="Bounds"/> confine it. A frame drawn before the
/// camera's first step carries the camera's unconfined centre, such as its follow target, and the renderer
/// applies <see cref="Bounds"/>. <see cref="SweptBounds"/> reports the region after they confine it.
/// </param>
/// <param name="Size">World units the viewport spans as of the current fixed step, read per <see cref="Fit"/>.</param>
/// <param name="Fit">How <see cref="Size"/> answers an output of a different aspect ratio.</param>
/// <param name="Bounds">The world rect the visible region is confined to, or null to leave it free.</param>
/// <param name="ScrollCenter">
/// The centre a scroll factor moves nothing at. An entity with a factor of <c>f</c> and an offset of <c>o</c> is
/// drawn as if by this view centred at <c>ScrollCenter + (Centre - ScrollCenter) * f - o</c>, where the centre is
/// that of the world rect the frame places.
/// </param>
public readonly record struct CameraView(
    Vector2 PreviousCenter,
    Vector2 Center,
    Vector2 Size,
    ViewportFit Fit = ViewportFit.Letterbox,
    Rect? Bounds = null,
    Vector2 ScrollCenter = default)
{
    // How far from square an output may be before a fit that follows its aspect reveals world this view
    // culled. A step's render intent is drawn on whatever output the frame has by then. A fit other
    // than Letterbox is culled against this ceiling rather than any one output.
    internal const float CullAspectCeiling = 4f;

    /// <summary><see cref="Size"/> as of the previous fixed step, which defaults to <see cref="Size"/>.</summary>
    public Vector2 PreviousSize { get; init; } = Size;

    /// <summary>
    /// How far the view is moved after <see cref="Bounds"/> confine it, in world units, as of the previous
    /// fixed step.
    /// </summary>
    public Vector2 PreviousOffset { get; init; }

    /// <summary>
    /// How far the view is moved after <see cref="Bounds"/> confine it, in world units, as of the current
    /// fixed step.
    /// </summary>
    public Vector2 Offset { get; init; }

    /// <summary>A view that does not interpolate, with the previous and current centre at one point.</summary>
    public CameraView(Vector2 center, Vector2 size)
        : this(center, center, size)
    {
    }

    /// <summary>
    /// The union of the viewport regions this view resolves to across a step, which culling tests
    /// against. <see cref="Bounds"/> confine it as they confine a drawn frame, and a
    /// <see cref="Fit"/> other than <see cref="ViewportFit.Letterbox"/> widens it to cover any
    /// output up to four times as wide as it is tall, or as tall as it is wide.
    /// </summary>
    public Rect SweptBounds
    {
        get
        {
            Vector2 halfSize = CullSpan() / 2f;
            Vector2 low = Vector2.Min(PreviousCenter, Center);
            Vector2 high = Vector2.Max(PreviousCenter, Center);

            // Confining is a clamp and monotone in the centre. Confining the two endpoints covers
            // every centre the frame interpolates between them, and confining at the widest span covers
            // every narrower span an output or an interpolated size could ask for.
            if (Bounds is { } bounds)
            {
                low = Confine(low, halfSize, bounds);
                high = Confine(high, halfSize, bounds);
            }

            return Rect.Sweep(
                low + Vector2.Min(PreviousOffset, Offset),
                high + Vector2.Max(PreviousOffset, Offset),
                halfSize);
        }
    }

    // The world rect this view shows on an output of outputSize pixels. The centre, size and offset are
    // interpolated by alpha, where 0 draws the previous step and 1 the current one. The size is
    // resolved against the output's aspect per Fit, the rect is confined to Bounds, and the offset moves
    // it last. Only the output's aspect is read. An output with no area falls back to Letterbox, and a
    // Size not positive on both axes gives an empty rect.
    internal Rect Resolve(float alpha, Vector2 outputSize)
    {
        CameraView still = At(alpha);

        return still.Place(1f, still.ResolveSpan(outputSize));
    }

    // This view as drawn at alpha, with nothing left to interpolate. A frame is laid out against it and
    // resolves the interpolated size.
    internal CameraView At(float alpha)
    {
        Vector2 center = StepInterpolation.Interpolate(PreviousCenter, Center, alpha);
        Vector2 size = StepInterpolation.Interpolate(PreviousSize, Size, alpha);
        Vector2 offset = StepInterpolation.Interpolate(PreviousOffset, Offset, alpha);

        return this with
        {
            PreviousCenter = center,
            Center = center,
            PreviousSize = size,
            Size = size,
            PreviousOffset = offset,
            Offset = offset,
        };
    }

    // The world rect this view shows across span world units, with the centre and offset interpolated
    // by alpha, confined to Bounds and then offset as Resolve places it. The renderer calls this with
    // ResolveSpan's span quantised down to whole surface pixels. What it draws agrees with this rect,
    // and the placed span stays within what SweptBounds covers.
    internal Rect Place(float alpha, Vector2 span)
    {
        // Negated comparisons reject a NaN span along with the non-positive ones.
        if (!(Size.X > 0f) || !(Size.Y > 0f))
        {
            return default;
        }

        Vector2 half = span / 2f;
        Vector2 center = StepInterpolation.Interpolate(PreviousCenter, Center, alpha);

        if (Bounds is { } bounds)
        {
            center = Confine(center, half, bounds);
        }

        center += StepInterpolation.Interpolate(PreviousOffset, Offset, alpha);

        return Rect.FromCorners(center - half, center + half);
    }

    // The world units this view spans on an output of outputSize pixels, per Fit. This is the span
    // Resolve places at an alpha of 1. Take the span from here, not from the resolved rect's edges.
    // Subtracting those edges loses precision far from the origin. Size comes back unchanged under
    // Letterbox or for an output with no area.
    internal Vector2 ResolveSpan(Vector2 outputSize)
    {
        if (Fit == ViewportFit.Letterbox || !(outputSize.X > 0f) || !(outputSize.Y > 0f))
        {
            return Size;
        }

        float aspect = outputSize.X / outputSize.Y;

        if (Fit == ViewportFit.FixedHeight)
        {
            return new Vector2(Size.Y * aspect, Size.Y);
        }

        // Expand grows whichever axis the output has slack on and holds the other at its declared
        // minimum. The scale matches what the binding axis would have given.
        return aspect > Size.X / Size.Y
            ? new Vector2(Size.Y * aspect, Size.Y)
            : new Vector2(Size.X, Size.X / aspect);
    }

    // The view an entity with this scroll factor is drawn by, shaped so its SweptBounds cover every rect
    // the frame can draw that entity's layer at. A frame places the real view at a span s' no wider than
    // the cull span s, inside SweptBounds [Kmin, Kmax]. Its centre c lies in
    // [Kmin + s'/2, Kmax - s'/2]. The layer's rect is s' wide about C + (c - C) f, where C is
    // ScrollCenter. Mapping the two ends of SweptBounds by f and widening each side by
    // s max(0, 1 - |f|) / 2 covers it for every s' and either sign of f. That range is never narrower
    // than s. A view of the cull size centred s/2 inside each end sweeps exactly it. An offset moves the drawing
    // forward and the view back by the same amount.
    internal CameraView ScrolledBy(Vector2 factor, Vector2 offset)
    {
        Rect swept = SweptBounds;
        Vector2 span = CullSpan();
        Vector2 near = ScrollCenter + ((new Vector2(swept.Left, swept.Top) - ScrollCenter) * factor) - offset;
        Vector2 far = ScrollCenter + ((new Vector2(swept.Right, swept.Bottom) - ScrollCenter) * factor) - offset;
        Vector2 margin = span * Vector2.Max(Vector2.Zero, Vector2.One - Vector2.Abs(factor)) / 2f;
        Vector2 half = span / 2f;

        return new CameraView(
            Vector2.Min(near, far) - margin + half,
            Vector2.Max(near, far) + margin - half,
            CullSize(),
            Fit,
            Bounds: null,
            ScrollCenter);
    }

    // The larger of the two sizes on each axis, which covers every size interpolated between them.
    private Vector2 CullSize() => Vector2.Max(PreviousSize, Size);

    private Vector2 CullSpan()
    {
        Vector2 size = CullSize();

        return Fit switch
        {
            ViewportFit.FixedHeight => new Vector2(MathF.Max(size.X, size.Y * CullAspectCeiling), size.Y),
            ViewportFit.Expand => new Vector2(
                MathF.Max(size.X, size.Y * CullAspectCeiling),
                MathF.Max(size.Y, size.X * CullAspectCeiling)),
            _ => size,
        };
    }

    internal static Vector2 Confine(Vector2 center, Vector2 half, in Rect bounds) => new(
        Confine(center.X, half.X, bounds.Left, bounds.Right),
        Confine(center.Y, half.Y, bounds.Top, bounds.Bottom));

    // A span the bounds cannot hold is centred on them. Clamping it would pin one edge and show world
    // past the other.
    private static float Confine(float center, float half, float low, float high) =>
        high - low <= half * 2f
            ? (low + high) / 2f
            : Math.Clamp(center, low + half, high - half);
}
