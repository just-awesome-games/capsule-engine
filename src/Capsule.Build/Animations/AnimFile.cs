using System.Globalization;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Build.Configuration;

namespace Capsule.Build.Animations;

/// <summary>Reads the animation library document format. The library is known at build time.</summary>
/// <remarks>
/// The generated registry carries it as literal data, and no document ships or is parsed at run time. The sheets it
/// names are checked for its frames and clips by <see cref="AnimStep"/>, since they are not the library's.
/// </remarks>
internal static class AnimFile
{
    /// <summary>Reads and validates the library at <paramref name="path"/>.</summary>
    /// <exception cref="FormatException">The JSON is malformed or the document breaks the format.</exception>
    internal static Anim Read(string path) =>
        new Reader(StrictJson.Read(path, AnimJsonContext.Default.AnimJson, AnimJson.Members, nullFix: null, AnimJson.Shape)).Read();

    // A position, rotation, scale, tint or channel blends between keys. Every other property steps.
    private static bool Blends(AnimationProperty property) => property is AnimationProperty.Position or AnimationProperty.Rotation
        or AnimationProperty.Scale or AnimationProperty.Tint or AnimationProperty.Channel;

    // The property as the format spells it.
    private static string Spell(AnimationProperty property) =>
        char.ToLowerInvariant(property.ToString()[0]) + property.ToString()[1..];

    private readonly record struct ClipSpan(string Name, int Duration, bool Loop);

    private sealed class Reader(AnimJson json)
    {
        // Per target, 0 for the animator's entity and i + 1 for part i: the sheet its sprites name, and its default ease.
        private string?[] _sheets = [];
        private KeyEase[] _eases = [];
        private string[] _parts = [];
        private string[] _channels = [];
        private KeyEase[] _channelEases = [];
        private string[] _events = [];
        private bool[] _raised = [];
        private readonly List<SheetMember> _frames = [];
        private readonly List<SheetMember> _spriteClips = [];
        private readonly Dictionary<(int Target, AnimationProperty Property), float[]?> _owned = [];

        internal Anim Read()
        {
            if (json.FormatVersion is not { } format)
            {
                throw new FormatException($"has no formatVersion. This build supports formatVersion {AnimJson.SupportedFormat}. Set \"formatVersion\": {AnimJson.SupportedFormat}.");
            }

            if (format != AnimJson.SupportedFormat)
            {
                throw new FormatException(
                    $"declares formatVersion {format}, which is unsupported. This build supports formatVersion {AnimJson.SupportedFormat}. Write the library in that version.");
            }

            string? sheet = json.Sheet is { } path ? SheetKey(path, "sheet") : null;
            List<PartJson> parts = json.Parts ?? [];
            _sheets = new string?[parts.Count + 1];
            _eases = new KeyEase[parts.Count + 1];
            _parts = new string[parts.Count];
            Names partNames = new(AnimMembers.PartsClass);
            for (int i = 0; i < parts.Count; i++)
            {
                PartJson part = parts[i] ?? throw new FormatException($"has parts[{i}] as null. Every part is an object. Write the part, or remove the null.");
                _parts[i] = partNames.Read(part.Name, $"parts[{i}]");
            }

            Target(0, json.Self, sheet, "self");
            for (int i = 0; i < parts.Count; i++)
            {
                Target(i + 1, parts[i], sheet, $"part \"{_parts[i]}\"");
            }

            ReadChannels(json.Channels ?? []);
            _events = ReadNames(json.Events?.ConvertAll(static raised => raised?.Name), AnimMembers.EventsClass, "events");
            _raised = new bool[_events.Length];

            if (json.Clips is not { Count: >= AnimJson.NonEmpty } clips)
            {
                throw new FormatException("has no clips. A library plays at least one. Add a clip to \"clips\", as { \"name\": \"Open\", \"duration\": 24 }.");
            }

            Names clipNames = new(AnimMembers.ClipsClass);
            AnimClip[] read = new AnimClip[clips.Count];
            for (int i = 0; i < clips.Count; i++)
            {
                ClipJson clip = clips[i] ?? throw new FormatException($"has clips[{i}] as null. Every clip is an object. Write the clip, or remove the null.");
                read[i] = Clip(clip, clipNames.Read(clip.Name, $"clips[{i}]"));
            }

            int unraised = Array.IndexOf(_raised, false);
            if (unraised >= 0)
            {
                throw new FormatException(
                    $"declares event \"{_events[unraised]}\", which no clip raises. Raise it from a clip's \"events\", or remove its declaration.");
            }

            AnimOwned[] owned = [.. _owned
                .OrderBy(static owned => owned.Key.Property == AnimationProperty.Channel)
                .ThenBy(static owned => owned.Key.Target)
                .ThenBy(static owned => owned.Key.Property)
                .Select(static owned => new AnimOwned(owned.Key.Target, owned.Key.Property, owned.Value))];

            return new Anim(_parts, _channels, _events, [.. _frames], [.. _spriteClips], owned, read);
        }

