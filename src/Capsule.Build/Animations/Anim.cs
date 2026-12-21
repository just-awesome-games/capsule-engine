using Capsule.Animation;

namespace Capsule.Build.Animations;

/// <summary>One validated animation library, in the order the runtime tables take it.</summary>
/// <param name="Frames">Each sheet frame a sprite value names, which a value's index reaches.</param>
/// <param name="SpriteClips">Each sheet clip a sprite value names, which a value of -1 - its index reaches.</param>
/// <param name="Owned">Each property the library owns, the targets' first and the channels' last.</param>
internal readonly record struct Anim(
    string[] Parts,
    string[] Channels,
    string[] Events,
    SheetMember[] Frames,
    SheetMember[] SpriteClips,
    AnimOwned[] Owned,
    AnimClip[] Clips);

/// <summary>A frame or a clip of a sheet, by the sheet's key and its own name.</summary>
internal readonly record struct SheetMember(string Sheet, string Name);

/// <summary>A property the library owns.</summary>
/// <param name="Target">0 for the animator's entity, i + 1 for part i, or a channel's index.</param>
/// <param name="Rest">The value the library declares at rest, or null for what the target shows as an animator binds.</param>
internal readonly record struct AnimOwned(int Target, AnimationProperty Property, float[]? Rest);

/// <summary>One clip, with its events in ascending ticks.</summary>
/// <param name="EventNames">Each event's index in the library's events.</param>
internal readonly record struct AnimClip(string Name, int Duration, bool Loop, AnimTrack[] Tracks, int[] EventTicks, int[] EventNames);

/// <summary>One property's keys in a clip, in ascending ticks, each value as its property's width of floats.</summary>
internal readonly record struct AnimTrack(int Target, AnimationProperty Property, int[] Ticks, byte[] Modes, float[] Values);
