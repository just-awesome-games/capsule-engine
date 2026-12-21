using System.ComponentModel;
using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;

namespace Capsule.Assets;

/// <summary>Builds each animation library from the constant data the build wrote. Generated code calls it.</summary>
/// <remarks>A library's member holds its data and one call here. Its code then stays the same size however many keys it holds.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AnimationTables
{
    /// <summary>Builds a library.</summary>
    /// <remarks>
    /// Per owned property, each channel's included, <paramref name="owned"/> holds its target or channel, its property and 1
    /// when <paramref name="rest"/> holds its value. Per clip, <paramref name="trackEnds"/> and <paramref name="eventEnds"/> hold where
    /// its tracks and events end. Per track, <paramref name="tracks"/> holds its target, its property and its key count, and its
    /// keys' ticks, modes and values follow on from the track before.
    /// </remarks>
    public static AnimationLibrary Library(
        ReadOnlySpan<string> parts,
        ReadOnlySpan<string> channels,
        ReadOnlySpan<string> events,
        ReadOnlySpan<Sprite> frames,
        ReadOnlySpan<SpriteClip> spriteClips,
        ReadOnlySpan<int> owned,
        ReadOnlySpan<float> rest,
        ReadOnlySpan<string> clipNames,
        ReadOnlySpan<int> durations,
        ReadOnlySpan<bool> loops,
        ReadOnlySpan<int> trackEnds,
        ReadOnlySpan<int> tracks,
        ReadOnlySpan<int> ticks,
        ReadOnlySpan<byte> modes,
        ReadOnlySpan<float> values,
        ReadOnlySpan<int> eventEnds,
        ReadOnlySpan<int> eventTicks,
        ReadOnlySpan<int> eventNames)
    {
        string[] declared = events.ToArray();

        OwnedProperty[] properties = new OwnedProperty[owned.Length / 3];
        for (int i = 0, at = 0; i < properties.Length; i++)
        {
            AnimationProperty property = (AnimationProperty)owned[(i * 3) + 1];
            bool hasRest = owned[(i * 3) + 2] != 0;
            Vector4 value = default;
            if (hasRest)
            {
                int width = AnimationTrack.WidthOf(property);
                Span<float> components = [0f, 0f, 0f, 0f];
                rest.Slice(at, width).CopyTo(components);
                value = new Vector4(components[0], components[1], components[2], components[3]);
                at += width;
            }

            properties[i] = new OwnedProperty(owned[i * 3], property, hasRest, value);
        }

        AnimationClip[] clips = new AnimationClip[clipNames.Length];
        for (int clip = 0, track = 0, key = 0, component = 0, raised = 0; clip < clips.Length; clip++)
        {
            AnimationTrack[] played = new AnimationTrack[trackEnds[clip] - track];
            for (int i = 0; i < played.Length; i++, track++)
            {
                AnimationProperty property = (AnimationProperty)tracks[(track * 3) + 1];
                int count = tracks[(track * 3) + 2];
                int width = AnimationTrack.WidthOf(property);
                played[i] = new AnimationTrack(
                    tracks[track * 3],
                    property,
                    ticks.Slice(key, count).ToArray(),
                    modes.Slice(key, count).ToArray(),
                    values.Slice(component, count * width).ToArray());
                key += count;
                component += count * width;
            }

            int[] at = eventTicks[raised..eventEnds[clip]].ToArray();
            string[] names = new string[at.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = declared[eventNames[raised + i]];
            }

            raised = eventEnds[clip];
            clips[clip] = new AnimationClip(clipNames[clip], durations[clip], loops[clip], played, at, names);
        }

        return new AnimationLibrary(
            parts.ToArray(),
            channels.ToArray(),
            declared,
            frames.ToArray(),
            spriteClips.ToArray(),
            properties,
            clips);
    }
}
