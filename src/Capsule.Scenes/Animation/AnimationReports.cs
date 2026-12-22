namespace Capsule.Animation;

// The event names an animator reports. What its last step reported stays readable until its next step, and what a Play,
// a Finish or a rewind reported since waits for that step. Each buffer holds a name once. An animator keeps one in a
// field, initialised with new(), and never copies it.
internal struct AnimationReports
{
    // Both buffers start at this many names unless told how many there are, and a step reporting more doubles them.
    private const int Initial = 4;

    private string[] _readable;
    private int _readableCount;
    private string[] _pending;
    private int _pendingCount;

    // The tick of the animator's last step, which made the readable reports.
    private long _steppedTick = -1;

    public AnimationReports()
        : this(Initial)
    {
    }

    // Buffers that hold names distinct names, which never grow when no more are reported.
    public AnimationReports(int names)
    {
        _readable = new string[Math.Max(names, 1)];
        _pending = new string[Math.Max(names, 1)];
    }

    internal readonly bool Any => _readableCount + _pendingCount > 0;

    // Grows both buffers to hold names distinct names as an owner binds. No step then grows them.
    internal void Reserve(int names)
    {
        if (_readable.Length < names)
        {
            Array.Resize(ref _readable, names);
            Array.Resize(ref _pending, names);
        }
    }

    // Opens the animator's step on tick. What was reported since its last step turns readable, and what that step
    // reported is forgotten. The buffers swap, which keeps a step allocation-free.
    internal void Roll(long tick)
    {
        _steppedTick = tick;
        (_readable, _pending) = (_pending, _readable);
        (_readableCount, _pendingCount) = (_pendingCount, _readableCount);
        Array.Clear(_pending, 0, _pendingCount);
        _pendingCount = 0;
    }

    internal void Clear()
    {
        _steppedTick = -1;
        Array.Clear(_readable, 0, _readableCount);
        _readableCount = 0;
        Array.Clear(_pending, 0, _pendingCount);
        _pendingCount = 0;
    }

    // Reports names readable at once, from inside the animator's step, or toward its next step when pending.
    internal void Report(ReadOnlySpan<string> names, bool pending)
    {
        foreach (string name in names)
        {
            Report(name, pending);
        }
    }

    internal void Report(string name, bool pending)
    {
        ref string[] names = ref pending ? ref _pending : ref _readable;
        ref int count = ref pending ? ref _pendingCount : ref _readableCount;
        if (Holds(names, count, name))
        {
            return;
        }

        if (count == names.Length)
        {
            Array.Resize(ref names, names.Length * 2);
        }

        names[count++] = name;
    }

    internal readonly bool Readable(string name) => Holds(_readable, _readableCount, name);

    // Whether the step on tick made the report, for a wait, which one still readable from an earlier step does not end.
    internal readonly bool MadeOn(long? tick, string name) => _steppedTick == tick && Readable(name);

    // Generated names are interned, and the ordinal comparison usually matches on reference first.
    private static bool Holds(string[] names, int count, string name)
    {
        for (int index = 0; index < count; index++)
        {
            if (string.Equals(names[index], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