        // A target's sheet and ease, and the rest pose it declares.
        private void Target(int target, SelfJson? rest, string? sheet, string who)
        {
            _sheets[target] = rest?.Sheet is { } path ? SheetKey(path, $"{who} sheet") : sheet;
            _eases[target] = rest?.Ease ?? KeyEase.Linear;
            if (rest is null)
            {
                return;
            }

            if (rest.Tint is { } tint)
            {
                _owned[(target, AnimationProperty.Tint)] = Color(tint, $"{who} tint");
            }

            if (rest.Visible is { } visible)
            {
                _owned[(target, AnimationProperty.Visible)] = [Flag(visible)];
            }

            if (rest.ZIndex is { } zIndex)
            {
                _owned[(target, AnimationProperty.ZIndex)] = [ZIndex(zIndex, $"{who} zIndex")];
            }

            if (rest.Sprite is { } sprite)
            {
                _owned[(target, AnimationProperty.Sprite)] = [Sprite(target, sprite.Frame, sprite.Clip, $"{who} sprite")];
            }

            if (rest.FlipX is { } flipX)
            {
                _owned[(target, AnimationProperty.FlipX)] = [Flag(flipX)];
            }

            if (rest.FlipY is { } flipY)
            {
                _owned[(target, AnimationProperty.FlipY)] = [Flag(flipY)];
            }

            if (rest is not PartJson part)
            {
                return;
            }

            if (part.Position is { } position)
            {
                _owned[(target, AnimationProperty.Position)] = Point(position, $"{who} position");
            }

            if (part.Rotation is { } rotation)
            {
                _owned[(target, AnimationProperty.Rotation)] = [Radians(rotation, $"{who} rotation")];
            }

            if (part.Scale is { } scale)
            {
                _owned[(target, AnimationProperty.Scale)] = Point(scale, $"{who} scale");
            }
        }

        private void ReadChannels(List<ChannelJson> channels)
        {
            Names named = new(AnimMembers.ChannelsClass);
            _channels = new string[channels.Count];
            _channelEases = new KeyEase[channels.Count];
            for (int i = 0; i < channels.Count; i++)
            {
                ChannelJson channel = channels[i] ?? throw new FormatException($"has channels[{i}] as null. Every channel is an object. Write the channel, or remove the null.");
                _channels[i] = named.Read(channel.Name, $"channels[{i}]");
                _channelEases[i] = channel.Ease ?? KeyEase.Linear;
                _owned[(i, AnimationProperty.Channel)] = [Finite(channel.Value ?? 0f, $"channel \"{_channels[i]}\" value")];
            }
        }

