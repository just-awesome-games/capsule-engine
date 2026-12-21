using System.Numerics;
using Capsule.Rendering;

namespace Capsule.Animation;

/// <summary>
/// The parts, rest pose, channels, events and clips an animator is built on, which the build generates from each
/// <c>*.anim.json</c> and a <see cref="Builder"/> makes in code.
/// </summary>
/// <remarks>Every animator built on a library shares the one instance.</remarks>
public sealed partial class AnimationLibrary
{
    // Each part's name. Target i + 1 is part i, and target 0 the animator's own entity.
    internal string[] Parts { get; }

    internal string[] Channels { get; }

    // Each channel's owned property.
    internal int[] ChannelSlots { get; }

    internal string[] Events { get; }

    // The frames and clips a sprite value names, a frame by its index and a clip by -1 - its index.
    internal Sprite[] Frames { get; }

    internal SpriteClip[] SpriteClips { get; }

    // Every property the rest pose or a clip keys, which the library owns, each channel's included.
    internal OwnedProperty[] Owned { get; }

    internal AnimationClip[] Clips { get; }

    // The most tracks any one clip holds.
    internal int MostTracks { get; }

    // How many distinct event names the frames of the sprite clips hold, which a sprite animator they drive reserves.
    internal int SpriteEvents { get; }

    internal AnimationLibrary(
        string[] parts,
        string[] channels,
        string[] events,
        Sprite[] frames,
        SpriteClip[] spriteClips,
        OwnedProperty[] owned,
        AnimationClip[] clips)
    {
        Parts = parts;
        Channels = channels;
        Events = events;
        Frames = frames;
        SpriteClips = spriteClips;
        Owned = owned;
        Clips = clips;
        HashSet<string> spriteEvents = new(StringComparer.Ordinal);
        foreach (SpriteClip spriteClip in spriteClips)
        {
            for (int frame = 0; frame < spriteClip.Frames.Length; frame++)
            {
                foreach (string name in spriteClip.EventsAt(frame))
                {
                    spriteEvents.Add(name);
                }
            }
        }

        SpriteEvents = spriteEvents.Count;
        ChannelSlots = new int[channels.Length];
        for (int slot = 0; slot < owned.Length; slot++)
        {
            if (owned[slot].Property == AnimationProperty.Channel)
            {
                ChannelSlots[owned[slot].Target] = slot;
            }
        }

        foreach (AnimationClip clip in clips)
        {
            clip.Library = this;
            MostTracks = Math.Max(MostTracks, clip.Tracks.Length);
            foreach (AnimationTrack track in clip.Tracks)
            {
                track.Slot = Array.FindIndex(owned, property => property.Target == track.Target && property.Property == track.Property);
            }
        }
    }

    /// <summary>The library's clip named <paramref name="name"/>.</summary>
    /// <remarks>A compiled library also names each clip in its generated <c>Clips</c> class.</remarks>
    /// <exception cref="ArgumentException">The library has no clip of that name.</exception>
    public AnimationClip Clip(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (AnimationClip clip in Clips)
        {
            if (clip.Name == name)
            {
                return clip;
            }
        }

        throw new ArgumentException(
            $"The library has no clip \"{name}\". Its clips are {string.Join(", ", Clips.Select(static clip => $"\"{clip.Name}\""))}.",
            nameof(name));
    }
}

// A property a library owns on a target, or a channel by its index, with the rest value the library declares. Without
// one, the rest value is the one the target holds as an animator binds to it.
internal readonly record struct OwnedProperty(int Target, AnimationProperty Property, bool HasRest, Vector4 Rest);
