namespace Capsule.Rendering;

// One axis of a tiled sprite: the copies to emit, as indices from the authored frame at 0, and how far
// the copy at Last reaches. LastExtent is a full Period, or less where the extent cuts it short. Dropped is how
// many texels the run's start cuts from the near edge of the copy at First. Truncated marks a range the cap
// stopped short of the copies it asked for.
internal readonly record struct TileRange(int First, int Last, float Period, float LastExtent, bool Truncated = false, int Dropped = 0)
{
    // The cap on copies emitted per axis, whatever the extent and cull region ask for. Without it, a large
    // finite extent over a small period yields a copy count no frame can hold.
    private const int MaxCopies = 1024;

    // extent is the tiling on this axis, non-negative and possibly infinite. period is the drawn frame's
    // extent, low and high are the edges of the frame's swept rect, and the cull edges bound the region a
    // copy must touch to be worth emitting. The cull edges are read only while culled. kept, where it is shorter
    // than a finite extent, keeps only that much of the run, placed by from, in whole texels of a frame texels wide.
    internal static TileRange ForAxis(
        float extent,
        float period,
        float low,
        float high,
        bool culled,
        float cullLow,
        float cullHigh,
        float kept = float.PositiveInfinity,
        FillFrom from = FillFrom.Start,
        int texels = 1)
    {
        if (extent == 0f)
        {
            return new TileRange(0, 0, period, period);
        }

        // Copy k sweeps [low + k period, high + k period], and touches the cull region on the open overlap
        // the sprite cull uses. Clamped to int before the cast, because a tiny period against a far region
        // divides past what an int holds. The top stops one short of int.MaxValue, where a loop's step
        // past Last would wrap.
        int first = int.MinValue;
        int last = int.MaxValue;
        if (culled)
        {
            first = (int)Math.Clamp(Math.Floor((cullLow - high) / period) + 1, int.MinValue, int.MaxValue - 1);
            last = (int)Math.Clamp(Math.Ceiling((cullHigh - low) / period) - 1, int.MinValue, int.MaxValue - 1);
        }

        if (float.IsPositiveInfinity(extent))
        {
            return culled ? Bounded(first, last, period, period) : new TileRange(0, 0, period, period);
        }

        int count = (int)Math.Clamp(Math.Ceiling(extent / period), 1, int.MaxValue);
        float lastExtent = extent - ((count - 1) * period);
        if (!(kept < extent))
        {
            return Bounded(Math.Max(first, 0), Math.Min(last, count - 1), period, lastExtent, count - 1);
        }

        // The share kept is rounded once, to whole texels of the run as drawn, and placed in it.
        float texelSize = period / texels;
        long end = ((count - 1) * (long)texels) + Texels(lastExtent, texelSize, texels);
        (long start, long share) = Keep(kept / texelSize, end, from);
        if (share == 0)
        {
            return new TileRange(1, 0, period, period);
        }

        long stop = start + share;
        int head = (int)(start / texels);
        int final = (int)((stop - 1) / texels);
        float finalExtent = (stop - (final * (long)texels)) * texelSize;
        TileRange range = Bounded(Math.Max(first, head), Math.Min(last, final), period, finalExtent, final);

        // The start cuts short only the run's first copy, as the stop does its final one.
        return range.First == head ? range with { Dropped = (int)(start % texels) } : range;
    }

    // The whole texels kept of a span texels long for requested texels, and how many the span's drawn start drops
    // before them. A share from either end is the request rounded to the nearest. A share from the center drops the
    // same count from each end and keeps the span's parity. A request that rounds to no texel keeps none.
    internal static (long Start, long Share) Keep(float requested, long texels, FillFrom from)
    {
        if (from == FillFrom.Center && MathF.Round(requested) > 0f)
        {
            long dropped = Math.Clamp((long)MathF.Round((texels - requested) / 2f), 0, (texels - 1) / 2);

            return (dropped, texels - (2 * dropped));
        }

        long share = Math.Clamp((long)MathF.Round(requested), 0, texels);

        return (from == FillFrom.End ? texels - share : 0, share);
    }

    // The whole texels of texelSize that extent covers, to the nearest and at most texels.
    internal static int Texels(float extent, float texelSize, int texels) =>
        (int)Math.Clamp((long)MathF.Round(extent / texelSize), 0, texels);

    // The texel span copy index draws of a region starting at origin and texels wide, cropped to
    // LastExtent on the copy at Last and by Dropped on the copy at First, and how many texels the copy's near edge
    // drops. The crops count from the frame's edges as drawn, which on a flipped axis are the region's far
    // edges.
    internal (int Offset, int Texels, int Dropped) Crop(int index, int origin, int texels, float texelSize, bool flipped)
    {
        bool cutsEnd = index == Last && LastExtent < Period;
        bool cutsStart = index == First && Dropped > 0;
        if (!cutsEnd && !cutsStart)
        {
            return (origin, texels, 0);
        }

        int end = cutsEnd ? Texels(LastExtent, texelSize, texels) : texels;
        int dropped = cutsStart ? Dropped : 0;
        int kept = Math.Max(end - dropped, 0);

        return (flipped ? origin + texels - end : origin + dropped, kept, dropped);
    }

    // The extent cuts short only the run's final copy. A cull or the cap that stops the range before it
    // leaves the copy at Last whole.
    private static TileRange Bounded(int first, int last, float period, float lastExtent, int final = int.MaxValue)
    {
        int bounded = (int)Math.Min((long)last, (long)first + MaxCopies - 1);

        return new TileRange(first, bounded, period, bounded == final ? lastExtent : period, bounded < last);
    }

    internal bool Holds(int index) => index >= First && index <= Last;
}
