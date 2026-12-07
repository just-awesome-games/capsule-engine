using System.Numerics;

namespace Capsule.Rendering;

// A convex outline in an entity's own units, held by the renderers that draw one, with the room to place it at both
// ends of the step. Setting one no longer than any it has held allocates nothing.
internal struct ConvexOutline
{
    // An edge within this share of the outline's size is rounding between two copies of one point, and a corner
    // within this share of a right angle is straight. Both scale with the outline, and the check reads the same at
    // any size.
    private const float RepeatedPoint = 1e-5f;
    private const double StraightCorner = 1e-4;

    private Vector2[]? _points;

    // The outline placed at both ends of the step, the previous points first.
    private Vector2[]? _placed;

    private int _count;

    internal readonly ReadOnlySpan<Vector2> Points => new(_points, 0, _count);

    internal readonly int Count => _count;

    internal void Set(ReadOnlySpan<Vector2> points)
    {
        RequireOutline(points);
        if (_points is null || _points.Length < points.Length)
        {
            _points = new Vector2[points.Length];
            _placed = new Vector2[points.Length * 2];
        }

        points.CopyTo(_points);
        _count = points.Length;
    }

    // The rect the outline covers once transform places it, or empty while there is no outline.
    internal readonly Rect Cover(in Transform2D transform)
    {
        if (_count == 0)
        {
            return default;
        }

        Vector2 min = transform.TransformPoint(_points![0]);
        Vector2 max = min;
        for (int index = 1; index < _count; index++)
        {
            Vector2 point = transform.TransformPoint(_points[index]);
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return Rect.FromCorners(min, max);
    }

    // Places the outline by both ends of the step into storage the next call overwrites.
    internal readonly void Place(in Transform2D previous, in Transform2D current, out ReadOnlySpan<Vector2> before, out ReadOnlySpan<Vector2> now)
    {
        Span<Vector2> from = _placed.AsSpan(0, _count);
        Span<Vector2> to = _placed.AsSpan(_count, _count);
        for (int index = 0; index < _count; index++)
        {
            from[index] = previous.TransformPoint(_points![index]);
            to[index] = current.TransformPoint(_points[index]);
        }

        before = from;
        now = to;
    }

    // Throws unless points are three or more, each finite, around a convex outline.
    private static void RequireOutline(ReadOnlySpan<Vector2> points)
    {
        if (points.Length < 3)
        {
            throw new ArgumentException($"A polygon takes three points or more, not {points.Length}.", nameof(points));
        }

        for (int index = 0; index < points.Length; index++)
        {
            _ = Guard.Finite(points[index], nameof(points));
        }

        RequireConvex(points);
    }

    // Throws unless the points turn one way at every corner and go once around. A turn is read between the edges
    // longer than a repeated point's, and a repeated point hides none. An outline that turns one way can still wind
    // twice, as a five-pointed star does, and then its edges' direction changes sign more than twice on an axis.
    private static void RequireConvex(ReadOnlySpan<Vector2> points)
    {
        float size = 0f;
        foreach (Vector2 point in points)
        {
            Vector2 away = Vector2.Abs(point - points[0]);
            size = MathF.Max(size, MathF.Max(away.X, away.Y));
        }

        float repeated = size * RepeatedPoint;
        int count = points.Length;
        int turn = 0;
        int firstStart = -1;
        Vector2 first = default;
        Vector2 last = default;
        Signs across = new(repeated);
        Signs down = new(repeated);
        for (int index = 0; index < count; index++)
        {
            Vector2 edge = points[(index + 1) % count] - points[index];
            if (MathF.Abs(edge.X) <= repeated && MathF.Abs(edge.Y) <= repeated)
            {
                continue;
            }

            if (firstStart < 0)
            {
                firstStart = index;
                first = edge;
            }
            else
            {
                turn = Turn(last, edge, index, turn);
            }

            last = edge;
            across.Add(edge.X);
            down.Add(edge.Y);
        }

        if (firstStart >= 0)
        {
            _ = Turn(last, first, firstStart, turn);
        }

        if (across.Changes > 2 || down.Changes > 2)
        {
            throw new ArgumentException(
                "The outline goes around more than once, and a polygon is convex. List its points once around a convex outline.",
                "points");
        }
    }

    // The side the outline turns to at point, from edge to next, which must be the side it has turned so far.
    private static int Turn(Vector2 edge, Vector2 next, int point, int turn)
    {
        double cross = ((double)edge.X * next.Y) - ((double)edge.Y * next.X);
        double straight = StraightCorner * Math.Sqrt((double)edge.LengthSquared() * next.LengthSquared());
        int side = cross > straight ? 1 : cross < -straight ? -1 : 0;
        if (side != 0 && turn != 0 && side != turn)
        {
            throw new ArgumentException(
                $"The outline turns back at point {point}, and a polygon is convex. List its points in order around a convex outline.",
                "points");
        }

        return side != 0 ? side : turn;
    }

    // The sign changes along a closed run of values, those within zero of zero counting as neither sign.
    private struct Signs(float zero)
    {
        private readonly float _zero = zero;
        private int _first;
        private int _last;
        private int _changes;

        internal readonly int Changes => _changes + (_first != 0 && _last != _first ? 1 : 0);

        internal void Add(float value)
        {
            int sign = value > _zero ? 1 : value < -_zero ? -1 : 0;
            if (sign == 0)
            {
                return;
            }

            if (_last != 0 && sign != _last)
            {
                _changes++;
            }

            _first = _first == 0 ? sign : _first;
            _last = sign;
        }
    }
}
