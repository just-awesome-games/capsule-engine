using System.Globalization;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Animation;

/// <summary>
/// Plays a <see cref="SpriteClip"/> on the fixed step and writes its current frame into the
/// <see cref="SpriteRenderer"/> given at construction and into each layer given with it. It owns
/// those renderers' <see cref="SpriteRenderer.Sprite"/> and nothing else.
/// </summary>
/// <remarks>
/// Playback advances on ticks, and the frame an entity is on is simulation state.
/// <para>
/// Every write reaches the renderer and every layer together. A layer never drifts from the renderer.
/// Each layer draws the frame through its own <see cref="SpriteRenderer.Variant"/>, such as a hat
/// drawn over an avatar. Construction writes the renderer's frame into each layer.
/// </para>
/// <para>
/// An entity reading the animator in <see cref="Entity.OnStep"/> sees the frame the previous step drew. A routine that
/// awaits <see cref="UntilFinished"/>, <see cref="UntilReached"/> or <see cref="Until"/> goes on inside the animator's
/// step that meets it, before contacts settle.
/// </para>
/// </remarks>
/// <example>
/// An avatar with a hat drawn over every frame it plays:
/// <code>
/// SpriteRenderer avatar = new(CapsuleAssets.Sprites.AvatarSheet.Frames.Idle0);
/// SpriteRenderer hat = new(avatar.Sprite)
/// {
///     Variant = CapsuleAssets.Sprites.AvatarHatSheet.Variant,
/// };
/// Add(avatar);
/// Add(hat);
/// Add(new SpriteAnimator(avatar, hat));
/// </code>
/// </example>
public sealed class SpriteAnimator : Component
{
    private static readonly Func<object?, object?, bool> FinishedCheck = static (animator, _) => ((SpriteAnimator)animator!).IsFinished;

    private static readonly Func<object?, object?, bool> ReachedCheck =
        static (animator, name) => ((SpriteAnimator)animator!).ReachedThisTick((string)name!);

    private static readonly Func<object?, object?, bool> ConditionCheck =
        static (animator, condition) => ((Func<SpriteAnimator, bool>)condition!)((SpriteAnimator)animator!);

    private readonly SpriteRenderer _renderer;
    private readonly SpriteRenderer[] _layers;

    private AnimationPlayback _playback;
    private AnimationClock _clock = new();

    // The clip a chained play hands on to when Clip finishes. Any other play clears it.
    private SpriteClip? _then;

    // What the animator's most recent step reported, which Reached reads, and what was reported since.
    private AnimationReports _reports = new();

    // The tick of the animator's last step, which made its readable reports. A wait reads a report only on the step
    // that made it.
    private long _steppedTick = -1;

    // Whether a Finish owes the next step its handover or Finished.
    private bool _finishOwed;

    // The tick an Animator last drove the clip to, counted from where it started it.
    private int _drivenTick;

    private readonly WaitSource _waits;

    /// <summary>Raised on the step that spends a non-looping clip's last tick, as <see cref="IsFinished"/> turns true.</summary>
    /// <remarks>
    /// A clip chained by <see cref="Play(SpriteClip, SpriteClip, bool)"/> raises it only as the clip after it finishes. A
    /// play that lands finished raises nothing. <see cref="RemovesEntityWhenFinished"/> reads <see cref="IsFinished"/>
    /// after the handlers return, and a handler that starts another clip from a tick it hasn't finished keeps the entity.
    /// </remarks>
    /// <example>
    /// A burst that hides as its clip ends:
    /// <code>
    /// _animator.Finished += () => _burst.Visible = false;
    /// </code>
    /// </example>
    public event Action? Finished;

    /// <summary>The clip playing, or null until one is played.</summary>
    public SpriteClip? Clip { get; private set; }

    /// <summary>The frame of <see cref="Clip"/> currently drawn, counted from 0. Reads 0 while nothing plays.</summary>
    public int FrameIndex => _playback.FrameIndex;

    /// <summary>The frame written to the renderer. Reads the renderer's own sprite until a clip plays.</summary>
    public Sprite Frame => Clip is { } clip ? clip.Frames[_playback.FrameIndex] : _renderer.Sprite;

    /// <summary>
    /// Whether a non-looping clip has spent its last frame's ticks. A looping clip never finishes, and
    /// neither does an animator with no clip to play.
    /// </summary>
    public bool IsFinished => _playback.IsFinished;