        private AnimClip Clip(ClipJson json, string name)
        {
            if (json.Duration is not { } duration)
            {
                throw new FormatException($"has clip \"{name}\" with no duration. A clip lasts a whole number of fixed steps. Set its \"duration\" to {AnimJson.LeastDuration} or more.");
            }

            if (duration < AnimJson.LeastDuration)
            {
                throw new FormatException(
                    $"has clip \"{name}\" lasting {duration} ticks. A clip lasts at least one fixed step, and a duration counts fixed steps, not milliseconds. Set \"duration\" to {AnimJson.LeastDuration} or more.");
            }

            ClipSpan clip = new(name, duration, json.Loop ?? false);
            List<AnimTrack> tracks = [];
            if (json.Self is { } self)
            {
                TargetKeys(tracks, 0, self, clip, "self");
            }

            HashSet<int> keyed = [];
            foreach (ClipPartJson? part in json.Parts ?? [])
            {
                int target = part is null ? 0 : Array.IndexOf(_parts, part.Name) + 1;
                if (target == 0)
                {
                    throw new FormatException(
                        $"has clip \"{name}\" keying part \"{part?.Name}\", which the library does not declare. Declare it in \"parts\", or correct the name.");
                }

                if (!keyed.Add(target))
                {
                    throw new FormatException($"has clip \"{name}\" keying part \"{part!.Name}\" twice. A clip lists each part once. Merge its keys.");
                }

                TargetKeys(tracks, target, part!, clip, $"part \"{part!.Name}\"");
            }

            keyed.Clear();
            foreach (ClipChannelJson? channel in json.Channels ?? [])
            {
                int index = channel is null ? -1 : Array.IndexOf(_channels, channel.Name);
                if (index < 0)
                {
                    throw new FormatException(
                        $"has clip \"{name}\" keying channel \"{channel?.Name}\", which the library does not declare. Declare it in \"channels\", or correct the name.");
                }

                if (!keyed.Add(index))
                {
                    throw new FormatException($"has clip \"{name}\" keying channel \"{channel!.Name}\" twice. A clip lists each channel once. Merge its keys.");
                }

                string where = $"clip \"{name}\" channel \"{channel!.Name}\"";
                if (channel.Value is null)
                {
                    throw new FormatException($"has {where} with no \"value\". A clip's channel holds its keys there. Add them, or remove the channel.");
                }

                Track(tracks, index, AnimationProperty.Channel, channel.Value, _channelEases[index], clip, where, static (key, at) =>
                    [Finite(((StepKeyJson<float?>)key).Value ?? throw Missing(at), at)]);
            }

            List<(int At, int Name)> raised = [];
            IReadOnlyList<ClipEventJson?> events = json.Events ?? [];
            for (int i = 0; i < events.Count; i++)
            {
                string where = $"clip \"{name}\" event {i}";
                ClipEventJson raise = events[i] ?? throw new FormatException($"has {where} as null. Every event is an object. Write it, or remove the null.");
                int at = Tick(raise.At, clip, where);
                int index = raise.Name is null ? -1 : Array.IndexOf(_events, raise.Name);
                if (index < 0)
                {
                    throw new FormatException($"has {where} raising \"{raise.Name}\", which the library does not declare. Declare it in \"events\", or correct the name.");
                }

                _raised[index] = true;
                raised.Add((at, index));
            }

            (int At, int Name)[] ordered = [.. raised.OrderBy(static raise => raise.At)];

            return new AnimClip(name, duration, clip.Loop, [.. tracks], [.. ordered.Select(static raise => raise.At)], [.. ordered.Select(static raise => raise.Name)]);
        }

