using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Rendering;

namespace Capsule.Runtime.Rendering;

// Point sampling fetches one texel per pixel centre. At a whole scale snapping keeps every texel
// boundary between centres, where float error cannot drop a column and double its neighbour. At any
// scale it keeps a snapped edge there, where two quads sharing it leave no pixel uncovered.
internal static class PixelGrid
{
    // Below what a display can show, above what float error at any plausible world extent reaches.
    private const double MidpointMargin = 1.0 / 32.0;

    // The whole surface pixels value lands on from corner, the camera's unsnapped corner, at scale surface pixels per
    // world unit, as the vertex stage rounds it, in float. Corner is split into whole pixels and a bias, which
    // Rounding gives. A point on the world's pixel grid then counts exactly, and two such points a whole number of
    // pixels apart round alike wherever the corner sits. A point holding its offset from the corner holds its pixel.
    internal static Vector2 Pixels(Vector2 corner, Vector2 value, float scale)
    {
        (Vector2 origin, Vector2 bias) = Rounding(corner, scale);
        Vector2 offset = (value * scale) - origin;

        return new Vector2(Pixel(offset.X, bias.X), Pixel(offset.Y, bias.Y));
    }

    // The bias applies to the fraction so the rounding threshold stays the same across the viewport.
    private static float Pixel(float offset, float bias)
    {
        float whole = MathF.Floor(offset);
        return whole + MathF.Floor((offset - whole) + bias);
    }

    // The corner at scale is split into whole surface pixels and a bias for the fractional offset.
    // The bias is a half pixel less the midpoint margin and the corner's fraction, taken in double.
    internal static (Vector2 Origin, Vector2 Bias) Rounding(Vector2 corner, float scale)
    {
        (float originX, float biasX) = Rounding(corner.X, scale);
        (float originY, float biasY) = Rounding(corner.Y, scale);

        return (new Vector2(originX, originY), new Vector2(biasX, biasY));
    }

    private static (float Origin, float Bias) Rounding(float corner, float scale)
    {
        double pixels = (double)corner * scale;
        double whole = Math.Floor(pixels);
        return ((float)whole, (float)(0.5 - MidpointMargin - (pixels - whole)));
    }

    // value on the whole surface pixel nearest it at scale, in world units, where a pixel-perfect frame places the
    // corner its picture is drawn from.
    internal static Vector2 OnGrid(Vector2 value, float scale) => Whole(value * scale) / scale;

    // A pixels value rounded to a whole pixel by the midpoint rule.
    internal static Vector2 Whole(Vector2 pixels) => new(
        (float)Math.Floor(pixels.X + 0.5 - MidpointMargin),
        (float)Math.Floor(pixels.Y + 0.5 - MidpointMargin));
}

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
