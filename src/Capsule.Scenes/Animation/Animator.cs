using System.Globalization;
using System.Numerics;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Animation;

/// <summary>
/// Plays the clips of an <see cref="AnimationLibrary"/> on the fixed step, keying its entity, the parts beneath it and
/// the library's channels, and reporting its events.
/// </summary>
/// <remarks>
/// The library names its parts, and the animator binds each, once, to the entity beneath its own whose code gave it that
/// <see cref="Entity.Name"/>, whatever number the scene adds to a repeat. An entity's name defaults to its class's.
/// Build the parts, then add the animator. The search stops beneath an entity that has its own animator. A part
/// missing, named twice, or lacking the one renderer or sprite animator its keys need throws as the animator is added.
/// <para>
/// The animator owns every property its library keys, rest pose included, and nothing else. On its own entity it keys
/// tint, visibility, z-index, sprite and flips, never the transform. Two animators keying one property throw as the
/// second is added, checked against the animators on each target and above the second. A part keeps its binding
/// wherever it moves later. Binding writes the rest pose the library declares and remembers, as rest, what each other property
/// it owns shows. Removal from the scene, which rewinds the clip for reuse, and <see cref="Reset"/> write the rest pose
/// back.
/// </para>
/// <para>
/// A play writes the new clip's values for its first tick and holds every other property where it was. Key a property
/// at tick 0 in every clip when no clip may inherit it, such as game state on a channel or a part that must stay
/// hidden. A value is written only when it changes, and game code may move a property between the animator's writes.
/// </para>
/// <para>
/// A sprite key plays the part's own <see cref="SpriteAnimator"/> on the clip's timeline, frame events included. A play
/// on that sprite animator takes it back until the next sprite key, and a clip that keys no sprite hands it back to its
/// own clock.
/// </para>
/// </remarks>
/// <example>
/// A door built from code, opened by its library's clip:
/// <code>
/// Entity panel = new(this) { Name = CapsuleAssets.Animations.DoorAnim.Parts.Panel };
/// panel.Add(new SpriteRenderer(CapsuleAssets.Sprites.Props.DoorSheet.Frames.Panel));
/// _animator = Add(new Animator(CapsuleAssets.Animations.DoorAnim.Library));
///
/// _animator.Play(CapsuleAssets.Animations.DoorAnim.Clips.Open);
/// await _animator.UntilFinished();
/// </code>
/// </example>
public sealed class Animator : Component
{
    private static readonly Func<object?, object?, bool> FinishedCheck = static (animator, _) => ((Animator)animator!).IsFinished;

    private static readonly Func<object?, object?, bool> ReachedCheck =
        static (animator, name) => ((Animator)animator!).ReachedThisTick((string)name!);

    private static readonly Func<object?, object?, bool> ConditionCheck =
        static (animator, condition) => ((Func<Animator, bool>)condition!)((Animator)animator!);

    private readonly AnimationLibrary _library;
    private readonly WaitSource _waits;

    private AnimationClock _clock = new();

    // Sized for the library's events, which a step reports each once.
    private AnimationReports _reports;

    // The tick of the animator's last step, which made its readable reports.
    private long _steppedTick = -1;

    // Whether a Finish owes the next step Finished.
    private bool _finishOwed;

    // Per track of the clip playing, the tick its value next changes at. Zero resamples it.
    private readonly int[] _next;

    // Per sprite track of the clip playing, the tick of the key whose clip it last drove, or -1.
    private readonly int[] _anchor;

    // Per owned property, four floats: the value last written, where NaN forces the next write, and the rest value.
    private readonly float[] _written;
    private readonly float[] _rest;

    // Per owned sprite without a declared rest, the clip or the frame it showed as the animator bound.
    private readonly SpriteClip?[] _restClips;
    private readonly Sprite[] _restFrames;

    private readonly Action<float>?[] _setters;

    // Whether a rewind out of a scene owes the channel setters their values, which they hear on joining one.
    private bool _owed;

    // Per target, its entity, and the renderer or sprite animator its flips or sprite keys write.
    private Entity[] _targets = [];
    private readonly SpriteRenderer?[] _renderers;
    private readonly SpriteAnimator?[] _sprites;

