namespace Capsule.Animation;

public sealed partial class AnimationClip
{
    /// <summary>Keys one clip of a library made in code. <see cref="AnimationLibrary.Builder.Clip"/> returns one.</summary>
    /// <remarks>
    /// A key or event sits at a tick from the clip's start: from 0 to the duration, or to one before it in a clip that
    /// loops. Keys may come in any order, one to a tick on each channel. Before a channel's first key it shows that key's
    /// value, and a looping clip's last key moves toward its first, reached as the clip wraps.
    /// </remarks>
    public sealed class Builder
    {
        private readonly AnimationLibrary.Builder _library;
        private readonly int _duration;
        private readonly bool _loop;

        // Each channel the clip keys, in the order it first keys them, with its keys by tick.
        private readonly List<(int Channel, SortedDictionary<int, (byte Mode, float Value)> Keys)> _tracks = [];
        private readonly List<(int At, string Name)> _events = [];

        internal string Name { get; }

        internal Builder(AnimationLibrary.Builder library, string name, int duration, bool loop)
        {
            _library = library;
            Name = name;
            _duration = duration;
            _loop = loop;
        }

        /// <summary>
        /// Keys <paramref name="channel"/> to <paramref name="value"/> at tick <paramref name="at"/>, moving to its next key
        /// by <paramref name="ease"/>.
        /// </summary>
        /// <param name="channel">A channel the library declares.</param>
        /// <param name="at">The key's tick from the clip's start.</param>
        /// <param name="value">The channel's value at that tick.</param>
        /// <param name="ease">The shape of the move from this key's value to the next's.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The library declares no such channel, or the clip already keys it at that tick.</exception>
        public Builder Key(string channel, int at, float value, Ease ease = Ease.Linear) =>
            Add(channel, at, value, (byte)(1 + (int)Guard.RequireEase(ease, nameof(ease))));

        /// <summary>
        /// Keys <paramref name="channel"/> to <paramref name="value"/> at tick <paramref name="at"/>, held until its next key.
        /// </summary>
        /// <param name="channel">A channel the library declares.</param>
        /// <param name="at">The key's tick from the clip's start.</param>
        /// <param name="value">The channel's value from that tick.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The library declares no such channel, or the clip already keys it at that tick.</exception>
        public Builder Hold(string channel, int at, float value) => Add(channel, at, value, AnimationTrack.Step);

        /// <summary>Raises the event <paramref name="name"/> as playback reaches tick <paramref name="at"/>.</summary>
        /// <param name="at">The event's tick from the clip's start.</param>
        /// <param name="name">The name <c>Animator.Reached</c> takes.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The name is empty.</exception>
        public Builder Event(int at, string name)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            RequireTick(at);
            _events.Add((at, name));
            return this;
        }

        // The clip as keyed so far.
        internal AnimationClip Build()
        {
            AnimationTrack[] tracks = new AnimationTrack[_tracks.Count];
            for (int i = 0; i < tracks.Length; i++)
            {
                SortedDictionary<int, (byte Mode, float Value)> keys = _tracks[i].Keys;
                tracks[i] = new AnimationTrack(
                    _tracks[i].Channel,
                    AnimationProperty.Channel,
                    [.. keys.Keys],
                    [.. keys.Values.Select(static key => key.Mode)],
                    [.. keys.Values.Select(static key => key.Value)]);
            }

            (int At, string Name)[] raised = [.. _events.OrderBy(static raise => raise.At)];
            return new AnimationClip(Name, _duration, _loop, tracks, [.. raised.Select(static raise => raise.At)], [.. raised.Select(static raise => raise.Name)]);
        }

        private Builder Add(string channel, int at, float value, byte mode)
        {
            ArgumentNullException.ThrowIfNull(channel);
            int index = _library.ChannelIndex(channel);
            if (index < 0)
            {
                throw new ArgumentException($"The library declares no channel \"{channel}\". Declare it with Channel before a clip keys it.", nameof(channel));
            }

            RequireTick(at);
            Guard.Finite(value, nameof(value));
            int track = _tracks.FindIndex(keyed => keyed.Channel == index);
            if (track < 0)
            {
                track = _tracks.Count;
                _tracks.Add((index, []));
            }

            if (!_tracks[track].Keys.TryAdd(at, (mode, value)))
            {
                throw new ArgumentException($"Clip \"{Name}\" already keys channel \"{channel}\" at tick {at}. A channel takes one key to a tick.", nameof(at));
            }

            return this;
        }

        private void RequireTick(int at)
        {
            if (!Spans(at, _duration, _loop))
            {
                throw new ArgumentOutOfRangeException(nameof(at), at, _loop
                    ? $"Clip \"{Name}\" loops every {_duration} ticks, and its keys and events sit from tick 0 to {_duration - 1}."
                    : $"Clip \"{Name}\" lasts {_duration} ticks, and its keys and events sit from tick 0 to {_duration}.");
            }
        }
    }
}