    /// <summary>
    /// How many ticks have elapsed since the current pass through <see cref="Clip"/> began,
    /// counting every earlier frame's ticks plus those spent on the frame drawn. It reaches the
    /// clip's total ticks once a non-looping clip finishes, and reads 0 while nothing plays.
    /// </summary>
    /// <remarks>
    /// Passing this value to <see cref="Play(SpriteClip, int)"/> reproduces this position.
    /// </remarks>
    public int Tick => Clip is { } clip ? _playback.TickOf(clip.FrameTicks) : 0;

    /// <summary>
    /// How many ticks have been spent on the frame drawn. It reads 0 on the step a frame begins, and
    /// 0 while nothing plays.
    /// </summary>
    /// <remarks>
    /// A finished non-looping clip reads its last frame's full ticks. Passing
    /// <see cref="FrameIndex"/> and this value to <see cref="PlayAtFrame"/> reproduces this position.
    /// </remarks>
    public int FrameTick => _playback.TicksElapsed;

    /// <summary>Whether the clip holds on its current frame while the entity keeps stepping.</summary>
    /// <remarks>
    /// A held clip keeps drawing its frame, and <see cref="Tick"/> and <see cref="IsFinished"/> do
    /// not change. A held step spends the step a <c>Play</c> holds its first frame for. <c>Play</c>
    /// leaves this as it is. Removal from the scene clears it.
    /// </remarks>
    /// <example>
    /// Showing one frame of a clip, frozen:
    /// <code>
    /// _animator.Play(clip, atTick: 6);
    /// _animator.Paused = true;
    /// </code>
    /// </example>
    public bool Paused { get; set; }

    /// <summary>
    /// Whether the animator removes its entity from the scene when a non-looping clip finishes. False
    /// by default.
    /// </summary>
    /// <remarks>
    /// The animator calls <see cref="Scene.Remove(Entity)"/> on its own entity in the step that finds
    /// <see cref="IsFinished"/>, and the removal lands at that step's end. The last frame draws for its
    /// own ticks. A pooled entity replays the clip from its first frame when reused. The setting survives
    /// removal.
    /// <para>
    /// A <see cref="Paused"/> animator keeps its entity until it
    /// is unpaused. A hold by <see cref="Scene.Freeze(int)"/> or <see cref="Scene.Paused"/> delays the
    /// removal by as many steps as the hold lasts.
    /// </para>
    /// </remarks>
    /// <example>
    /// A pooled impact that plays once and leaves:
    /// <code>
    /// _animator = new SpriteAnimator(sprite) { RemovesEntityWhenFinished = true };
    /// Add(_animator);
    /// _animator.Play(CapsuleAssets.Sprites.EffectsSheet.Clips.Impact);
    /// </code>
    /// </example>
    public bool RemovesEntityWhenFinished
    {
        get;
        set
        {
            field = value;
            FollowSteps();
        }
    }

    // Whether an Animator's sprite track drives what the animator shows, in place of its own clock. A Play or a Finish
    // takes it back.
    internal bool IsDriven { get; private set; }

    /// <summary>Creates an animator writing its frame into <paramref name="renderer"/> and each of <paramref name="layers"/>.</summary>
    /// <param name="renderer">The renderer whose frame this animator writes, and which <see cref="Frame"/> reads before a clip plays.</param>
    /// <param name="layers">More renderers shown the same frame, each through its own <see cref="SpriteRenderer.Variant"/>. None by default.</param>
    public SpriteAnimator(SpriteRenderer renderer, params ReadOnlySpan<SpriteRenderer> layers)
    {
        ArgumentNullException.ThrowIfNull(renderer);

        foreach (SpriteRenderer layer in layers)
        {
            ArgumentNullException.ThrowIfNull(layer, nameof(layers));
        }

        _renderer = renderer;
        _layers = layers.ToArray();
        _waits = CreateWaitSource();
        foreach (SpriteRenderer layer in _layers)
        {
            layer.Sprite = renderer.Sprite;
        }
    }