    /// <summary>Raised on the step that shows a non-looping clip's last tick, as <see cref="IsFinished"/> turns true.</summary>
    /// <remarks>A <see cref="Finish"/> raises it on the animator's next step. A play that lands finished raises nothing.</remarks>
    public event Action? Finished;

    /// <summary>The clip playing, or null until one is played and after <see cref="Reset"/>.</summary>
    public AnimationClip? Clip { get; private set; }

    /// <summary>The clip tick shown, from 0 to the clip's <see cref="AnimationClip.Duration"/>, which a finished clip reads.</summary>
    /// <remarks>Passing it to <see cref="Play(AnimationClip, int)"/> reproduces this position.</remarks>
    public int Tick { get; private set; }

    /// <summary>Whether a non-looping clip shows its last tick. A looping clip never finishes.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>Whether the clip holds on its tick while the entity keeps stepping.</summary>
    /// <remarks>A held step spends the step a play holds its first tick for. Removal from the scene clears it.</remarks>
    public bool Paused { get; set; }

    /// <summary>How many clip ticks each step advances. One by default, and zero holds the clip.</summary>
    /// <remarks>
    /// A fraction of a tick carries to later steps, and restarts on every play. A step that crosses ticks samples only
    /// the last, and reports every event it crosses. A sprite runs through each crossed tick, and every frame it enters
    /// reports.
    /// </remarks>
    public float Speed
    {
        get => _clock.Speed;
        set => _clock.Speed = value;
    }

    /// <summary>Creates an animator playing the clips of <paramref name="library"/>.</summary>
    /// <param name="library">
    /// The library to play, generated as <c>CapsuleAssets.Animations.*.Library</c> or made with an
    /// <see cref="AnimationLibrary.Builder"/>.
    /// </param>
    public Animator(AnimationLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        _library = library;
        _waits = CreateWaitSource();
        _reports = new AnimationReports(library.Events.Length);
        _next = new int[library.MostTracks];
        _anchor = new int[library.MostTracks];
        _written = new float[library.Owned.Length * 4];
        _rest = new float[library.Owned.Length * 4];
        _restClips = new SpriteClip?[library.Owned.Length];
        _restFrames = new Sprite[library.Owned.Length];
        _setters = new Action<float>?[library.Channels.Length];
        _renderers = new SpriteRenderer?[library.Parts.Length + 1];
        _sprites = new SpriteAnimator?[library.Parts.Length + 1];
        Array.Fill(_written, float.NaN);
    }

    /// <summary>Plays <paramref name="clip"/> from its first tick and shows that tick on this step.</summary>
    /// <remarks>
    /// The first tick holds for one step, counted from the tick of this call. Called outside a step, it holds for the
    /// next. A routine awaiting <see cref="UntilFinished"/> that plays the next clip shows its first tick on the step
    /// the last clip finished, and chained clips take exactly their durations. Playing the clip already playing leaves it
    /// where it is unless <paramref name="restart"/> is true. A finished clip still counts as playing.
    /// </remarks>
    /// <exception cref="ArgumentException">The clip belongs to another library.</exception>
    /// <exception cref="InvalidOperationException">The animator has not been added to an entity.</exception>
    public void Play(AnimationClip clip, bool restart = false)
    {
        RequirePlayable(clip);
        if (!ReferenceEquals(Clip, clip) || restart)
        {
            Start(clip, 0);
        }

        PayOwed();
    }

    /// <summary>Plays <paramref name="clip"/> positioned <paramref name="atTick"/> ticks in, and shows that tick on this step.</summary>
    /// <remarks>
    /// A looping clip wraps the tick, and a clip that doesn't loop clamps it to its duration, finished. Only the events
    /// at the tick landed on report. This overload always repositions, even onto the clip already playing.
    /// </remarks>
    /// <exception cref="ArgumentException">The clip belongs to another library.</exception>
    /// <exception cref="InvalidOperationException">The animator has not been added to an entity.</exception>
    public void Play(AnimationClip clip, int atTick)
    {
        RequirePlayable(clip);
        ArgumentOutOfRangeException.ThrowIfNegative(atTick);

        Start(clip, clip.Loop ? atTick % clip.Duration : Math.Min(atTick, clip.Duration));
        PayOwed();
    }

