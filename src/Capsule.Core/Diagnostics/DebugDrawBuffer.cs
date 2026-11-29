using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Rendering;

namespace Capsule.Diagnostics;

// One straight segment a DebugDraw call decomposed to. A null Color takes the channel's colour, resolved
// when drawn. Motion is how far the followed thing moved this step. The host can place the segment
// where that thing is drawn between steps. A segment is kept until the settled tick passes ExpiresAtTick.
// Owner is what the host stamped while it ran the draw's hook, or null for a draw from anywhere else.
internal readonly record struct DebugDrawSegment(
    string Channel,
    Vector2 A,
    Vector2 B,
    ColorRgba? Color,
    long ExpiresAtTick,
    Vector2 Motion,
    object? Owner);

// One label with its top-left corner at Position. Color, Motion, expiry and Owner work as a segment's do.
internal readonly record struct DebugDrawLabel(
    string Channel,
    Vector2 Position,
    string Text,
    ColorRgba? Color,
    long ExpiresAtTick,
    Vector2 Motion,
    object? Owner);

// Where DebugDraw calls land once a host attaches it: the live segments and labels, the channels that
// have emitted so far, and the tick a new draw expires against. The host settles it once per frame at the
// scheduler's tick, which prunes what has expired and stamps what the next step emits. It is
// single-threaded, like the simulation that writes it.
internal sealed class DebugDrawBuffer
{
    private readonly List<DebugDrawSegment> _segments = [];
    private readonly List<DebugDrawLabel> _labels = [];
    private readonly HashSet<string> _channels = new(StringComparer.Ordinal);
    private long _tick;

    // The host stamps the owner of the draws that follow, typed as an object because Core does not know the
    // scene's types. Game code cannot read it.
    internal object? Owner { get; set; }

    internal ReadOnlySpan<DebugDrawSegment> Segments => CollectionsMarshal.AsSpan(_segments);

    internal ReadOnlySpan<DebugDrawLabel> Labels => CollectionsMarshal.AsSpan(_labels);

    // Every channel that has emitted since the buffer was created, in no order.
    internal IReadOnlyCollection<string> Channels => _channels;

    // The tick the most recent draw was stamped against, which is the step it was emitted during, or
    // long.MinValue while nothing has emitted. A host reads it to learn whether the settled frame's step
    // already drew into this buffer.
    internal long EmittedTick { get; private set; } = long.MinValue;

    internal void Segment(string channel, Vector2 a, Vector2 b, ColorRgba? color, int steps, Vector2 motion)
    {
        _channels.Add(channel);
        EmittedTick = _tick;
        _segments.Add(new DebugDrawSegment(channel, a, b, color, ExpiryFor(steps), motion, Owner));
    }

    internal void Label(string channel, Vector2 position, string text, ColorRgba? color, int steps, Vector2 motion)
    {
        _channels.Add(channel);
        EmittedTick = _tick;
        _labels.Add(new DebugDrawLabel(channel, position, text, color, ExpiryFor(steps), motion, Owner));
    }

    // tick is the scheduler's settled tick, which the next step will run. A draw emitted during step N
    // for one step expires at N + 1. It shows on the frame settled after step N and is gone once step
    // N + 1 has run.
    internal void Settle(long tick)
    {
        _tick = tick;

        // Compacted in place. The lists keep their capacity and a warm buffer allocates nothing.
        Span<DebugDrawSegment> segments = CollectionsMarshal.AsSpan(_segments);
        int keptSegments = 0;
        for (int index = 0; index < segments.Length; index++)
        {
            if (segments[index].ExpiresAtTick >= tick)
            {
                segments[keptSegments++] = segments[index];
            }
        }

        _segments.RemoveRange(keptSegments, segments.Length - keptSegments);

        Span<DebugDrawLabel> labels = CollectionsMarshal.AsSpan(_labels);
        int keptLabels = 0;
        for (int index = 0; index < labels.Length; index++)
        {
            if (labels[index].ExpiresAtTick >= tick)
            {
                labels[keptLabels++] = labels[index];
            }
        }

        _labels.RemoveRange(keptLabels, labels.Length - keptLabels);
    }

    // Drops every draw and the owner they carry, as the scene that drew them is left. The channels stay
    // listed, and the next step or held pass emits afresh.
    internal void Clear()
    {
        _segments.Clear();
        _labels.Clear();
        Owner = null;
        EmittedTick = long.MinValue;
    }

    private long ExpiryFor(int steps) => _tick + Math.Max(steps, 1);
}
