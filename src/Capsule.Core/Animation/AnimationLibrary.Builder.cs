using System.Numerics;

namespace Capsule.Animation;

public sealed partial class AnimationLibrary
{
    /// <summary>
    /// Makes a library in code, for clips whose keys come from tuning or level data instead of a <c>*.anim.json</c>.
    /// </summary>
    /// <remarks>
    /// Declare each channel, key it in clips, then build once, as the game loads or the entity is made. The library plays
    /// as a compiled one does: an animator binds its channels by name and plays the clips <see cref="AnimationLibrary.Clip"/>
    /// finds. Each <see cref="Build"/> makes a new library, which later calls on the builder leave as it is.
    /// </remarks>
    /// <example>
    /// A bar that rests for 30 ticks, then lifts for 10, round and round:
    /// <code>
    /// AnimationLibrary.Builder builder = new AnimationLibrary.Builder().Channel("Lift");
    /// builder.Clip("Nudge", 40, loop: true)
    ///     .Hold("Lift", 0, 0f)
    ///     .Hold("Lift", 30, -2f);
    /// AnimationLibrary library = builder.Build();
    ///
    /// _nudge = Add(new Animator(library));
    /// _nudge.Bind("Lift", lift =&gt; _bar.Position = new Vector2(0f, lift));
    /// _nudge.Play(library.Clip("Nudge"));
    /// </code>
    /// </example>
    public sealed class Builder
    {
        private readonly List<string> _channels = [];
        private readonly List<float> _rests = [];
        private readonly List<AnimationClip.Builder> _clips = [];

        /// <summary>Declares a channel, a number the library's clips key and an animator hands to the setter bound to it.</summary>
        /// <param name="name">The name the clips key it by and <c>Animator.Bind</c> takes.</param>
        /// <param name="rest">What the channel holds until a clip keys it, and again after a reset.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The name is empty or another channel's.</exception>
        public Builder Channel(string name, float rest = 0f)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            Guard.Finite(rest, nameof(rest));
            if (_channels.Contains(name))
            {
                throw new ArgumentException($"The library already declares channel \"{name}\". Declare each channel once.", nameof(name));
            }

            _channels.Add(name);
            _rests.Add(rest);
            return this;
        }

        /// <summary>Starts a clip, which the builder this returns keys.</summary>
        /// <param name="name">The name <see cref="AnimationLibrary.Clip"/> finds the clip by.</param>
        /// <param name="duration">
        /// The fixed steps one pass takes, at least 1. A clip that doesn't loop finishes on the step it shows this tick.
        /// </param>
        /// <param name="loop">Whether the clip wraps from its last tick back to its first, and never finishes.</param>
        /// <exception cref="ArgumentException">The name is empty or another clip's.</exception>
        public AnimationClip.Builder Clip(string name, int duration, bool loop = false)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            if (duration < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(duration),
                    duration,
                    "A clip lasts at least one fixed step, and a duration counts fixed steps, not milliseconds.");
            }

            if (_clips.Exists(clip => clip.Name == name))
            {
                throw new ArgumentException($"The library already has clip \"{name}\". Name each clip once.", nameof(name));
            }

            AnimationClip.Builder started = new(this, name, duration, loop);
            _clips.Add(started);
            return started;
        }

        /// <summary>Makes a library of the channels and clips declared so far.</summary>
        public AnimationLibrary Build()
        {
            OwnedProperty[] owned = new OwnedProperty[_channels.Count];
            for (int channel = 0; channel < owned.Length; channel++)
            {
                owned[channel] = new OwnedProperty(channel, AnimationProperty.Channel, HasRest: true, new Vector4(_rests[channel], 0f, 0f, 0f));
            }

            AnimationClip[] clips = [.. _clips.Select(static clip => clip.Build())];
            string[] events = [.. clips.SelectMany(static clip => clip.EventNames).Distinct()];
            return new AnimationLibrary([], [.. _channels], events, [], [], owned, clips);
        }

        // The channel's index, or -1 when the library declares none of that name.
        internal int ChannelIndex(string name) => _channels.IndexOf(name);
    }
}
