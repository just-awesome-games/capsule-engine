using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Physics;
using Capsule.Scenes;

namespace Capsule.Rendering;

/// <summary>Draws its entity as one convex polygon of flat colour.</summary>
/// <remarks>
/// The points are in the entity's own units, placed by its world transform: its position, turn and scale.
/// Between steps each point moves in a straight line from where the entity's last step left it, and a new
/// outline shows from the step that sets it.
/// <para>
/// It draws the engine's white texel and loads no asset. The same points can shape a
/// <see cref="PolygonCollider2D"/>, and what is drawn is then what collides.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// ColorPolygon fill = Add(new ColorPolygon([Vector2.Zero, new Vector2(-40f, 120f), new Vector2(40f, 120f)])
/// {
///     Color = ColorRgba.Yellow,
///     Blend = BlendMode.Additive,
/// });
/// </code>
/// </example>
public sealed class ColorPolygon : Renderer
{
    private ConvexOutline _outline;

    /// <summary>The fill colour, in straight alpha. White and opaque by default.</summary>
    public ColorRgba Color { get; set; } = ColorRgba.White;

    /// <summary>How the polygon's colour combines with what is already drawn. Alpha by default.</summary>
    public BlendMode Blend { get; set; }

    /// <summary>A polygon with no points, which draws nothing until <see cref="SetPoints"/> gives it an outline.</summary>
    public ColorPolygon()
        : base(restsWhenStill: true)
    {
    }

    /// <summary>A polygon with the outline <paramref name="points"/> describes. See <see cref="SetPoints"/>.</summary>
    public ColorPolygon(ReadOnlySpan<Vector2> points)
        : this() => SetPoints(points);

    /// <summary>The outline's points in order, in the entity's own units. Empty until an outline is set.</summary>
    public ReadOnlySpan<Vector2> Points => _outline.Points;

    /// <summary>
    /// The rect the outline covers, under the rules <see cref="Renderer.Bounds"/> states. Reads empty while the
    /// polygon has no outline.
    /// </summary>
    public override Rect Bounds => Entity is null ? default : _outline.Cover(RenderTransform);

    /// <summary>Replaces the outline with a copy of <paramref name="points"/>, in the entity's own units.</summary>
    /// <remarks>
    /// The points run in order around a convex outline, either way round, three of them or more. Points along
    /// one line, and an outline with no area, are allowed and draw nothing where they have no width, as a shape
    /// that opens from nothing does. An outline no longer than one the polygon has held allocates nothing.
    /// </remarks>
    public void SetPoints(ReadOnlySpan<Vector2> points)
    {
        _outline.Set(points);
        Wake();
    }

    /// <inheritdoc/>
    protected internal override void Draw(FrameView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        if (_outline.Count == 0)
        {
            return;
        }

        _outline.Place(PreviousRenderTransform, RenderTransform, out ReadOnlySpan<Vector2> before, out ReadOnlySpan<Vector2> now);

        view.Add(new PolygonIntent(before, now, Color, Blend));
    }

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        base.OnDebugPanel(panel);
        panel.Field("Points", _outline.Count);
        panel.Field("Color", Color);
        panel.Field("Blend", Blend.ToString());
    }
}
