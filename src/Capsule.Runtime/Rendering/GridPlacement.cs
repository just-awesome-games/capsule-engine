using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Rendering;

namespace Capsule.Runtime.Rendering;

// Where the quads drawn next are placed, as the vertex stage reads it from SpriteUniforms. A point given at both
// ends of the step is interpolated by Alpha and lands at FrameCorner plus its offset from LayerCorner, the layer's
// unsnapped corner at Alpha, in world units. Where Grid is above zero the frame snaps, and that offset is rounded
// once to whole pixels at Grid, as PixelGrid.Pixels rounds it, from FrameCorner's whole pixel. A point is drawn
// within half a pixel and the midpoint margin of where it truly sits on the frame. One holding a fixed offset in
// surface pixels from the layer's corner holds its pixel, one moving one way across the view moves one way, and two
// on the world's pixel grid a whole number of pixels apart change pixel on the same frame. Scale is the surface
// pixels a unit spans, which a placement that does not snap still has.
internal readonly record struct GridPlacement(Vector2 LayerCorner, Vector2 FrameCorner, float Scale, float Grid, float Alpha)
{
    // Canvas pixels at grid surface pixels each, which hold still through the step, snapped where snap holds.
    internal static GridPlacement Canvas(float grid, bool snap, float alpha) =>
        new(Vector2.Zero, Vector2.Zero, grid, snap ? grid : 0f, alpha);

    // Where a point at previous and current lands, as the vertex stage places a sprite's pivot.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Vector2 Place(Vector2 previous, Vector2 current)
    {
        Vector2 at = StepInterpolation.Interpolate(previous, current, Alpha);
        if (!(Grid > 0f))
        {
            return FrameCorner + (at - LayerCorner);
        }

        return FrameCorner + (PixelGrid.Pixels(LayerCorner, at, Grid) / Grid);
    }

    // The world point drawn at pixels from FrameCorner, which maps a point on the frame back to the world. Where the
    // frame snaps, the world's pixel grid lands whole pixels from where it truly sits, and a point on the frame maps
    // back by that whole shift, onto what is drawn there.
    internal Vector2 PointAt(Vector2 pixels)
    {
        if (!(Grid > 0f))
        {
            return FrameCorner + (pixels / Scale);
        }

        (Vector2 origin, Vector2 bias) = PixelGrid.Rounding(LayerCorner, Grid);

        return (pixels + origin - new Vector2(MathF.Floor(bias.X), MathF.Floor(bias.Y))) / Grid;
    }
}