    /// <summary>How many clip ticks each step advances. One by default, and zero holds the frame.</summary>
    /// <remarks>
    /// A fraction of a tick carries over to later steps. The carry restarts on every <c>Play</c> and
    /// on removal from the scene. <see cref="Tick"/> and <see cref="FrameTick"/> stay whole ticks. A
    /// frame crossed inside one step is never drawn and never places its boxes. <see cref="Paused"/> holds
    /// the clip whatever the speed.
    /// Removal from the scene keeps the speed, unlike <see cref="Paused"/>. Reverse playback is a
    /// reversed clip.
    /// </remarks>
    public float Speed
    {
        get => _clock.Speed;
        set => _clock.Speed = value;
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        if (Clip is { } clip)
        {
            assets.Add(clip);
        }

        if (_then is { } then)
        {
            assets.Add(then);
        }
    }

    /// <summary>
    /// Whether playback reached a frame raising the event <paramref name="name"/> recently enough to
    /// read it on this step.
    /// </summary>
    /// <remarks>
    /// A frame's events are reported when stepping enters it. That is every frame a step crosses, and
    /// frame 0 again on every loop wrap. A step reports each event once. A <c>Play</c> reports the frame
    /// it lands on only when it lands on that frame's first tick. Playing the clip already playing
    /// without a restart reports nothing.
    /// <para>
    /// A report is readable from the animator step that makes it until the animator's next step. A
    /// <c>Play</c> reports toward the animator's next step. A reader that steps after the animator sees
    /// the event on that step, and a reader that steps before it sees the event one step later. A routine
    /// awaiting <see cref="UntilReached"/> goes on in the animator step that makes the report. A held
    /// animator's reports stay readable until it steps. Removal from the scene clears every report, and
    /// its rewind reports frame 0 toward the animator's first step after it rejoins a scene.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// if (_animator.Reached(CapsuleAssets.Sprites.Actors.WalkerSheet.Events.Footstep))
    /// {
    ///     _footstep.Play();
    /// }
    /// </code>
    /// </example>
    /// <param name="name">The event's name as the sheet declared it. The sheet's generated <c>Events</c> class lists them.</param>
    public bool Reached(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return _reports.Readable(name);
    }

    /// <summary>Plays <paramref name="clip"/> from its first frame and draws that frame on this step.</summary>
    /// <remarks>
    /// The first frame holds for exactly its own ticks, counted from the tick of this call wherever
    /// in the step it came from. Called outside a step, it holds from the next step. Called on an
    /// animator in no scene, it counts from the tick its entity joins one.
    /// <para>
    /// Playing the clip already playing leaves it where it is unless <paramref name="restart"/> is true,
    /// and drops any clip chained after it. A finished non-looping clip still counts as playing.
    /// </para>
    /// </remarks>
    public void Play(SpriteClip clip, bool restart = false)
    {
        ArgumentNullException.ThrowIfNull(clip);

        if (ReferenceEquals(Clip, clip) && !restart)
        {
            _then = null;
            IsDriven = false;
            FollowSteps();

            return;
        }

        Clip = clip;
        _playback.Restart();
        Reposition(clip);
    }

