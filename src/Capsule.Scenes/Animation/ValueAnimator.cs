using System.Globalization;
using Capsule.Diagnostics;
using Capsule.Scenes;

namespace Capsule.Animation;

/// <summary>
/// Plays a <see cref="ValueClip{T}"/> on the fixed step and hands its current value to the setter
/// given at construction.
/// </summary>
/// <remarks>
/// Playback advances on ticks, and the value an entity is on is simulation state. The setter runs on
/// every <c>Play</c> and then whenever the value changes. Code setting the same property elsewhere is
/// overwritten on the setter's next run.
/// <para>
/// The animator never runs the setter on its own while its entity is out of a scene. Removal, including a
/// scene stopping, rewinds the clip without running it, and the first value reaches the setter as the
/// entity next joins a scene. A <c>Play</c> or <c>Finish</c> made out of a scene runs it there instead, and
/// nothing more is owed on joining.
/// </para>
/// <para>
/// An entity reading the animator in <see cref="Entity.OnStep"/> sees the value the previous step set.
/// </para>
/// </remarks>
/// <example>
/// A glow pulsing a material parameter until the pulse ends:
/// <code>
/// ValueAnimator&lt;float&gt; glow = new(row => material.Set("Row", row));
/// Add(glow);
/// glow.Play(CapsuleAssets.Clips.PulseClip);
/// await glow.UntilFinished();
/// </code>
/// </example>
/// <typeparam name="T">The type of value the clips it plays hold.</typeparam>
public sealed class ValueAnimator<T> : Component
{
    private static readonly Func<object?, object?, bool> FinishedCheck = static (animator, _) => ((ValueAnimator<T>)animator!).IsFinished;

    private readonly Action<T> _setter;
    private readonly WaitSource _waits;

    private AnimationPlayback _playback;
    private AnimationClock _clock = new();

    // The value class of the value last set, which a stepping clip's keys are compared by.
    private int _valueId;

    // Whether a rewind out of a scene still owes the setter the clip's first value, which it hears on joining one.
    private bool _rewound;

    /// <summary>The clip playing, or null until one is played.</summary>
    public ValueClip<T>? Clip { get; private set; }

    /// <summary>
    /// The value last handed to the setter. Reads the type's default until a clip plays, and the value before
    /// a removal until the entity joins a scene again or a <c>Play</c> or <see cref="Finish"/> hands over another.
    /// </summary>
    public T Value { get; private set; } = default!;

    /// <summary>
    /// Whether a non-looping clip has spent its last key's ticks. A looping clip never finishes, and
    /// neither does an animator with no clip to play.
    /// </summary>
    public bool IsFinished => _playback.IsFinished;

    /// <summary>Whether the clip holds its current value while the entity keeps stepping.</summary>
    /// <remarks>
    /// A held clip neither moves nor finishes, though <see cref="Finish"/> still ends it. A held step spends the step a <c>Play</c> holds its first
    /// value for. <c>Play</c> leaves this as it is. Removal from the scene clears it.
    /// </remarks>
    public bool Paused { get; set; }

    /// <summary>Creates an animator handing each value it plays to <paramref name="setter"/>.</summary>
    /// <param name="setter">Receives the value on every <c>Play</c> and then whenever the value changes. A lambda capturing its target allocates once, here, and never per step.</param>
    public ValueAnimator(Action<T> setter)
    {
        ArgumentNullException.ThrowIfNull(setter);

        _setter = setter;
        _waits = CreateWaitSource();
    }

    /// <summary>How many clip ticks each step advances. One by default, and zero holds the value.</summary>
    /// <remarks>
    /// A fraction of a tick carries over to later steps. The carry restarts on every <c>Play</c> and on
    /// removal from the scene. A key crossed inside one step is never handed to the setter.
    /// <see cref="Paused"/> holds the clip whatever the speed. Removal from the scene keeps the speed,
    /// unlike <see cref="Paused"/>. Reverse playback is a reversed clip.
    /// </remarks>
    public float Speed
    {
        get => _clock.Speed;
        set => _clock.Speed = value;
    }

    /// <summary>Plays <paramref name="clip"/> from its first key and hands that value to the setter on this step.</summary>
    /// <remarks>
    /// The first key holds for exactly its own ticks, counted from the tick of this call wherever in the
    /// step it came from. Called outside a step, it holds from the next step. Called on an animator in
    /// no scene, it still hands the value over at once, and counts from the tick its entity joins one.
    /// <para>
    /// Playing the clip already playing does nothing unless <paramref name="restart"/> is true. A
    /// finished non-looping clip still counts as playing.
    /// </para>
    /// </remarks>
    public void Play(ValueClip<T> clip, bool restart = false)
    {
        ArgumentNullException.ThrowIfNull(clip);

        if (ReferenceEquals(Clip, clip) && !restart)
        {
            return;
        }

        Clip = clip;
        _playback.Restart();
        _clock.Start(Entity?.SceneOrNull?.SteppingTick);
        _rewound = false;
        FollowSteps();
        Write(clip.Values[0], clip.ValueId(0));
    }

