namespace Capsule.Animation;

/// <summary>
/// One animation of an <see cref="AnimationLibrary"/>: keys at ticks on an entity, its named parts and the library's
/// channels, and events at ticks, played once or on a loop.
/// </summary>
/// <remarks>
/// A clip is immutable and identified by instance. Every animator playing it shares the one instance and keeps its own
/// position. Only an animator built on the clip's own library plays it.
/// </remarks>
public sealed partial class AnimationClip
{
    /// <summary>The clip's name, as its library declares it.</summary>
    public string Name { get; }

    /// <summary>The ticks one pass takes. A clip that doesn't loop finishes on the step it shows this tick.</summary>
    public int Duration { get; }

    /// <summary>Whether the clip wraps from its last tick back to its first, and never finishes.</summary>
    public bool Loop { get; }

    internal AnimationLibrary Library { get; set; } = null!;

    internal AnimationTrack[] Tracks { get; }

    // Each event's tick, ascending, and its name as the library declares it.
    internal int[] EventTicks { get; }

    internal string[] EventNames { get; }

    internal AnimationClip(string name, int duration, bool loop, AnimationTrack[] tracks, int[] eventTicks, string[] eventNames)
    {
        Name = name;
        Duration = duration;
        Loop = loop;
        Tracks = tracks;
        EventTicks = eventTicks;
        EventNames = eventNames;
    }

    // Whether a key or event at tick lies in a clip of duration ticks: before the duration in one that loops, and up to it
    // otherwise.
    internal static bool Spans(int tick, int duration, bool loop) => tick >= 0 && (loop ? tick < duration : tick <= duration);
}
