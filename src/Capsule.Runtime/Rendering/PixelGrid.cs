using System.Numerics;

namespace Capsule.Runtime.Rendering;

// Point sampling fetches one texel per pixel centre. At a whole scale snapping keeps every texel
// boundary between centres, where float error cannot drop a column and double its neighbour. At any
// scale it keeps a snapped edge there, where two quads sharing it leave no pixel uncovered.
internal static class PixelGrid
{
    // Below what a display can show, above what float error at any plausible world extent reaches.
    private const double MidpointMargin = 1.0 / 32.0;

    // How finely the rounding resolves the camera's place within a pixel. The bias it makes adds exactly to any whole
    // count under 16384, wider than any surface, and a point within half a step of a rounding edge can round either way.
    private const double PhaseSteps = 1024.0;

    // The whole surface pixels value lands on from corner, the camera's unsnapped corner, at scale surface pixels per
    // world unit, as the vertex stage rounds it, in float. Corner is split into whole pixels and a bias, which
    // Rounding gives. A point on the world's pixel grid then counts exactly, and two such points a whole number of
    // pixels apart round alike wherever the corner sits. A point holding its offset from the corner holds its pixel.
    internal static Vector2 Pixels(Vector2 corner, Vector2 value, float scale)
    {
        (Vector2 origin, Vector2 bias) = Rounding(corner, scale);

        return Pixels(value, scale, origin, bias);
    }

    // The vertex stage's rounding: value at scale, less origin's whole pixels, plus bias, rounded down.
    internal static Vector2 Pixels(Vector2 value, float scale, Vector2 origin, Vector2 bias) => new(
        MathF.Floor(((value.X * scale) - origin.X) + bias.X),
        MathF.Floor(((value.Y * scale) - origin.Y) + bias.Y));

    // corner at scale as whole pixels, Origin, and what each count adds before rounding down, Bias: a half less the
    // corner's place within its pixel, in PhaseSteps, and less the midpoint margin. Taken in double.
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
        double phase = Math.Round((pixels - whole) * PhaseSteps) / PhaseSteps;

        return ((float)whole, (float)(0.5 - MidpointMargin - phase));
    }

    // value on the whole surface pixel nearest it at scale, in world units, where a pixel-perfect frame places the
    // corner its picture is drawn from.
    internal static Vector2 OnGrid(Vector2 value, float scale) => Whole(value * scale) / scale;

    // A pixels value rounded to a whole pixel by the midpoint rule.
    internal static Vector2 Whole(Vector2 pixels) => new(
        (float)Math.Floor(pixels.X + 0.5 - MidpointMargin),
        (float)Math.Floor(pixels.Y + 0.5 - MidpointMargin));
}