    /// <summary>Resumes a routine once <see cref="IsFinished"/> reads true, checked at the await and then in each step of this animator.</summary>
    /// <remarks>A clip already finished continues at once. Play the next clip before awaiting it.</remarks>
    public Wait UntilFinished() => new(_waits, this, null, FinishedCheck);

    /// <summary>Spends the rest of <see cref="Clip"/> at once, landing on its last value, finished.</summary>
    /// <remarks>
    /// The setter hears the last value on this call unless it already holds it, in or out of a scene, and a
    /// rewind out of a scene no longer owes it the first. A finished clip stays finished, and
    /// <see cref="Paused"/> does not hold it back.
    /// </remarks>
    /// <example>
    /// Skipping an entrance to its rest pose:
    /// <code>
    /// _fade.Finish();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">No clip has been played, or the clip loops and has no end.</exception>
    public void Finish()
    {
        if (Clip is not { } clip)
        {
            throw new InvalidOperationException("No clip has been played. Play a clip before finishing it.");
        }

        if (clip.Loop)
        {
            throw new InvalidOperationException("A looping clip has no end to finish on. Play a non-looping clip, or set Paused to hold this one.");
        }

        int last = clip.Values.Length - 1;
        _playback.SeekFrame(last, clip.KeyTicks[last], finished: true);
        _rewound = false;
        FollowSteps();
        if (clip.IsLinear ? !clip.Same(clip.Values[last], Value) : clip.ValueId(last) != _valueId)
        {
            Write(clip.Values[last], clip.ValueId(last));
        }
    }

    /// <summary>
    /// Counts a clip played out of a scene from the tick the entity joins this one, and hands a clip rewound
    /// by a removal its first value.
    /// </summary>
    /// <inheritdoc/>
    protected internal override void OnAddedToScene()
    {
        _clock.Join(Entity!.SceneOrNull!.SteppingTick);
        if (_rewound && Clip is { } clip)
        {
            _rewound = false;
            Write(clip.Values[0], clip.ValueId(0));
        }
    }

    /// <summary>
    /// Rewinds to <see cref="Clip"/>'s first key, keeps the clip and clears <see cref="Paused"/>, without
    /// running the setter: it hears the first key as the entity joins a scene again, unless a <c>Play</c> or
    /// <see cref="Finish"/> comes first. A reused entity replays that clip from its first key.
    /// </summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        Paused = false;
        if (Clip is null)
        {
            return;
        }

        _playback.Restart();
        _clock.Start(null);
        _rewound = true;
        FollowSteps();
    }

    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        StepClip(context);
        _waits.Wake();
    }

    private void StepClip(in StepContext context)
    {
        if (Clip is not { } clip)
        {
            return;
        }

        if (!_clock.TryAdvance(context.Tick, Paused, out float ticks) || ticks < 1f || _playback.IsFinished)
        {
            return;
        }

        long steps = ticks > 1f ? AnimationClock.Steps(ticks, clip.Duration, clip.Loop, out _) : 1;
        for (long step = 0; step < steps && !_playback.IsFinished; step++)
        {
            _playback.Step(clip.KeyTicks, clip.Loop);
        }

        if (_playback.IsFinished)
        {
            FollowSteps();
        }

        // Nothing compares a T per step except a blending type, which compares without boxing.
        int key = _playback.FrameIndex;
        if (clip.IsLinear)
        {
            T value = clip.ValueAt(key, _playback.TicksElapsed);
            if (!clip.Same(value, Value))
            {
                Write(value);
            }
        }
        else if (clip.ValueId(key) != _valueId)
        {
            Write(clip.Values[key], clip.ValueId(key));
        }
    }

    // An animator steps only while a clip has ticks to spend.
    internal override bool Steps => Clip is not null && !_playback.IsFinished;

    private void Write(T value, int valueId = 0)
    {
        _valueId = valueId;
        Value = value;
        _setter(value);
    }

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Playing", Clip is not null);
        if (Clip is not { } clip)
        {
            return;
        }

        panel.Field("Clip", string.Create(CultureInfo.InvariantCulture, $"{clip.Values.Length} keys, {clip.Duration} ticks, {(clip.IsLinear ? "linear" : "stepped")}"));
        panel.Field("Key", string.Create(CultureInfo.InvariantCulture, $"{_playback.FrameIndex} of {clip.Values.Length}"));
        panel.Field("Value", Value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : Value?.ToString());
        panel.Field("Loop", clip.Loop);
        panel.Field("IsFinished", IsFinished);
        panel.Field("Paused", Paused);
        panel.Field("Speed", Speed);
        panel.Command("Restart", () => Play(clip, restart: true));
    }
}