    /// <summary>Spends the rest of <see cref="Clip"/> at once, landing on its last frame, finished.</summary>
    /// <remarks>
    /// The events of every frame it skips report toward the animator's next step, which raises <see cref="Finished"/>
    /// or plays the clip chained after it. A finished clip stays finished.
    /// </remarks>
    /// <example>
    /// Skipping an entrance to its last frame:
    /// <code>
    /// _animator.Finish();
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
            throw new InvalidOperationException("A looping clip has no end to finish on. Play a clip that does not loop, or set Paused to hold this one.");
        }

        IsDriven = false;
        if (_playback.IsFinished)
        {
            return;
        }

        ReadOnlySpan<int> frameTicks = clip.FrameTicks;
        int last = frameTicks.Length - 1;
        for (int frame = _playback.FrameIndex + 1; frame <= last; frame++)
        {
            _reports.Report(clip.EventsAt(frame), pending: true);
        }

        bool moved = _playback.FrameIndex != last;
        _playback.SeekFrame(last, frameTicks[last], finished: true);
        _finishOwed = true;
        FollowSteps();
        if (moved)
        {
            Write(clip.Frames[last]);
        }
    }

    /// <summary>
    /// Plays <paramref name="clip"/> as <see cref="Play(SpriteClip, bool)"/> does, then plays <paramref name="then"/>
    /// from its first frame on the step <paramref name="clip"/> finishes.
    /// </summary>
    /// <remarks>
    /// The last frame of <paramref name="clip"/> draws for its own ticks, and the first frame of
    /// <paramref name="then"/> holds for its own ticks from the step that swaps them. Any other play replaces the
    /// follow-up. A paused animator swaps once it is unpaused. <see cref="RemovesEntityWhenFinished"/> waits for
    /// <paramref name="then"/> to finish.
    /// </remarks>
    /// <example>
    /// A door that opens, then idles open:
    /// <code>
    /// _animator.Play(CapsuleAssets.Sprites.DoorSheet.Clips.Opening, then: CapsuleAssets.Sprites.DoorSheet.Clips.Open);
    /// </code>
    /// </example>
    /// <param name="clip">The clip to play first. Must not loop.</param>
    /// <param name="then">The clip to play when <paramref name="clip"/> finishes.</param>
    /// <param name="restart">Whether to restart <paramref name="clip"/> when it is already playing.</param>
    public void Play(SpriteClip clip, SpriteClip then, bool restart = false)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(then);
        if (clip.Loop)
        {
            throw new ArgumentException(
                "A looping clip never finishes, and nothing would play after it. Pass a clip that does not loop.",
                nameof(clip));
        }

        Play(clip, restart);
        _then = then;
        FollowSteps();
    }

    /// <summary>
    /// Plays <paramref name="clip"/> positioned as though it had started <paramref name="atTick"/>
    /// ticks ago, and draws that frame on this step.
    /// </summary>
    /// <remarks>
    /// The frame reached holds for the rest of its ticks, counted from the tick of this call. A
    /// looping clip wraps the tick. A non-looping clip clamps a tick at or past its total to the last
    /// frame, finished. This overload always repositions, even onto the clip already playing.
    /// </remarks>
    public void Play(SpriteClip clip, int atTick)
    {
        ArgumentNullException.ThrowIfNull(clip);

        _playback.Seek(clip.FrameTicks, clip.Loop, atTick);
        Clip = clip;
        Reposition(clip);
    }

    /// <summary>
    /// Plays <paramref name="clip"/> on frame <paramref name="frameIndex"/> with
    /// <paramref name="frameTick"/> of its ticks already spent, and draws that frame on this step.
    /// </summary>
    /// <remarks>
    /// The frame holds for the rest of its own ticks, counted from the tick of this call. This method
    /// always repositions, even onto the clip already playing. A frame tick equal to a non-looping
    /// clip's last frame ticks lands finished, as <see cref="FrameTick"/> reads once such a clip
    /// finishes. A variant swap landing on a frame's first tick reports that frame's events again.
    /// </remarks>
    /// <example>
    /// Swapping a walk for its carrying variant mid-stride:
    /// <code>
    /// _animator.PlayAtFrame(walkCarrying, _animator.FrameIndex, _animator.FrameTick);
    /// </code>
    /// </example>
    /// <param name="clip">The clip to play.</param>
    /// <param name="frameIndex">The frame to draw, counted from 0.</param>
    /// <param name="frameTick">Ticks already spent on that frame. Not negative, and less than that frame's ticks except on a non-looping clip's last frame, which also takes its full ticks.</param>
    public void PlayAtFrame(SpriteClip clip, int frameIndex, int frameTick)
    {
        ArgumentNullException.ThrowIfNull(clip);

        ReadOnlySpan<int> frameTicks = clip.FrameTicks;
        if ((uint)frameIndex >= (uint)frameTicks.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameIndex),
                frameIndex,
                $"The clip has {frameTicks.Length} frames. Pass a frame index from 0 to {frameTicks.Length - 1}.");
        }

        int hold = frameTicks[frameIndex];
        bool finished = !clip.Loop && frameIndex == frameTicks.Length - 1 && frameTick == hold;
        if (frameTick < 0 || (frameTick >= hold && !finished))
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameTick),
                frameTick,
                clip.Loop || frameIndex != frameTicks.Length - 1
                    ? $"Frame {frameIndex} holds for {hold} ticks. Pass a frame tick from 0 to {hold - 1}."
                    : $"The last frame holds for {hold} ticks. Pass a frame tick from 0 to {hold}, where {hold} lands finished.");
        }

        Clip = clip;
        _playback.SeekFrame(frameIndex, frameTick, finished);
        Reposition(clip);
    }

    /// <summary>Resumes a routine once <see cref="IsFinished"/> reads true, checked at the await and then in each step of this animator.</summary>
    /// <remarks>
    /// A clip already finished continues at once. Play the next clip before awaiting it. The animator resumes a routine
    /// only on a tick its sequence has stepped, and an owner holding the sequence holds the routine.
    /// </remarks>
    /// <example>
    /// <code>
    /// _animator.Play(CapsuleAssets.Sprites.AvatarSheet.Clips.Wave);
    /// await _animator.UntilFinished();
    /// </code>
    /// </example>
    public Wait UntilFinished() => new(_waits, this, null, FinishedCheck);

    /// <summary>Resumes a routine in the next step of this animator that reaches the event <paramref name="name"/>.</summary>
    /// <remarks>
    /// It always waits. A report made before the await is past, and a loop awaiting the same event meets each report once.
    /// </remarks>
    /// <example>
    /// <code>
    /// _animator.Play(CapsuleAssets.Sprites.AvatarSheet.Clips.Jump);
    /// await _animator.UntilReached(CapsuleAssets.Sprites.AvatarSheet.Events.Takeoff);
    /// _body.Velocity = JumpVelocity;
    /// </code>
    /// </example>
    /// <param name="name">The event's name as the sheet declared it. The sheet's generated <c>Events</c> class lists them.</param>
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
    /// await _animator.Until(static animator =&gt; animator.FrameIndex == 3);
    /// </code>
    /// </example>
    public Wait Until(Func<SpriteAnimator, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        return new Wait(_waits, this, condition, ConditionCheck);
    }

    private void Reposition(SpriteClip clip)
    {
        _then = null;
        _finishOwed = false;
        IsDriven = false;
        _clock.Start(Entity?.SceneOrNull?.SteppingTick);

        if (_playback.TicksElapsed == 0 && !_playback.IsFinished)
        {
            _reports.Report(clip.EventsAt(_playback.FrameIndex), pending: true);
        }

        FollowSteps();
        Write(clip.Frames[_playback.FrameIndex]);
    }

    // Shows clip tick ticks in, as an Animator's sprite track drives it, which stops the animator's own clock. Moving on
    // steps through every frame between and reports each, as the animator's own step would. Landing places the clip
    // as Play(clip, atTick) does. Reports go toward the animator's next step.
    internal void Drive(SpriteClip clip, int tick, bool land)
    {
        if (!land && IsDriven && ReferenceEquals(Clip, clip) && tick >= _drivenTick)
        {
            int drawn = _playback.FrameIndex;
            Advance(clip, tick - _drivenTick, pending: true);
            _drivenTick = tick;
            FollowSteps();
            if (_playback.FrameIndex != drawn)
            {
                Write(clip.Frames[_playback.FrameIndex]);
            }

            return;
        }

        Clip = clip;
        _playback.Seek(clip.FrameTicks, clip.Loop, tick);
        Reposition(clip);
        IsDriven = true;
        _drivenTick = tick;
        FollowSteps();
    }

    // Shows frame alone, with no clip, driven as an Animator's sprite track drives it or left to the game as its rest
    // pose does.
    internal void ShowFrame(Sprite frame, bool driven)
    {
        _then = null;
        _finishOwed = false;
        Clip = null;
        _playback.Restart();
        IsDriven = driven;
        FollowSteps();
        Write(frame);
    }

    // Makes room for names distinct event names, which the clips an Animator drives here report.
    internal void ReserveReports(int names) => _reports.Reserve(names);

    // Hands the clip an Animator drove back to the animator's own clock, from where the drive left it.
    internal void Release()
    {
        IsDriven = false;
        _clock.Start(Entity?.SceneOrNull?.SteppingTick);
        FollowSteps();
    }

    /// <summary>Counts a clip played or rewound out of a scene from the tick the entity joins this one.</summary>
    /// <inheritdoc/>
    protected internal override void OnAddedToScene() => _clock.Join(Entity!.SceneOrNull!.SteppingTick);

    /// <summary>Rewinds to <see cref="Clip"/>'s first frame, keeps the clip and any clip chained after it, and clears <see cref="Paused"/>. A reused entity replays that clip from its first frame.</summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        Paused = false;
        _steppedTick = -1;
        _finishOwed = false;
        _drivenTick = 0;
        _reports.Clear();
        if (Clip is { } clip)
        {
            _playback.Restart();
            _clock.Start(null);
            _reports.Report(clip.EventsAt(0), pending: true);
            Write(clip.Frames[0]);
        }

        FollowSteps();
    }

    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        StepClip(context);

        // A clip with ticks to spend keeps stepping. Only one finished, or none, can end it.
        if (Clip is null || _playback.IsFinished)
        {
            FollowSteps();
        }

        // Last. A routine resumed here reads the whole step and may play the next clip.
        _waits.Wake();
    }

    // An animator steps while a clip of its own has ticks to spend, a clip to chain or a finish to raise, while a
    // finished clip still owes its entity's removal, and for the step after one reports events, which clears them.
    internal override bool Steps =>
        (Clip is not null && !IsDriven && (!_playback.IsFinished || _then is not null || _finishOwed || RemovesEntityWhenFinished))
        || _reports.Any;

    private void StepClip(in StepContext context)
    {
        // A paused, driven or clipless step still rolls the reports over.
        _reports.Roll();
        _steppedTick = context.Tick;

        if (Clip is not { } clip || IsDriven)
        {
            return;
        }

        // A finish owes this step its handover or Finished, even a play's held step or a paused one.
        bool advanced = _clock.TryAdvance(context.Tick, Paused, out float ticks);
        bool owed = _finishOwed;
        _finishOwed = false;
        if (!advanced && !owed)
        {
            return;
        }

        int drawn = _playback.FrameIndex;
        bool wasFinished = _playback.IsFinished && !owed;
        if (advanced)
        {
            Advance(clip, ticks, pending: false);
        }

        // Only a new frame is written. Writing re-reads the frame's sockets and boxes.
        if (_playback.FrameIndex != drawn)
        {
            Write(clip.Frames[_playback.FrameIndex]);
        }

        if (_playback.IsFinished && _then is { } then)
        {
            _then = null;
            Clip = then;
            _playback.Restart();
            _clock.DropCarry();
            _reports.Report(then.EventsAt(0), pending: false);
            Write(then.Frames[0]);
        }
        else if (_playback.IsFinished && !wasFinished)
        {
            Finished?.Invoke();
        }

        if (RemovesEntityWhenFinished && _playback.IsFinished && !Paused && Entity is { SceneOrNull: { } scene } entity)
        {
            scene.Remove(entity);
        }
    }

    private void Write(Sprite frame)
    {
        _renderer.Sprite = frame;
        foreach (SpriteRenderer layer in _layers)
        {
            layer.Sprite = frame;
        }
    }

    // Steps the cursor a tick at a time, reporting each frame it enters. Whole passes of a loop are
    // reported once and skipped.
    private void Advance(SpriteClip clip, float ticks, bool pending)
    {
        // A step at a speed of one spends one tick and reads nothing of the clip's length.
        long steps = (long)ticks;
        if (ticks > 1f)
        {
            steps = AnimationClock.Steps(ticks, clip.Duration, clip.Loop, out bool lapped);
            if (lapped)
            {
                for (int frame = 0; frame < clip.Frames.Length; frame++)
                {
                    _reports.Report(clip.EventsAt(frame), pending);
                }
            }
        }

        ReadOnlySpan<int> frameTicks = clip.FrameTicks;
        for (long step = 0; step < steps && !_playback.IsFinished; step++)
        {
            _playback.Step(frameTicks, clip.Loop);

            // A step leaves no ticks spent only on the frame it just entered.
            if (_playback.TicksElapsed == 0)
            {
                _reports.Report(clip.EventsAt(_playback.FrameIndex), pending);
            }
        }
    }

    private bool ReachedThisTick(string name) => _steppedTick == _waits.Tick && _reports.Readable(name);

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Playing", Clip is not null);
        if (Clip is not { } clip)
        {
            return;
        }

        // A clip has no name. Its frames' span of the sheet identifies it.
        TextureRegion first = clip.Frames[0].Region;
        TextureRegion last = clip.Frames[^1].Region;
        panel.Field(
            "Clip",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{clip.Frames.Length} frames, ({first.X}, {first.Y}) to ({last.X}, {last.Y})"));
        panel.Field("Frame", string.Create(CultureInfo.InvariantCulture, $"{FrameIndex} of {clip.Frames.Length}"));
        panel.Field("Tick", Tick);
        panel.Field("Loop", clip.Loop);
        panel.Field("IsFinished", IsFinished);
        panel.Field("Paused", Paused);
        panel.Field("Speed", Speed);
        panel.Field("Driven", IsDriven);
        panel.Command("Restart", () => Play(clip, restart: true));
    }
}