    /// <summary>Spends the rest of <see cref="Clip"/> at once, landing on its last tick, finished.</summary>
    /// <remarks>
    /// Nothing is raised inside the call. Every event it skips reports, and <see cref="Finished"/> is raised, on the
    /// animator's next step. A finished clip stays finished.
    /// </remarks>
    /// <example>
    /// Skipping a cutscene's tween:
    /// <code>
    /// _animator.Finish();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">No clip is playing, or it loops and has no end.</exception>
    public void Finish()
    {
        if (Clip is not { } clip)
        {
            throw new InvalidOperationException("No clip is playing. Play a clip before finishing it.");
        }

        if (clip.Loop)
        {
            throw new InvalidOperationException("A looping clip has no end to finish on. Play a clip that does not loop, or set Paused to hold this one.");
        }

        if (IsFinished)
        {
            return;
        }

        int from = Tick;
        ReportEvents(from, clip.Duration, pending: true);
        Tick = clip.Duration;
        IsFinished = true;
        _finishOwed = true;
        Apply(clip, from, clip.Duration - from);
        FollowSteps();
        PayOwed();
    }

    /// <summary>Stops the clip and writes the rest pose back to every property the library owns.</summary>
    /// <remarks>Sprites at rest play on their own clocks. Events already reported stay readable until the next step.</remarks>
    public void Reset()
    {
        Clip = null;
        Tick = 0;
        IsFinished = false;
        _finishOwed = false;
        if (_targets.Length > 0)
        {
            WriteRest(bindingOnly: false);
        }

        FollowSteps();
        PayOwed();
    }

    /// <summary>Hands the library's channel <paramref name="channel"/> to <paramref name="setter"/>, which hears each value it takes.</summary>
    /// <remarks>
    /// The setter hears the channel's value at once, and again each time a key changes it. Binding again replaces the
    /// setter. A rewind out of the scene holds the values back until the entity rejoins a scene, or a play, finish or
    /// reset hands them over.
    /// </remarks>
    /// <example>
    /// A glow the shader reads:
    /// <code>
    /// _animator.Bind(CapsuleAssets.Animations.CrystalAnim.Channels.Glow, glow => _material.Set(GlowParameter, glow));
    /// </code>
    /// </example>
    /// <param name="channel">The channel's name, as its library declares it. A compiled library's <c>Channels</c> class lists them.</param>
    /// <param name="setter">What hears the channel's value.</param>
    /// <exception cref="ArgumentException">The library declares no such channel.</exception>
    public void Bind(string channel, Action<float> setter)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        ArgumentNullException.ThrowIfNull(setter);

