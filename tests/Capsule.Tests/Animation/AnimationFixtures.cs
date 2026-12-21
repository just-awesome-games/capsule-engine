using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;

namespace Capsule.Tests.Animation;

// Libraries built from the types the generated tables build. A test states the keys it plays.
internal static class AnimationFixtures
{
    internal const byte Step = AnimationTrack.Step;

    internal static readonly byte Linear = Eased(Ease.Linear);

    internal static byte Eased(Ease ease) => (byte)(1 + (byte)ease);

    // One property's keys, each a value as wide as the property's and how it moves on to the next.
    internal static AnimationTrack Track(int target, AnimationProperty property, params (int At, float[] Value, byte Mode)[] keys) =>
        new(target, property, [.. keys.Select(static key => key.At)], [.. keys.Select(static key => key.Mode)], [.. keys.SelectMany(static key => key.Value)]);

    internal static AnimationClip Clip(string name, int duration, bool loop, AnimationTrack[] tracks, params (int At, string Name)[] events) =>
        new(name, duration, loop, tracks, [.. events.Select(static raised => raised.At)], [.. events.Select(static raised => raised.Name)]);

    // A library owning what rest declares, each channel, resting at 0 unless rest says otherwise, and every other property
    // its clips key, captured from the target as an animator binds.
    internal static AnimationLibrary Library(
        AnimationClip[] clips,
        string[]? parts = null,
        string[]? channels = null,
        (int Target, AnimationProperty Property, float[] Value)[]? rest = null,
        Sprite[]? frames = null,
        SpriteClip[]? spriteClips = null)
    {
        channels ??= [];
        List<OwnedProperty> owned = [.. (rest ?? []).Select(static declared => new OwnedProperty(declared.Target, declared.Property, true, Pad(declared.Value)))];
        for (int channel = 0; channel < channels.Length; channel++)
        {
            Own(owned, channel, AnimationProperty.Channel, rested: true);
        }

        foreach (AnimationTrack track in clips.SelectMany(static clip => clip.Tracks))
        {
            Own(owned, track.Target, track.Property, rested: false);
        }

        return new AnimationLibrary(
            parts ?? [],
            channels,
            [.. clips.SelectMany(static clip => clip.EventNames).Distinct(StringComparer.Ordinal)],
            frames ?? [],
            spriteClips ?? [],
            [.. owned],
            clips);
    }

    private static void Own(List<OwnedProperty> owned, int target, AnimationProperty property, bool rested)
    {
        if (!owned.Exists(declared => declared.Target == target && declared.Property == property))
        {
            owned.Add(new OwnedProperty(target, property, rested, default));
        }
    }

    private static Vector4 Pad(float[] value) =>
        new(value[0], value.Length > 1 ? value[1] : 0f, value.Length > 2 ? value[2] : 0f, value.Length > 3 ? value[3] : 0f);
}
