using Capsule.Rendering;

namespace Capsule.Animation;

// What one track of a clip keys: a property of the animator's entity or of one of its parts, or a channel.
internal enum AnimationProperty : byte
{
    Position,
    Rotation,
    Scale,
    Tint,
    ZIndex,
    Visible,
    FlipX,
    FlipY,
    Sprite,
    Channel,
}

// One property's keys in a clip, each at a tick, with how it moves to the next. Every animator playing the clip shares
// the track and keeps its own position.
internal sealed class AnimationTrack
{
    // The key mode that holds a key's value until the next key. Any other mode is 1 + the Ease it blends by.
    internal const byte Step = 0;

    // Ascending ticks, each key's mode, and each key's value as Width floats. A colour is its four channels, a sprite
    // a frame's index or a clip's index as -1 - index, and a flag 1 or 0.
    private readonly int[] _ticks;
    private readonly byte[] _modes;
    private readonly float[] _values;

    // The library target the track keys, 0 for the animator's own entity, or the channel's index.
    internal int Target { get; }

    internal AnimationProperty Property { get; }

    // The library's owned property the track writes.
    internal int Slot { get; set; }

    // The floats one value takes.
    internal int Width { get; }

    internal AnimationTrack(int target, AnimationProperty property, int[] ticks, byte[] modes, float[] values)
    {
        Target = target;
        Property = property;
        Width = WidthOf(property);
        _ticks = ticks;
        _modes = modes;
        _values = values;
    }

    internal static int WidthOf(AnimationProperty property) => property switch
    {
        AnimationProperty.Position or AnimationProperty.Scale => 2,
        AnimationProperty.Tint => 4,
        _ => 1,
    };

    // The tick of the key in force at tick: the last at or before it, or the first before any.
    internal int KeyTickAt(int tick) => _ticks[Math.Max(KeyAt(tick), 0)];

    // The tick of the first key after tick, or int.MaxValue past the last.
    internal int NextKeyTick(int tick)
    {
        int key = KeyAt(tick) + 1;
        return key < _ticks.Length ? _ticks[key] : int.MaxValue;
    }

    // Writes the value at tick into value, and returns the first later tick whose value can differ. Before the first
    // key the first key's value holds. After the last, a clip that doesn't loop holds it, and a looping clip moves it
    // toward the first key's, reached at the clip's end.
    internal int Sample(int tick, int duration, bool loop, Span<float> value)
    {
        int key = KeyAt(tick);
        if (key < 0)
        {
            Copy(0, value);
            return _ticks[0];
        }

        int last = _ticks.Length - 1;
        int next = key < last ? key + 1 : 0;
        int end = key < last ? _ticks[next] : loop ? duration : int.MaxValue;
        if (_modes[key] == Step || end == int.MaxValue || Same(key, next))
        {
            Copy(key, value);
            return end;
        }

        int start = _ticks[key];
        Blend(key, next, Easing.Apply((Ease)(_modes[key] - 1), (tick - start) / (float)(end - start)), value);
        return tick + 1;
    }

    // The last key at or before tick, or -1 before the first.
    private int KeyAt(int tick)
    {
        int key = Array.BinarySearch(_ticks, tick);
        return key < 0 ? ~key - 1 : key;
    }

    private void Copy(int key, Span<float> value) => _values.AsSpan(key * Width, Width).CopyTo(value);

    private bool Same(int a, int b) => _values.AsSpan(a * Width, Width).SequenceEqual(_values.AsSpan(b * Width, Width));

    // A blend weighs both keys as from * (1 - t) + to * t, which is IEEE-exact on every platform. A colour blends as
    // ColorRgba.Lerp does.
    private void Blend(int from, int to, float t, Span<float> value)
    {
        int a = from * Width;
        int b = to * Width;
        if (Property == AnimationProperty.Tint)
        {
            ColorRgba blended = ColorRgba.Lerp(Color(a), Color(b), t);
            value[0] = blended.R;
            value[1] = blended.G;
            value[2] = blended.B;
            value[3] = blended.A;
            return;
        }

        for (int i = 0; i < Width; i++)
        {
            float x = _values[a + i];
            float y = _values[b + i];
            value[i] = x == y ? x : (x * (1f - t)) + (y * t);
        }
    }

    private ColorRgba Color(int at) => new((byte)_values[at], (byte)_values[at + 1], (byte)_values[at + 2], (byte)_values[at + 3]);
}