        // The tracks a clip keys on one target.
        private void TargetKeys(List<AnimTrack> tracks, int target, ClipSelfJson keys, ClipSpan clip, string who)
        {
            string where = $"clip \"{clip.Name}\" {who}";
            KeyEase ease = _eases[target];
            Track(tracks, target, AnimationProperty.Tint, keys.Tint, ease, clip, where, static (key, at) =>
                Color(((StepKeyJson<string>)key).Value ?? throw Missing(at), at));
            Track(tracks, target, AnimationProperty.Visible, keys.Visible, ease, clip, where, static (key, at) =>
                [Flag(((StepKeyJson<bool?>)key).Value ?? throw Missing(at))]);
            Track(tracks, target, AnimationProperty.ZIndex, keys.ZIndex, ease, clip, where, static (key, at) =>
                [ZIndex(((StepKeyJson<int?>)key).Value ?? throw Missing(at), at)]);
            Track(tracks, target, AnimationProperty.Sprite, keys.Sprite, ease, clip, where, (key, at) =>
                [Sprite(target, ((SpriteKeyJson)key).Frame, ((SpriteKeyJson)key).Clip, at)]);
            Track(tracks, target, AnimationProperty.FlipX, keys.FlipX, ease, clip, where, static (key, at) =>
                [Flag(((StepKeyJson<bool?>)key).Value ?? throw Missing(at))]);
            Track(tracks, target, AnimationProperty.FlipY, keys.FlipY, ease, clip, where, static (key, at) =>
                [Flag(((StepKeyJson<bool?>)key).Value ?? throw Missing(at))]);
            if (keys is not ClipPartJson part)
            {
                return;
            }

            Track(tracks, target, AnimationProperty.Position, part.Position, ease, clip, where, static (key, at) =>
                Point(((StepKeyJson<float[]>)key).Value ?? throw Missing(at), at));
            Track(tracks, target, AnimationProperty.Rotation, part.Rotation, ease, clip, where, static (key, at) =>
                [Radians(((StepKeyJson<float?>)key).Value ?? throw Missing(at), at)]);
            Track(tracks, target, AnimationProperty.Scale, part.Scale, ease, clip, where, static (key, at) =>
                Point(((StepKeyJson<float[]>)key).Value ?? throw Missing(at), at));
        }

        // One property's keys: on ticks inside the clip, ascending, each holding a value of the property's width.
        private void Track(
            List<AnimTrack> tracks,
            int target,
            AnimationProperty property,
            IReadOnlyList<KeyBaseJson?>? keys,
            KeyEase ease,
            ClipSpan clip,
            string who,
            Func<KeyBaseJson, string, float[]> read)
        {
            if (keys is null)
            {
                return;
            }

            string where = property == AnimationProperty.Channel ? who : $"{who} {Spell(property)}";
            if (keys.Count == 0)
            {
                throw new FormatException($"has {where} with no keys. A property a clip keys holds at least one key. Add a key, or remove the list.");
            }

            int width = AnimationTrack.WidthOf(property);
            int[] ticks = new int[keys.Count];
            byte[] modes = new byte[keys.Count];
            float[] values = new float[keys.Count * width];
            for (int i = 0; i < keys.Count; i++)
            {
                string at = $"{where} key {i}";
                KeyBaseJson key = keys[i] ?? throw new FormatException($"has {at} as null. Every key is an object. Write the key, or remove the null.");
                ticks[i] = Tick(key.At, clip, at);
                if (i > 0 && ticks[i] <= ticks[i - 1])
                {
                    throw new FormatException(
                        $"has {at} at tick {ticks[i]}, and key {i - 1} at tick {ticks[i - 1]}. Keys sit in ascending ticks, one to a tick. Reorder or merge them.");
                }

                float[] value = read(key, at);
                value.CopyTo(values, i * width);
                modes[i] = Blends(property) ? (key.Named ?? ease).Mode : AnimationTrack.Step;
            }

            _owned.TryAdd((target, property), null);
            tracks.Add(new AnimTrack(target, property, ticks, modes, values));
        }

        // A sprite value: a frame's index, or -1 - a clip's, in the library's lists of each.
        private float Sprite(int target, string? frame, string? clip, string where)
        {
            if ((frame is null) == (clip is null))
            {
                throw new FormatException(
                    $"has {where} naming {(frame is null ? "neither a frame nor a clip" : "both a frame and a clip")}. A sprite is one frame or one clip of the sheet. Set \"frame\" or \"clip\".");
            }

            string sheet = _sheets[target] ?? throw new FormatException(
                $"has {where} naming a sprite, and no sheet to name it from. Set \"sheet\" on the library, or on the target.");
            return frame is not null ? Index(_frames, new SheetMember(sheet, frame)) : -1 - Index(_spriteClips, new SheetMember(sheet, clip!));
        }