        int index = Array.IndexOf(_library.Channels, channel);
        if (index < 0)
        {
            throw new ArgumentException(
                $"The library has no channel \"{channel}\". Its channels are {string.Join(", ", _library.Channels.Select(static name => $"\"{name}\""))}.",
                nameof(channel));
        }

        _setters[index] = setter;
        float value = _written[_library.ChannelSlots[index] * 4];
        if (!_owed && !float.IsNaN(value))
        {
            setter(value);
        }
    }

    /// <summary>Whether playback reached a tick raising the event <paramref name="name"/> recently enough to read it on this step.</summary>
    /// <remarks>
    /// A step reports every event at a tick it shows or crosses, each name once. A play reports the events at the tick it
    /// lands on. A report is readable from the animator step that makes it until its next step. A play or a finish reports
    /// toward that next step. Removal from the scene clears every report.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (_animator.Reached(CapsuleAssets.Animations.DoorAnim.Events.Clunk))
    /// {
    ///     _clunk.Play();
    /// }
    /// </code>
    /// </example>
    /// <param name="name">The event's name, as a clip raises it. A compiled library's <c>Events</c> class lists them.</param>
    public bool Reached(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return _reports.Readable(name);
    }

    /// <summary>Resumes a routine once <see cref="IsFinished"/> reads true, checked at the await and then in each step of this animator.</summary>
    /// <remarks>A clip already finished continues at once. Play the next clip before awaiting it.</remarks>
    /// <example>
    /// <code>
    /// _animator.Play(CapsuleAssets.Animations.DoorAnim.Clips.Open);
    /// await _animator.UntilFinished();
    /// </code>
    /// </example>
    public Wait UntilFinished() => new(_waits, this, null, FinishedCheck);

    /// <summary>Resumes a routine in the next step of this animator that reaches the event <paramref name="name"/>.</summary>
    /// <remarks>It always waits. A report made before the await is past.</remarks>
    /// <param name="name">The event's name, as a clip raises it. A compiled library's <c>Events</c> class lists them.</param>
    public Wait UntilReached(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return new Wait(_waits, this, name, ReachedCheck, suspends: true);
    }

    /// <summary>
    /// Resumes a routine once <paramref name="condition"/> reads true of this animator, checked at the await and then in
    /// each step of this animator.
    /// </summary>
    /// <remarks>Mark the lambda <see langword="static"/>. It then reads only the animator it is passed, and the wait allocates nothing.</remarks>
    /// <example>
    /// <code>
    /// await _animator.Until(static animator =&gt; animator.Tick &gt;= 12);
    /// </code>
    /// </example>
    public Wait Until(Func<Animator, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        return new Wait(_waits, this, condition, ConditionCheck);
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        foreach (Sprite frame in _library.Frames)
        {
            assets.Add(frame);
        }

        foreach (SpriteClip clip in _library.SpriteClips)
        {
            assets.Add(clip);
        }
    }

    /// <summary>Binds the library's parts beneath <paramref name="entity"/> and writes its rest pose.</summary>
    /// <inheritdoc/>
    protected internal override void OnAttached(Entity entity)
    {
        Entity?[] targets = new Entity?[_library.Parts.Length + 1];
        targets[0] = entity;
        Find(entity, targets);
        for (int part = 1; part < targets.Length; part++)
        {
            if (targets[part] is null)
            {
                string name = _library.Parts[part - 1];
                throw new InvalidOperationException(
                    $"The animation's part \"{name}\" is not beneath this {entity.GetType().Name}. Add an entity named \"{name}\" beneath it before adding the animator.");
            }
        }

        _targets = targets!;
        try
        {
            foreach (OwnedProperty owned in _library.Owned)
            {
                if (owned.Property is AnimationProperty.FlipX or AnimationProperty.FlipY)
                {
                    _renderers[owned.Target] = Only<SpriteRenderer>(owned.Target, owned.Property);
                }
                else if (owned.Property == AnimationProperty.Sprite)
                {
                    _sprites[owned.Target] = Only<SpriteAnimator>(owned.Target, owned.Property);
                    _sprites[owned.Target]!.ReserveReports(_library.SpriteEvents);
                }
            }

            for (Entity? above = entity; above is not null; above = above.Parent)
            {
                RequireSoleOwner(above);
            }

            for (int part = 1; part < _targets.Length; part++)
            {
                RequireSoleOwner(_targets[part]);
            }
        }
        catch
        {
            _targets = [];
            throw;
        }

        Capture();
        WriteRest(bindingOnly: true);
    }

    /// <inheritdoc/>
    protected internal override void OnDetached(Entity entity)
    {
        foreach (SpriteAnimator? sprite in _sprites)
        {
            if (sprite is { IsDriven: true })
            {
                sprite.Release();
            }
        }

        _targets = [];
        Clip = null;
        Array.Fill(_written, float.NaN);
        Array.Clear(_renderers);
        Array.Clear(_sprites);
    }

    /// <summary>Counts a clip played or rewound out of a scene from the tick the entity joins this one, and pays the channel setters a rewind owes.</summary>
    /// <inheritdoc/>
    protected internal override void OnAddedToScene()
    {
        _clock.Join(Entity!.SceneOrNull!.SteppingTick);
        PayOwed();
    }

    /// <summary>
    /// Writes the rest pose back, rewinds <see cref="Clip"/> to its first tick and clears <see cref="Paused"/>. A reused
    /// entity replays the clip from its first tick.
    /// </summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        Paused = false;
        _steppedTick = -1;
        _finishOwed = false;
        _owed = true;
        _reports.Clear();
        WriteRest(bindingOnly: false);
        if (Clip is { } clip)
        {
            Start(clip, 0);
            _clock.Start(null);
        }

        FollowSteps();
    }

    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        _reports.Roll();
        _steppedTick = context.Tick;
        if (Clip is { } clip)
        {
            bool advanced = _clock.TryAdvance(context.Tick, Paused, out float ticks);
            bool finishing = _finishOwed;
            _finishOwed = false;
            if (advanced && !IsFinished)
            {
                Advance(clip, ticks);
                finishing = IsFinished;
            }

            if (finishing)
            {
                Finished?.Invoke();
            }
        }

        if (!Steps)
        {
            FollowSteps();
        }

        // Last. A routine resumed here reads the whole step and may play the next clip.
        _waits.Wake();
    }

    // An animator steps while its clip has ticks to spend or a finish to raise, and for the step after one reports events,
    // which clears them.
    internal override bool Steps => (Clip is not null && (!IsFinished || _finishOwed)) || _reports.Any;

    private void RequirePlayable(AnimationClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);

        if (!ReferenceEquals(clip.Library, _library))
        {
            throw new ArgumentException(
                $"The clip \"{clip.Name}\" belongs to another library. Play a clip of the library this animator was built on.",
                nameof(clip));
        }

        if (_targets.Length == 0)
        {
            throw new InvalidOperationException("The animator has no entity yet. Add it to its entity, after the parts, before playing a clip.");
        }
    }

    // Lands clip at tick: writes what it keys there and holds everything else.
    private void Start(AnimationClip clip, int tick)
    {
        Clip = clip;
        Tick = tick;
        IsFinished = !clip.Loop && tick == clip.Duration;
        _finishOwed = false;
        _clock.Start(Entity?.SceneOrNull?.SteppingTick);
        Array.Clear(_next);
        Array.Fill(_anchor, -1);

        // A sprite this clip doesn't key goes back to its own clock.
        OwnedProperty[] owned = _library.Owned;
        for (int slot = 0; slot < owned.Length; slot++)
        {
            if (owned[slot].Property == AnimationProperty.Sprite
                && !Keys(clip, slot)
                && _sprites[owned[slot].Target] is { IsDriven: true } sprite)
            {
                sprite.Release();
            }
        }

        // A play writes every value its clip keys, whatever game code wrote since.
        foreach (AnimationTrack track in clip.Tracks)
        {
            _written[track.Slot * 4] = float.NaN;
        }

        ReportEvents(tick - 1, tick, pending: true);
        Apply(clip, tick, 0);
        FollowSteps();
    }

    private static bool Keys(AnimationClip clip, int slot)
    {
        foreach (AnimationTrack track in clip.Tracks)
        {
            if (track.Slot == slot)
            {
                return true;
            }
        }

        return false;
    }

    // Moves the clip on by ticks, wrapping a loop and stopping one that doesn't at its end, and reports every event
    // crossed. Whole passes of a loop report once and are skipped.
    private void Advance(AnimationClip clip, float ticks)
    {
        int duration = clip.Duration;
        int from = Tick;
        bool lapped = false;
        long steps = ticks > 1f ? AnimationClock.Steps(ticks, duration, clip.Loop, out lapped) : (long)ticks;
        if (lapped)
        {
            ReportEvents(-1, duration - 1, pending: false);
        }

        if (steps == 0 && !lapped)
        {
            return;
        }

        // A sprite runs through at most two of the passes a step laps. A key reclaims it in the first, and every later
        // pass repeats the second.
        long to = Tick + steps;
        long crossed = steps + (lapped ? duration * Math.Min((long)(ticks / duration), 2L) : 0L);
        if (!clip.Loop)
        {
            to = Math.Min(to, duration);
            crossed = to - from;
            ReportEvents(Tick, (int)to, pending: false);
            Tick = (int)to;
            IsFinished = Tick == duration;
        }
        else if (to >= duration)
        {
            ReportEvents(Tick, duration - 1, pending: false);
            Tick = (int)(to - duration);
            ReportEvents(-1, Tick, pending: false);
            Array.Clear(_next);
        }
        else
        {
            ReportEvents(Tick, (int)to, pending: false);
            Tick = (int)to;
        }

        Apply(clip, from, crossed);
    }

    // Reports the events at ticks after from, up to and including to.
    private void ReportEvents(int from, int to, bool pending)
    {
        int[] ticks = Clip!.EventTicks;
        string[] names = Clip.EventNames;
        for (int i = 0; i < ticks.Length && ticks[i] <= to; i++)
        {
            if (ticks[i] > from)
            {
                _reports.Report(names[i], pending);
            }
        }
    }

    // Writes each track whose value can have changed by Tick, crossed ticks on from tick from. A track holding a value
    // costs one compare. Crossing none lands the clip at Tick. A sprite track crossing more than one tick runs key by key,
    // as steps at speed one would, and every frame of every clip it plays reports.
    private void Apply(AnimationClip clip, int from, long crossed)
    {
        AnimationTrack[] tracks = clip.Tracks;
        Span<float> value = stackalloc float[4];
        int tick = Tick;
        for (int i = 0; i < tracks.Length; i++)
        {
            AnimationTrack track = tracks[i];
            if (track.Property == AnimationProperty.Sprite && crossed > 1)
            {
                RunSprite(clip, track, i, from, crossed, value);
            }
            else if (tick >= _next[i])
            {
                _next[i] = track.Sample(tick, clip.Duration, clip.Loop, value);
                if (track.Property == AnimationProperty.Sprite)
                {
                    DriveSprite(track, i, tick, (int)value[0], land: crossed == 0);
                }
                else
                {
                    Write(track.Slot, value[..track.Width]);
                }
            }
        }
    }

    // Runs a sprite track crossed ticks on from tick from, counted on past a loop's end. The clip of each key runs on to
    // the tick before the next key or wrap, which is then reached.
    private void RunSprite(AnimationClip clip, AnimationTrack track, int index, int from, long crossed, Span<float> value)
    {
        long end = from + crossed;
        for (long at = from; at < end;)
        {
            int tick = Wrap(clip, at);
            int next = track.NextKeyTick(tick);
            long reached = next != int.MaxValue ? at - tick + next : clip.Loop ? at - tick + clip.Duration : long.MaxValue;
            if (reached > end)
            {
                VisitSprite(clip, track, index, Wrap(clip, end), value);
                break;
            }

            if (reached - 1 > at)
            {
                VisitSprite(clip, track, index, Wrap(clip, reached - 1), value);
            }

            VisitSprite(clip, track, index, Wrap(clip, reached), value);
            at = reached;
        }
    }

    // A tick counted on past a loop's end, as the clip shows it.
    private static int Wrap(AnimationClip clip, long at) => clip.Loop ? (int)(at % clip.Duration) : (int)at;

    private void VisitSprite(AnimationClip clip, AnimationTrack track, int index, int tick, Span<float> value)
    {
        _next[index] = track.Sample(tick, clip.Duration, clip.Loop, value);
        DriveSprite(track, index, tick, (int)value[0], land: false);
    }

    // A frame key shows its frame. A clip key plays its clip on this clip's timeline from the key's tick, checked every
    // tick, and lands it afresh at each play and each time the timeline reaches the key. A key reached takes the sprite
    // back from a game's play.
    private void DriveSprite(AnimationTrack track, int index, int at, int sprite, bool land)
    {
        SpriteAnimator animator = _sprites[track.Target]!;
        int slot = track.Slot * 4;
        int anchor = track.KeyTickAt(at);
        bool reached = anchor == at;
        if (sprite >= 0)
        {
            _anchor[index] = -1;
            if (_written[slot] != sprite || (reached && !animator.IsDriven))
            {
                _written[slot] = sprite;
                animator.ShowFrame(_library.Frames[sprite], driven: true);
            }

            return;
        }

        SpriteClip clip = _library.SpriteClips[-1 - sprite];
        int tick = Math.Max(0, at - anchor);
        _next[index] = at + 1;
        if (land || reached || anchor != _anchor[index] || _written[slot] != sprite)
        {
            _anchor[index] = anchor;
            _written[slot] = sprite;
            animator.Drive(clip, tick, land: true);
        }
        else if (animator.IsDriven)
        {
            animator.Drive(clip, tick, land: false);
        }
    }

    // Writes value to an owned property unless it already holds it.
    private void Write(int slot, ReadOnlySpan<float> value)
    {
        Span<float> written = _written.AsSpan(slot * 4, value.Length);
        bool same = true;
        for (int i = 0; i < value.Length; i++)
        {
            same &= written[i] == value[i];
        }

        if (same)
        {
            return;
        }

        value.CopyTo(written);
        OwnedProperty owned = _library.Owned[slot];
        if (owned.Property == AnimationProperty.Channel)
        {
            if (!_owed)
            {
                _setters[owned.Target]?.Invoke(value[0]);
            }

            return;
        }

        Entity target = _targets[owned.Target];
        switch (owned.Property)
        {
            case AnimationProperty.Position:
                target.Position = new Vector2(value[0], value[1]);
                break;
            case AnimationProperty.Rotation:
                target.Rotation = value[0];
                break;
            case AnimationProperty.Scale:
                target.Scale = new Vector2(value[0], value[1]);
                break;
            case AnimationProperty.Tint:
                target.Tint = new ColorRgba((byte)value[0], (byte)value[1], (byte)value[2], (byte)value[3]);
                break;
            case AnimationProperty.ZIndex:
                target.ZIndex = (int)value[0];
                break;
            case AnimationProperty.Visible:
                target.Visible = value[0] != 0f;
                break;
            case AnimationProperty.FlipX:
                _renderers[owned.Target]!.FlipX = value[0] != 0f;
                break;
            case AnimationProperty.FlipY:
                _renderers[owned.Target]!.FlipY = value[0] != 0f;
                break;
        }
    }

    // Remembers, as rest, what each owned property without a declared rest shows.
    private void Capture()
    {
        OwnedProperty[] owned = _library.Owned;
        for (int slot = 0; slot < owned.Length; slot++)
        {
            Span<float> rest = _rest.AsSpan(slot * 4, 4);
            OwnedProperty property = owned[slot];
            if (property.HasRest)
            {
                property.Rest.CopyTo(rest);
                continue;
            }

            Entity target = _targets[property.Target];
            switch (property.Property)
            {
                case AnimationProperty.Position:
                    rest[0] = target.Position.X;
                    rest[1] = target.Position.Y;
                    break;
                case AnimationProperty.Rotation:
                    rest[0] = target.Rotation;
                    break;
                case AnimationProperty.Scale:
                    rest[0] = target.Scale.X;
                    rest[1] = target.Scale.Y;
                    break;
                case AnimationProperty.Tint:
                    rest[0] = target.Tint.R;
                    rest[1] = target.Tint.G;
                    rest[2] = target.Tint.B;
                    rest[3] = target.Tint.A;
                    break;
                case AnimationProperty.ZIndex:
                    rest[0] = target.ZIndex;
                    break;
                case AnimationProperty.Visible:
                    rest[0] = target.Visible ? 1f : 0f;
                    break;
                case AnimationProperty.FlipX:
                    rest[0] = _renderers[property.Target]!.FlipX ? 1f : 0f;
                    break;
                case AnimationProperty.FlipY:
                    rest[0] = _renderers[property.Target]!.FlipY ? 1f : 0f;
                    break;
                case AnimationProperty.Sprite:
                    // The tick, kept as rest, is no sprite value, and the first sprite key writes.
                    SpriteAnimator sprite = _sprites[property.Target]!;
                    _restClips[slot] = sprite.Clip;
                    _restFrames[slot] = sprite.Frame;
                    rest[0] = sprite.Tick;
                    continue;
            }

            rest.CopyTo(_written.AsSpan(slot * 4, 4));
        }
    }

    // Writes the rest pose to every owned property, or, as the animator binds, to those whose rest the library declares.
    private void WriteRest(bool bindingOnly)
    {
        OwnedProperty[] owned = _library.Owned;
        for (int slot = 0; slot < owned.Length; slot++)
        {
            OwnedProperty property = owned[slot];
            if (bindingOnly && !property.HasRest)
            {
                continue;
            }

            int width = AnimationTrack.WidthOf(property.Property);
            if (property.Property != AnimationProperty.Sprite)
            {
                _written[slot * 4] = float.NaN;
                Write(slot, _rest.AsSpan(slot * 4, width));
                continue;
            }

            // A sprite at rest plays on its own clock, and the next sprite key takes it again.
            SpriteAnimator sprite = _sprites[property.Target]!;
            int value = (int)_rest[slot * 4];
            if (property.HasRest && value >= 0)
            {
                sprite.ShowFrame(_library.Frames[value], driven: false);
            }
            else if (property.HasRest)
            {
                sprite.Play(_library.SpriteClips[-1 - value], restart: true);
            }
            else if (_restClips[slot] is { } clip)
            {
                sprite.Play(clip, value);
            }
            else
            {
                sprite.ShowFrame(_restFrames[slot], driven: false);
            }

            _written[slot * 4] = float.NaN;
        }
    }

    // Collects each part beneath entity by the name its code requested, stopping beneath another animator.
    private void Find(Entity entity, Entity?[] targets)
    {
        foreach (Entity child in entity.Children)
        {
            int part = Array.IndexOf(_library.Parts, child.RequestedName);
            if (part >= 0)
            {
                if (targets[part + 1] is not null)
                {
                    throw new InvalidOperationException(
                        $"Two entities beneath this {targets[0]!.GetType().Name} are named \"{child.RequestedName}\", and the animation's part must name one. Rename one of them.");
                }

                targets[part + 1] = child;
            }

            if (!child.Has<Animator>())
            {
                Find(child, targets);
            }
        }
    }

    // The one component of type T on a target, which its flips or sprite keys need.
    private T Only<T>(int target, AnimationProperty property)
        where T : Component
    {
        T? found = null;
        foreach (Component component in _targets[target].Components)
        {
            if (component is T match)
            {
                if (found is not null)
                {
                    throw new InvalidOperationException(
                        $"{Describe(target)} has two {typeof(T).Name}s, and its {property} keys must write one. Keep one on the entity.");
                }

                found = match;
            }
        }

        return found ?? throw new InvalidOperationException(
            $"{Describe(target)} has no {typeof(T).Name}, which its {property} keys write. Add one before adding the animator.");
    }

    // Throws when another animator on entity has bound a property this one owns.
    private void RequireSoleOwner(Entity entity)
    {
        foreach (Component component in entity.Components)
        {
            if (component is not Animator other || ReferenceEquals(other, this))
            {
                continue;
            }

            foreach (OwnedProperty mine in _library.Owned)
            {
                foreach (OwnedProperty theirs in other._library.Owned)
                {
                    if (mine.Property == theirs.Property
                        && mine.Property != AnimationProperty.Channel
                        && theirs.Target < other._targets.Length
                        && ReferenceEquals(other._targets[theirs.Target], _targets[mine.Target]))
                    {
                        throw new InvalidOperationException(
                            $"Two animators key {mine.Property} on {Describe(mine.Target)}. Key each property in one library.");
                    }
                }
            }
        }
    }

    // Hands the channel setters the values a rewind out of a scene held back.
    private void PayOwed()
    {
        if (!_owed)
        {
            return;
        }

        _owed = false;
        for (int channel = 0; channel < _setters.Length; channel++)
        {
            _setters[channel]?.Invoke(_written[_library.ChannelSlots[channel] * 4]);
        }
    }

    private string Describe(int target) => target == 0
        ? $"The animator's {_targets[0].GetType().Name}"
        : $"The part \"{_library.Parts[target - 1]}\"";

    private bool ReachedThisTick(string name) => _steppedTick == _waits.Tick && _reports.Readable(name);

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Clip", Clip?.Name);
        if (Clip is not { } clip)
        {
            panel.Command("Reset", Reset);
            return;
        }

        panel.Field("Tick", string.Create(CultureInfo.InvariantCulture, $"{Tick} of {clip.Duration}"));
        panel.Field("Loop", clip.Loop);
        panel.Field("IsFinished", IsFinished);
        panel.Field("Speed", Speed);
        panel.Toggle("Paused", Paused, paused => Paused = paused);
        panel.Command("Back 10", () => Scrub(-10));
        panel.Command("Back 1", () => Scrub(-1));
        panel.Command("Forward 1", () => Scrub(1));
        panel.Command("Forward 10", () => Scrub(10));
        panel.Command("Restart", () => Play(clip, restart: true));
        panel.Command("Reset", Reset);
    }

    // Pauses on the tick ticks away, wrapping a loop and clamping a clip that doesn't.
    private void Scrub(int ticks)
    {
        AnimationClip clip = Clip!;
        int duration = clip.Duration;
        int tick = Tick + ticks;
        Paused = true;
        Play(clip, clip.Loop ? ((tick % duration) + duration) % duration : Math.Clamp(tick, 0, duration));
    }
}