        private static int Index(List<SheetMember> list, SheetMember member)
        {
            int index = list.IndexOf(member);
            if (index < 0)
            {
                list.Add(member);
                index = list.Count - 1;
            }

            return index;
        }
    }

    // A sheet is named by its path under Assets/ as a texture is, and reached by its key however it is spelled.
    private static string SheetKey(string path, string what)
    {
        string suffix = AssetType.Sheets.Extensions[0];
        if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || !AssetPaths.TrySplit(path, out _, out _))
        {
            throw new FormatException(
                $"has {what} \"{path}\". A sheet is named by its path under Assets/, extension included, as \"Sprites/door.sheet.json\", with forward slashes and no empty, \".\" or \"..\" segment.");
        }

        return Keys.Of(path[..^suffix.Length], $"has {what} \"{path}\"");
    }

    private static string[] ReadNames(List<string?>? declared, string reserved, string list)
    {
        Names named = new(reserved);
        string[] names = new string[declared?.Count ?? 0];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = named.Read(declared![i], $"{list}[{i}]");
        }

        return names;
    }

    // A key's tick lies in its clip: before the duration of one that loops, and up to it otherwise.
    private static int Tick(int? at, ClipSpan clip, string where)
    {
        if (at is not { } tick)
        {
            throw new FormatException($"has {where} with no \"at\". Each sits on a tick. Set its \"at\".");
        }

        if (!AnimationClip.Spans(tick, clip.Duration, clip.Loop))
        {
            throw new FormatException(clip.Loop
                ? $"has {where} at tick {tick}. A looping clip of {clip.Duration} ticks wraps at its end, and keys and events sit from tick 0 to {clip.Duration - 1}. Move it."
                : $"has {where} at tick {tick}. A clip of {clip.Duration} ticks keys and raises from tick 0 to {clip.Duration}. Move it, or lengthen the clip.");
        }

        return tick;
    }

    private static FormatException Missing(string where) => new($"has {where} with no value. Every key holds one. Set its \"value\".");

    private static float Flag(bool value) => value ? 1f : 0f;

    private static float Finite(float value, string where) => float.IsFinite(value)
        ? value
        : throw new FormatException($"has {where} past the range of a float. Write a smaller number.");

    // Degrees as the format writes them, radians as an entity reads them.
    private static float Radians(float degrees, string where) => (float)(Finite(degrees, where) * Math.PI / 180d);

    // A z-index a float holds exactly.
    private static float ZIndex(int value, string where) => value is >= -(1 << 24) and <= 1 << 24
        ? value
        : throw new FormatException($"has {where} of {value}, past the {1 << 24} either way a key holds exactly. Use a smaller z-index.");

    private static float[] Point(float[] point, string where)
    {
        if (point.Length != AnimJson.PointLength)
        {
            throw new FormatException($"has {where} of {point.Length} components. A position or a scale is written [x, y]. Write it as two numbers.");
        }

        return [Finite(point[0], where), Finite(point[1], where)];
    }

    // "#rrggbb" or "#rrggbbaa" in hexadecimal, as four channels from 0 to 255.
    private static float[] Color(string text, string where)
    {
        if (text is not ['#', .. string hex] || hex.Length is not (6 or 8)
            || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint packed))
        {
            throw new FormatException($"has {where} \"{text}\", which is no colour. A colour is \"#rrggbb\" or \"#rrggbbaa\" in hexadecimal. Write it so.");
        }

        if (hex.Length == 6)
        {
            packed = (packed << 8) | 0xFF;
        }

        return [packed >> 24, (packed >> 16) & 0xFF, (packed >> 8) & 0xFF, packed & 0xFF];
    }
}
