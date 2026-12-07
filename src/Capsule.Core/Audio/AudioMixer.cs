using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Animation;

namespace Capsule.Audio;

/// <summary>
/// The run's sound: buses, their volumes, effects and pause state, and the voices playing on them. Reached
/// as <c>Run.Audio</c> and held for the run.
/// </summary>
/// <remarks>
/// A voice survives a scene transition until something stops it. A call taking a voice that has
/// ended does nothing. The host applies what a step changed after that step, and what it changed
/// before a scene transition ahead of that transition.
/// <para>
/// Voice lifetimes are computed from the clip's duration, the voice's pitch and the step length.
/// Nothing is read back from a device. A headless run reaches the same state as a windowed one.
/// </para>
/// </remarks>
public sealed partial class AudioMixer
{
    /// <summary>How many voices may sound at once before <see cref="Play(in AudioPlayback)"/> steals one.</summary>
    public const int MaxVoices = 64;

    // Float step lengths make a duration that is a whole multiple of the step divide to a hair over its
    // tick count. This relative tolerance keeps such a duration from spilling into one more tick.
    private const double TickTolerance = 1e-6;

    private const long LongestSpanTicks = long.MaxValue / 2;

    // The rates a voice plays at, 10 octaves either side of unit pitch. A pitch beyond them plays at the
    // nearer one, and the voice's clock runs at the rate the host plays.
    internal const float MinPitch = 1f / 1024f;
    internal const float MaxPitch = 1024f;

    // Room for a step that starts every voice. A busier step grows it, and it keeps each increase.
    private readonly List<AudioCommand> _commands = new(MaxVoices);

    // How many of _commands the host has taken this step.
    private int _taken;

    // How many buses a take has handed the host, and how many were registered before this step began.
    // A registration raised between them was cleared untaken.
    private int _busesTaken = 1;

    private int _busesBeforeStep = 1;

    // Index 0 is the master bus. It sits in the table like any other bus, and a voice reaches its bus by
    // index with no name comparison.
    private readonly List<Bus> _buses = [new Bus(AudioBus.Master)];

    private readonly Slot[] _slots = new Slot[MaxVoices];

    private long _tick;

    private double _stepSeconds = 1.0 / StepContext.DefaultStepHertz;

    // Whether the last step's input read unfocused.
    private bool _unfocused;

    // The last listener a settle was handed a view for, and that view's width. Without one, before a
    // scene's first settle or after a non-finite view, a positional voice is silent and centred.
    private Vector2 _listener;

    private float _viewWidth;

    private bool _hasListener;

    /// <summary>
    /// The linear amplitude the whole mix is scaled by while the run's input reads unfocused, in [0, 1].
    /// Defaults to 0, which silences an unfocused game.
    /// </summary>
    /// <remarks>It follows <see cref="Input.InputState.HasWindowFocus"/>.</remarks>
    public float UnfocusedVolume
    {
        get;
        set
        {
            field = Guard.InUnit(value, nameof(value));
            if (_unfocused)
            {
                RaiseBusGain(0);
            }
        }
    }

    // An idle mixer: master at volume 1, no other bus registered, nothing playing.
    internal AudioMixer()
    {
        Span<Slot> slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i].Generation = 1;
        }
    }

    // The commands the last step raised, in the order they were raised. The next mixer call
    // invalidates the span. A command raised outside a step is appended to the last step's list.
    internal ReadOnlySpan<AudioCommand> Commands => CollectionsMarshal.AsSpan(_commands);

    // The step's commands no earlier take returned, which the host applies once each. The next
    // step starts the count over. A step the host never took, such as a scene start that threw, cleared its
    // registrations unheard. They lead the next take, parents first, and the host's bus indices stay these.
    internal ReadOnlySpan<AudioCommand> TakeCommands()
    {
        for (int bus = _busesTaken; bus < _busesBeforeStep; bus++)
        {
            _commands.Insert(
                _taken + bus - _busesTaken,
                new AudioCommand(AudioCommandKind.RegisterBus, Voice.None, Bus: bus, Parent: _buses[bus].Parent));
        }

        _busesTaken = _buses.Count;
        ReadOnlySpan<AudioCommand> taken = CollectionsMarshal.AsSpan(_commands)[_taken..];
        _taken = _commands.Count;

        return taken;
    }

    /// <summary>This bus's own linear amplitude in [0, 1]. An unchanged bus reads 1.</summary>
    public float GetVolume(AudioBus bus)
    {
        int index = Find(bus);

        return index < 0 ? 1f : _buses[index].Volume;
    }

    /// <summary>
    /// Sets this bus's linear amplitude in [0, 1], registering the bus if it is new.
    /// </summary>
    /// <remarks>
    /// The volume scales the bus after its effects, and 0 silences an echo still ringing on it.
    /// <see cref="AudioBus.Master"/> scales every bus. This cancels any ramp
    /// <see cref="FadeVolume(AudioBus, float, float, Ease)"/> started on the bus.
    /// </remarks>
    public void SetVolume(AudioBus bus, float volume)
    {
        Guard.InUnit(volume, nameof(volume));

        int index = Register(bus);
        ref Bus row = ref CollectionsMarshal.AsSpan(_buses)[index];
        row.Volume = volume;
        row.Ramp.Active = false;

        RaiseBusGain(index);
    }

    /// <summary>
    /// Ramps this bus's own linear amplitude from where it is to <paramref name="volume"/> over
    /// <paramref name="seconds"/> on <paramref name="ease"/>, registering the bus if it is new. A
    /// duration of zero sets the volume at once, exactly as <see cref="SetVolume(AudioBus, float)"/> does.
    /// </summary>
    /// <remarks>
    /// A ramp does not move on this call. Its first move lands on the next step.
    /// </remarks>
    public void FadeVolume(AudioBus bus, float volume, float seconds, Ease ease = Ease.Linear)
    {
        Guard.InUnit(volume, nameof(volume));
        Guard.NonNegative(seconds, nameof(seconds));
        Guard.RequireEase(ease, nameof(ease));

        int index = Register(bus);
        ref Bus row = ref CollectionsMarshal.AsSpan(_buses)[index];
        StartRamp(ref row.Ramp, row.Volume, volume, seconds, ease);

        if (!row.Ramp.Active)
        {
            row.Volume = volume;
            RaiseBusGain(index);
        }
    }

    /// <summary>Whether this bus is paused in its own right. An untouched bus is not.</summary>
    public bool IsPaused(AudioBus bus)
    {
        int index = Find(bus);

        return index >= 0 && _buses[index].Paused;
    }

    /// <summary>
    /// Whether a ramp <see cref="FadeVolume(AudioBus, float, float, Ease)"/> started on this bus is still
    /// moving. It reads false from the step the ramp lands on.
    /// </summary>
    /// <remarks>
    /// A fade of zero duration never reads true. A later fade replaces the ramp and its landing step,
    /// and <see cref="SetVolume(AudioBus, float)"/> cancels it.
    /// </remarks>
    public bool IsFading(AudioBus bus)
    {
        int index = Find(bus);

        return index >= 0 && _buses[index].Ramp.Active;
    }

    /// <summary>Pauses this bus, registering it if it is new.</summary>
    /// <remarks>
    /// Every voice on the bus is held where it is, and a fade on it keeps running. Pausing
    /// <see cref="AudioBus.Master"/> pauses every voice.
    /// </remarks>
    public void Pause(AudioBus bus) => SetBusPaused(bus, paused: true);

    /// <summary>
    /// Resumes this bus, registering it if it is new. A voice still held by its own pause, its bus
    /// or a bus above it stays paused.
    /// </summary>
    /// <remarks>Every other voice the bus held continues from where it was held.</remarks>
    public void Resume(AudioBus bus) => SetBusPaused(bus, paused: false);

    /// <summary>Plays <paramref name="clip"/> once on <see cref="AudioBus.Master"/> at full volume and unit pitch.</summary>
    /// <returns>The voice started, or <see cref="Voice.None"/> when every voice is a live loop.</returns>
    public Voice Play(AudioClip clip) => Play(new AudioPlayback(clip));

    /// <summary>Plays <paramref name="clip"/> once on <paramref name="bus"/> at full volume and unit pitch.</summary>
    /// <returns>The voice started, or <see cref="Voice.None"/> when every voice is a live loop.</returns>
    public Voice Play(AudioClip clip, AudioBus bus) => Play(new AudioPlayback(clip) { Bus = bus });

    /// <summary>
    /// Starts one voice. A one-shot ends itself after <c>ceil((DurationSeconds - StartSeconds) /
    /// Pitch / step)</c> steps and a loop plays until it is stopped.
    /// </summary>
    /// <remarks>
    /// A voice played onto a paused bus starts held. With no slot free the oldest live one-shot is
    /// stopped and its slot reused. If every live voice loops, nothing is stolen.
    /// </remarks>
    /// <returns>The voice started, or <see cref="Voice.None"/> when every voice is a live loop.</returns>
    public Voice Play(in AudioPlayback playback) => Play(in playback, null);

    // Starts a voice that follows anchor while its range is positional. The settle reads the anchor each
    // step, and Free drops it.
    internal Voice Play(in AudioPlayback playback, IAudioAnchor? anchor)
    {
        Guard.InUnit(playback.Volume, nameof(playback));
        Guard.Positive(playback.Pitch, nameof(playback));
        Guard.InRange(playback.Pan, -1f, 1f, nameof(playback));
        Guard.Finite(playback.Position, nameof(playback));
        RequireStart(playback.StartSeconds, playback.Clip.DurationSeconds, nameof(playback));
        RequireRegion(playback.Clip, nameof(playback));

        // The bus is checked first. A refused declaration then steals no voice, and a play with no slot free
        // registers nothing.
        int bus = Find(playback.Bus);
        int index = Allocate();
        if (index < 0)
        {
            return Voice.None;
        }

        if (bus < 0)
        {
            bus = Register(playback.Bus);
        }
        double start = StartOf(in playback);

        ref Slot slot = ref _slots[index];
        slot.Clip = playback.Clip;
        slot.Bus = bus;
        slot.Volume = playback.Volume;
        slot.Pitch = Math.Clamp(playback.Pitch, MinPitch, MaxPitch);
        slot.Pan = playback.Pan;
        slot.Range = playback.Range;
        slot.Position = playback.Position;
        slot.Anchor = anchor;
        Spatialize(ref slot);
        slot.Loop = playback.Loop;
        slot.Live = true;
        slot.SelfPaused = false;
        slot.Paused = false;
        slot.StartTick = _tick;
        slot.TimeAtClock = start;
        Arm(ref slot);

        _commands.Add(new AudioCommand(
            AudioCommandKind.Play,
            Voice.Of(index, slot.Generation),
            slot.Clip,
            bus,
            Gain(in slot),
            slot.Pitch,
            PanOf(in slot),
            slot.Loop,
            start));

        if (EffectivelyPaused(in slot))
        {
            Hold(ref slot, index);
        }

        return Voice.Of(index, slot.Generation);
    }

    /// <summary>
    /// Plays <paramref name="to"/> with its own volume forced to 0, ramps it up to
    /// <see cref="AudioPlayback.Volume"/> over <paramref name="seconds"/> on <see cref="Ease.OutSine"/>,
    /// and fades <paramref name="from"/> out over the same span on <see cref="Ease.InSine"/>. A
    /// <paramref name="from"/> that is <see cref="Voice.None"/> or already ended is a plain fade-in.
    /// </summary>
    /// <remarks>The two hold equal power throughout.</remarks>
    /// <returns>The voice <paramref name="to"/> started, or <see cref="Voice.None"/> when the mixer had none to give, leaving <paramref name="from"/> untouched.</returns>
    public Voice CrossFade(Voice from, in AudioPlayback to, float seconds)
    {
        Guard.InUnit(to.Volume, nameof(to));
        Guard.NonNegative(seconds, nameof(seconds));

        Voice started = Play(to with { Volume = 0f });
        if (started.IsNone)
        {
            return Voice.None;
        }

        FadeVolume(started, to.Volume, seconds, Ease.OutSine);

        if (TryResolve(from, out int fromIndex))
        {
            FadeStop(fromIndex, seconds, Ease.InSine);
        }

        return started;
    }

    /// <summary>Ends <paramref name="voice"/> and frees its slot.</summary>
    public void Stop(Voice voice)
    {
        if (TryResolve(voice, out int index))
        {
            End(index);
        }
    }

    /// <summary>
    /// Ramps this voice's own amplitude to 0 on <see cref="Ease.Linear"/> over <paramref name="seconds"/>,
    /// then stops the voice and frees its slot on the landing tick. A
    /// duration of zero stops the voice at once, as <see cref="Stop(Voice)"/> does.
    /// </summary>
    /// <remarks>
    /// <see cref="IsLive(Voice)"/> reads true until the landing tick. <see cref="Stop(Voice)"/> during
    /// the fade stops at once instead.
    /// </remarks>
    public void Stop(Voice voice, float seconds)
    {
        Guard.NonNegative(seconds, nameof(seconds));

        if (TryResolve(voice, out int index))
        {
            FadeStop(index, seconds, Ease.Linear);
        }
    }

    /// <summary>
    /// Holds <paramref name="voice"/> where it is, keeping the ticks it has left. A voice already
    /// paused in its own right is unchanged.
    /// </summary>
    /// <remarks>A fade on the voice keeps running while it is held.</remarks>
    public void Pause(Voice voice) => SetVoicePaused(voice, paused: true);

    /// <summary>Continues <paramref name="voice"/> from where it was held. A voice whose bus is still paused stays held and raises nothing.</summary>
    public void Resume(Voice voice) => SetVoicePaused(voice, paused: false);

    /// <summary>
    /// Sets this voice's own linear amplitude in [0, 1]. This cancels any ramp
    /// <see cref="FadeVolume(Voice, float, float, Ease)"/> or <see cref="Stop(Voice, float)"/> started
    /// on the voice, including a pending fade-stop.
    /// </summary>
    public void SetVolume(Voice voice, float volume)
    {
        Guard.InUnit(volume, nameof(volume));

        if (!TryResolve(voice, out int index))
        {
            return;
        }

        ref Slot slot = ref _slots[index];
        slot.Volume = volume;
        slot.Ramp.Active = false;
        slot.FadeStops = false;
        Raise(AudioCommandKind.SetGain, index, in slot, Gain(in slot));
    }

    /// <summary>
    /// This voice's own linear amplitude in [0, 1], as last set by <see cref="Play(in AudioPlayback)"/> or
    /// <see cref="SetVolume(Voice, float)"/>. A voice that is not live reads 0.
    /// </summary>
    /// <remarks>A voice a ramp is moving reads the ramp's current value.</remarks>
    public float GetVolume(Voice voice) => TryResolve(voice, out int index) ? _slots[index].Volume : 0f;

    /// <summary>
    /// Ramps this voice's own linear amplitude from where it is to <paramref name="volume"/> over
    /// <paramref name="seconds"/> on <paramref name="ease"/>, replacing any ramp already on the voice,
    /// including a pending fade-stop. A voice that resolves to nothing does nothing, and a duration of
    /// zero sets the volume at once, exactly as <see cref="SetVolume(Voice, float)"/> does.
    /// </summary>
    /// <remarks>
    /// A ramp does not move on this call. Its first move lands on the next step.
    /// </remarks>
    public void FadeVolume(Voice voice, float volume, float seconds, Ease ease = Ease.Linear)
    {
        Guard.InUnit(volume, nameof(volume));
        Guard.NonNegative(seconds, nameof(seconds));
        Guard.RequireEase(ease, nameof(ease));

        if (!TryResolve(voice, out int index))
        {
            return;
        }

        ref Slot slot = ref _slots[index];
        slot.FadeStops = false;
        StartRamp(ref slot.Ramp, slot.Volume, volume, seconds, ease);

        if (!slot.Ramp.Active)
        {
            slot.Volume = volume;
            Raise(AudioCommandKind.SetGain, index, in slot, Gain(in slot));
        }
    }

    /// <summary>
    /// Sets this voice's playback rate. The clip
    /// time a one-shot has left carries across, and its end tick is recomputed at the new rate.
    /// </summary>
    /// <remarks>A rate outside [1/1024, 1024] plays at the nearer bound, which <see cref="GetPitch(Voice)"/> then reads.</remarks>
    public void SetPitch(Voice voice, float pitch)
    {
        pitch = Math.Clamp(Guard.Positive(pitch, nameof(pitch)), MinPitch, MaxPitch);

        if (!TryResolve(voice, out int index))
        {
            return;
        }

        ref Slot slot = ref _slots[index];

        // Bank the position at the old rate. Rescaling the rounded tick count would round up twice.
        Rebase(ref slot);
        slot.Pitch = pitch;

        if (!slot.Loop && !slot.Paused)
        {
            Arm(ref slot);
        }

        Raise(AudioCommandKind.SetPitch, index, in slot, pitch: pitch);
    }

    /// <summary>
    /// This voice's playback rate, as last set by <see cref="Play(in AudioPlayback)"/> or
    /// <see cref="SetPitch(Voice, float)"/>. A voice that is not live reads 0.
    /// </summary>
    public float GetPitch(Voice voice) => TryResolve(voice, out int index) ? _slots[index].Pitch : 0f;

    /// <summary>Sets where this voice sits between the speakers, in [-1, 1] from hard left through centred to hard right.</summary>
    public void SetPan(Voice voice, float pan)
    {
        Guard.InRange(pan, -1f, 1f, nameof(pan));

        if (!TryResolve(voice, out int index))
        {
            return;
        }

        ref Slot slot = ref _slots[index];
        slot.Pan = pan;

        if (!IsPositional(in slot))
        {
            Raise(AudioCommandKind.SetPan, index, in slot);
        }
    }

    // Gives this voice a new range, taking effect against the last settled listener. A voice leaving
    // its range returns to its own gain and pan.
    internal void SetRange(Voice voice, AudioRange range)
    {
        if (!TryResolve(voice, out int index))
        {
            return;
        }

        ref Slot slot = ref _slots[index];
        float attenuation = slot.Attenuation;
        float pan = PanOf(in slot);
        slot.Range = range;
        RaiseSpatial(ref slot, index, attenuation, pan);
    }

    // Drops the listener before a scene starts. A positional voice the scene plays before its first
    // settle starts silent, and the settle brings it in.
    internal void ForgetListener() => _hasListener = false;

    // Hears every positional voice from listener after the step's movement and camera have settled.
    // An anchored voice takes its anchor's position first. A view of no width, the camera's before
    // anything has been settled, keeps the last listener. A listener or width that is not finite
    // silences every positional voice. Raises a gain or pan only where one changed.
    internal void Settle(Vector2 listener, float viewWidth)
    {
        if (!float.IsFinite(listener.X) || !float.IsFinite(listener.Y) || !float.IsFinite(viewWidth))
        {
            _hasListener = false;
        }
        else if (viewWidth > 0f)
        {
            _listener = listener;
            _viewWidth = viewWidth;
            _hasListener = true;
        }

        Span<Slot> slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            if (ReclaimIfExpired(ref slots[i]) || !IsPositional(in slots[i]))
            {
                continue;
            }

            ref Slot slot = ref slots[i];
            if (slot.Anchor is { } anchor)
            {
                slot.Position = anchor.Position;
            }

            RaiseSpatial(ref slot, i, slot.Attenuation, PanOf(in slot));
        }
    }

    /// <summary>
    /// The clip time this voice is at on the step being taken, in seconds from the clip's start. A
    /// voice that is not live reads 0.
    /// </summary>
    /// <remarks>
    /// The time advances in whole steps at the voice's pitch, holds while the voice is held, and
    /// wraps within a looping clip's region.
    /// </remarks>
    public double GetTime(Voice voice)
    {
        if (!TryResolve(voice, out int index))
        {
            return 0.0;
        }

        ref Slot slot = ref _slots[index];
        double time = Math.Max(0.0, ClipTimeAt(in slot));

        if (!slot.Loop)
        {
            return Math.Min(time, slot.Clip.DurationSeconds);
        }

        bool region = slot.Clip.LoopRegion.HasRegion;
        double start = region ? slot.Clip.LoopRegion.StartSeconds : 0.0;
        double end = region ? slot.Clip.LoopRegion.EndSeconds : slot.Clip.DurationSeconds;

        if (time < end)
        {
            return time;
        }

        double cycle = end - start;

        return cycle > 0.0 ? start + ((time - end) % cycle) : start;
    }

    /// <summary>
    /// Whether this voice still owns its slot: sounding, or held by its own pause or its bus's. It
    /// reports ownership, not audibility.
    /// </summary>
    /// <remarks><see cref="IsPlaying"/> and <see cref="IsPaused(Voice)"/> partition it.</remarks>
    public bool IsLive(Voice voice) => TryResolve(voice, out _);

    /// <summary>Whether this voice is live and sounding: not held, and either looping or not yet finished.</summary>
    public bool IsPlaying(Voice voice) => TryResolve(voice, out int index) && !_slots[index].Paused;

    /// <summary>Whether this voice is live and held, by its own pause or by its bus's.</summary>
    public bool IsPaused(Voice voice) => TryResolve(voice, out int index) && _slots[index].Paused;

    /// <summary>
    /// Whether this voice is live and a ramp is still moving its own volume. It reads false from the
    /// step the ramp lands on.
    /// </summary>
    /// <remarks>
    /// <see cref="FadeVolume(Voice, float, float, Ease)"/>, <see cref="Stop(Voice, float)"/> and both
    /// halves of <see cref="CrossFade"/> start a ramp, and a fade of zero duration never reads true.
    /// A fade-out reads false on the step its voice ends. <see cref="SetVolume(Voice, float)"/> cancels
    /// the ramp, and a later fade replaces it and its landing step. A bus fade does not count.
    /// </remarks>
    public bool IsFading(Voice voice) => TryResolve(voice, out int index) && _slots[index].Ramp.Active;

    // Clears the previous step's commands and moves the mixer's clock onto this step. A voice started
    // during the step expires against this step's tick and step length. One walk over the buses and
    // slots advances every active ramp and raises the gain or effects each moved one lands on.
    internal void BeginStep(in StepContext context)
    {
        _commands.Clear();
        _taken = 0;
        _busesBeforeStep = _buses.Count;
        _tick = context.Tick;

        if (context.StepSeconds > 0.0 && context.StepSeconds != _stepSeconds)
        {
            ChangeStepLength(context.StepSeconds);
        }

        bool focusMoved = _unfocused == context.Input.HasWindowFocus;
        _unfocused = !context.Input.HasWindowFocus;

        Span<Bus> buses = CollectionsMarshal.AsSpan(_buses);
        for (int i = 0; i < buses.Length; i++)
        {
            if (AdvanceRamp(ref buses[i].Ramp, ref buses[i].Volume, _tick) || (i == 0 && focusMoved))
            {
                RaiseBusGain(i);
            }

            if (AdvanceEffects(ref buses[i].Effects))
            {
                RaiseEffects(i);
            }
        }

        Span<Slot> slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            if (ReclaimIfExpired(ref slots[i]))
            {
                continue;
            }

            ref Slot slot = ref slots[i];
            bool slotMoved = AdvanceRamp(ref slot.Ramp, ref slot.Volume, _tick);
            bool landed = slotMoved && !slot.Ramp.Active;

            if (slot.FadeStops && landed)
            {
                End(i);
                continue;
            }

            if (slotMoved)
            {
                Raise(AudioCommandKind.SetGain, i, in slot, Gain(in slot));
            }
        }
    }

    // A live one-shot was armed against the step length in force when it started. Bank its remaining clip
    // time at the old length and re-arm at the new one. The voice still lasts its clip's duration. A
    // ramp is rebased the same way, to elapsed and remaining wall-clock seconds at the old length and
    // back to ticks at the new one. This preserves the eased fraction it has reached.
    private void ChangeStepLength(double stepSeconds)
    {
        Span<Slot> slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            if (!ReclaimIfExpired(ref slots[i]))
            {
                Rebase(ref slots[i]);
                RebaseRamp(ref slots[i].Ramp, _stepSeconds, stepSeconds);
            }
        }

        Span<Bus> buses = CollectionsMarshal.AsSpan(_buses);
        for (int i = 0; i < buses.Length; i++)
        {
            RebaseRamp(ref buses[i].Ramp, _stepSeconds, stepSeconds);
            RebaseEffects(ref buses[i].Effects, _stepSeconds, stepSeconds);
        }

        _stepSeconds = stepSeconds;

        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Live && !slots[i].Loop && !slots[i].Paused)
            {
                Arm(ref slots[i]);
            }
        }
    }

    // Starts a ramp from its current value to a new one, TicksFor(seconds) ticks from the current tick.
    // A zero-tick ramp leaves Active false. The caller applies the target at once instead.
    private void StartRamp(ref Ramp ramp, float from, float to, float seconds, Ease ease)
    {
        long ticks = TicksFor(seconds);
        ramp.From = from;
        ramp.To = to;
        ramp.StartTick = _tick;
        ramp.EndTick = _tick + ticks;
        ramp.Ease = ease;
        ramp.Active = ticks > 0;
    }

    // Moves an active ramp to this tick, writing the eased value into the field it owns, and clears the
    // ramp on the tick it lands. Returns whether the value changed, which is false for an inactive ramp.
    private static bool AdvanceRamp(ref Ramp ramp, ref float value, long tick)
    {
        if (!ramp.Active)
        {
            return false;
        }

        if (tick >= ramp.EndTick)
        {
            value = ramp.To;
            ramp.Active = false;

            return true;
        }

        float fraction = (float)(tick - ramp.StartTick) / (ramp.EndTick - ramp.StartTick);
        value = ramp.From + ((ramp.To - ramp.From) * Easing.Apply(ramp.Ease, fraction));

        return true;
    }

    // Rebases an active ramp's ticks from the old step length to the new one, at the current tick,
    // preserving the wall-clock seconds elapsed and remaining.
    private void RebaseRamp(ref Ramp ramp, double oldStepSeconds, double newStepSeconds)
    {
        if (!ramp.Active)
        {
            return;
        }

        double elapsed = (_tick - ramp.StartTick) * oldStepSeconds;
        double remaining = (ramp.EndTick - _tick) * oldStepSeconds;

        ramp.EndTick = _tick + TicksAt(remaining, newStepSeconds);
        ramp.StartTick = _tick - TicksAt(elapsed, newStepSeconds);
    }

    // Ramps a voice to 0 over seconds on ease, then stops it on the landing tick. Shared by Stop(Voice,
    // float) and the outgoing half of CrossFade, which differ only in the curve.
    private void FadeStop(int index, float seconds, Ease ease)
    {
        if (TicksFor(seconds) == 0)
        {
            End(index);

            return;
        }

        ref Slot slot = ref _slots[index];
        StartRamp(ref slot.Ramp, slot.Volume, 0f, seconds, ease);
        slot.FadeStops = true;
    }

    private void SetBusPaused(AudioBus bus, bool paused)
    {
        int index = Register(bus);
        CollectionsMarshal.AsSpan(_buses)[index].Paused = paused;

        Span<Slot> slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            if (!ReclaimIfExpired(ref slots[i]))
            {
                SettlePause(ref slots[i], i);
            }
        }
    }

    private void SetVoicePaused(Voice voice, bool paused)
    {
        if (TryResolve(voice, out int index))
        {
            _slots[index].SelfPaused = paused;
            SettlePause(ref _slots[index], index);
        }
    }

    // Holds or releases the voice to match its own pause, its bus's and the master's.
    private void SettlePause(ref Slot slot, int index)
    {
        bool held = EffectivelyPaused(in slot);
        if (held == slot.Paused)
        {
            return;
        }

        if (held)
        {
            Hold(ref slot, index);
        }
        else
        {
            Release(ref slot, index);
        }
    }

    private void Hold(ref Slot slot, int index)
    {
        Rebase(ref slot);
        slot.Paused = true;
        Raise(AudioCommandKind.Pause, index, in slot);
    }

    private void Release(ref Slot slot, int index)
    {
        // Bank the position while the voice is still held, or the held ticks count as played.
        Rebase(ref slot);
        slot.Paused = false;
        Arm(ref slot);
        Raise(AudioCommandKind.Resume, index, in slot);
    }

    // Where the voice is sounded from. A looping voice given a start at or past its loop region's end is
    // folded into the region, because the host repeats the region from a start inside it.
    private static double StartOf(in AudioPlayback playback)
    {
        AudioLoopRegion region = playback.Clip.LoopRegion;

        if (!playback.Loop || !region.HasRegion || playback.StartSeconds < region.EndSeconds)
        {
            return playback.StartSeconds;
        }

        return region.StartSeconds
            + ((playback.StartSeconds - region.StartSeconds) % (region.EndSeconds - region.StartSeconds));
    }

    // Banks the clip position this voice has reached, measured at the rate and step length that produced
    // it. A later change to either applies from this point on.
    private void Rebase(ref Slot slot)
    {
        slot.TimeAtClock = ClipTimeAt(in slot);
        slot.Clock = _tick;
    }

    // Fixes the tick a one-shot stops sounding on from the clip time it has left. This is the mixer's only
    // rounding. Every other path moves fractional time.
    private void Arm(ref Slot slot)
    {
        slot.Clock = _tick;
        slot.EndTick = slot.Loop
            ? long.MaxValue
            : _tick + TicksFor(Math.Max(0.0, slot.Clip.DurationSeconds - ClipTimeAt(in slot)) / slot.Pitch);
    }

    // Clip time this voice has consumed by the current tick, unwrapped: what a looping voice would read if
    // the clip ran forever. A held voice's clock does not run.
    private double ClipTimeAt(in Slot slot)
    {
        if (slot.Paused)
        {
            return slot.TimeAtClock;
        }

        return slot.TimeAtClock + ((_tick - slot.Clock) * _stepSeconds * slot.Pitch);
    }

    // Raises a command on a live voice. Play builds its own command because it alone carries the clip.
    private void Raise(AudioCommandKind kind, int index, in Slot slot, float gain = 0f, float pitch = 0f) =>
        _commands.Add(new AudioCommand(
            kind,
            Voice.Of(index, slot.Generation),
            Gain: gain,
            Pitch: pitch,
            Pan: kind == AudioCommandKind.SetPan ? PanOf(in slot) : 0f));

    // Whether this slot holds nothing addressable, freeing it if it holds a one-shot that has run out. An
    // expired slot keeps Live until something reaches it. Walks over the table ask this instead of Live.
    // An expired voice left in place would respond to a bus-wide change.
    private bool ReclaimIfExpired(ref Slot slot)
    {
        if (!slot.Live)
        {
            return true;
        }

        if (!Expired(in slot))
        {
            return false;
        }

        Free(ref slot);

        return true;
    }

    // The first free or expired slot. Failing that, the oldest live one-shot, stopped to make room.
    private int Allocate()
    {
        Span<Slot> slots = _slots;

        for (int i = 0; i < slots.Length; i++)
        {
            if (ReclaimIfExpired(ref slots[i]))
            {
                return i;
            }
        }

        int oldest = -1;
        for (int i = 0; i < slots.Length; i++)
        {
            if (!slots[i].Loop && (oldest < 0 || slots[i].StartTick < slots[oldest].StartTick))
            {
                oldest = i;
            }
        }

        if (oldest < 0)
        {
            return -1;
        }

        End(oldest);

        return oldest;
    }

    // Tells the host the voice in this slot has ended, and frees the slot.
    private void End(int index)
    {
        Raise(AudioCommandKind.Stop, index, in _slots[index]);
        Free(ref _slots[index]);
    }

    // Advancing the generation makes existing handles to this slot stale. The wrap collides only with a
    // handle held across 16 million reuses of the same slot.
    private static void Free(ref Slot slot)
    {
        slot.Live = false;
        slot.Clip = default;
        slot.Anchor = null;
        slot.Ramp.Active = false;
        slot.FadeStops = false;
        slot.Generation = SlotHandle.NextGeneration(slot.Generation);
    }

    private bool TryResolve(Voice voice, out int index)
    {
        index = voice.Slot;
        if (voice.IsNone || index >= _slots.Length)
        {
            return false;
        }

        ref Slot slot = ref _slots[index];

        return slot.Live && slot.Generation == voice.Generation && !Expired(in slot);
    }

    private bool Expired(in Slot slot) => !slot.Loop && !slot.Paused && slot.EndTick <= _tick;

    private bool EffectivelyPaused(in Slot slot)
    {
        if (slot.SelfPaused)
        {
            return true;
        }

        // A parent is registered before its child. The walk up only falls in index and ends at the master.
        for (int bus = slot.Bus; ; bus = _buses[bus].Parent)
        {
            if (_buses[bus].Paused)
            {
                return true;
            }

            if (bus == 0)
            {
                return false;
            }
        }
    }

    // A voice's own share of its gain. Its bus's volume and the master's apply on the bus, after effects.
    private static float Gain(in Slot slot) => slot.Volume * slot.Attenuation;

    private static bool IsPositional(in Slot slot) => slot.Range.MaxDistance > 0f;

    private static float PanOf(in Slot slot) => IsPositional(in slot) ? slot.SpatialPan : slot.Pan;

    // Recomputes the voice's distance gain and pan, and raises each that differs from the attenuation
    // and effective pan the host was last told, which the caller read before anything changed.
    private void RaiseSpatial(ref Slot slot, int index, float toldAttenuation, float toldPan)
    {
        Spatialize(ref slot);

        if (slot.Attenuation != toldAttenuation)
        {
            Raise(AudioCommandKind.SetGain, index, in slot, Gain(in slot));
        }

        if (PanOf(in slot) != toldPan)
        {
            Raise(AudioCommandKind.SetPan, index, in slot);
        }
    }

    // Sets the voice's distance gain and pan from its position and the last listener. A non-positional
    // voice keeps full gain. No listener, or a position that is not finite, reads as out of range, which
    // keeps NaN out of every command.
    private void Spatialize(ref Slot slot)
    {
        slot.Attenuation = 1f;
        slot.SpatialPan = 0f;

        if (!IsPositional(in slot))
        {
            return;
        }

        if (!_hasListener)
        {
            slot.Attenuation = 0f;

            return;
        }

        float dx = slot.Position.X - _listener.X;
        float dy = slot.Position.Y - _listener.Y;
        float distance = MathF.Sqrt((dx * dx) + (dy * dy));
        float maxDistance = slot.Range.MaxDistance;

        // False for NaN, and for an infinite distance or one past the range.
        if (!(distance < maxDistance))
        {
            slot.Attenuation = 0f;

            return;
        }

        slot.Attenuation = Math.Clamp(1f - Easing.Apply(slot.Range.Falloff, distance / maxDistance), 0f, 1f);
        slot.SpatialPan = Math.Clamp(dx / _viewWidth, -1f, 1f);
    }

    // Raises the gain of the bus at this index: its volume, and for master the unfocused volume too.
    private void RaiseBusGain(int index)
    {
        float gain = index == 0 ? (_unfocused ? UnfocusedVolume : 1f) * _buses[0].Volume : _buses[index].Volume;
        _commands.Add(new AudioCommand(AudioCommandKind.SetBusGain, Voice.None, Bus: index, Gain: gain));
    }

    // Throws as Play would for a declaration that conflicts, without changing anything.
    internal void RequireBus(AudioBus bus) => Find(bus);

    // The row of a bus already met, or -1. A declaration that conflicts with a row or repeats a name in its own
    // chain throws, and nothing is registered.
    private int Find(AudioBus? bus) => Resolve(bus, register: false);

    // The row of bus, registered with the parents above it if new. The whole chain passes Find first. A refused
    // declaration adds no row.
    private int Register(AudioBus? bus)
    {
        int index = Find(bus);

        return index >= 0 ? index : Resolve(bus, register: true);
    }

    // The row of bus, registering it and the parents above it when asked, or -1 for one unmet. A null bus is the
    // master, as a default AudioPlayback's is.
    private int Resolve(AudioBus? bus, bool register)
    {
        if (bus?.Parent is null)
        {
            return 0;
        }

        // The instance a row was registered from had its chain checked then.
        int index = RowNamed(bus.Name);
        if (index > 0 && ReferenceEquals(_buses[index].Value, bus))
        {
            return index;
        }

        if (!register)
        {
            RequireDistinctNames(bus);
        }

        int parent = Resolve(bus.Parent, register);

        // The parent's chain may have just taken this name.
        index = RowNamed(bus.Name);
        if (index > 0 && _buses[index].Parent != parent)
        {
            throw new InvalidOperationException(
                $"Two buses named '{bus.Name}' add into different parents. Declare each bus once, under one parent.");
        }

        if (index > 0 || !register)
        {
            return index;
        }

        // A parent is registered before its child. Its index is always below its children's.
        _buses.Add(new Bus(bus) { Parent = parent });
        _commands.Add(new AudioCommand(AudioCommandKind.RegisterBus, Voice.None, Bus: _buses.Count - 1, Parent: parent));

        return _buses.Count - 1;
    }

    private static void RequireDistinctNames(AudioBus bus)
    {
        for (AudioBus? above = bus.Parent; above?.Parent is not null; above = above.Parent)
        {
            if (string.Equals(above.Name, bus.Name, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Bus '{bus.Name}' is declared under a bus of the same name. Give each bus in a chain its own name.");
            }
        }
    }

    private int RowNamed(string name)
    {
        for (int i = 1; i < _buses.Count; i++)
        {
            if (string.Equals(_buses[i].Value.Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private long TicksFor(double seconds) => TicksAt(seconds, _stepSeconds);

    private static long TicksAt(double seconds, double stepSeconds)
    {
        if (!(seconds > 0.0))
        {
            return 0;
        }

        double exact = seconds / stepSeconds;

        // A span this long outlasts any run. The cap keeps the current tick plus it inside a long.
        return exact >= LongestSpanTicks ? LongestSpanTicks : (long)Math.Ceiling(exact - (exact * TickTolerance));
    }

    // Zero is legal for any clip. A clip of no duration plays from its start and ends immediately.
    private static void RequireStart(double startSeconds, double durationSeconds, string parameterName)
    {
        if (!(startSeconds >= 0.0) || double.IsInfinity(startSeconds) || (startSeconds > 0.0 && startSeconds >= durationSeconds))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                startSeconds,
                "Expected a clip time at or after zero and before the clip's duration.");
        }
    }

    // Checked even for a playback that does not loop. A bad region is refused at the clip's first play.
    // HasRegion reads a malformed region as no region. The shape is tested directly here.
    private static void RequireRegion(in AudioClip clip, string parameterName)
    {
        AudioLoopRegion region = clip.LoopRegion;

        if (region == AudioLoopRegion.None)
        {
            return;
        }

        if (!(region.StartSeconds >= 0.0)
            || !(region.EndSeconds > region.StartSeconds)
            || !(region.EndSeconds <= clip.DurationSeconds))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                region,
                "Expected a loop region at or after zero, ending after its start and no later than the clip.");
        }
    }

    private struct Bus(AudioBus value)
    {
        internal AudioBus Value = value;

        // The index of the bus this one adds into, 0 for the master. The master's own is 0 too.
        internal int Parent;

        internal float Volume = 1f;

        internal bool Paused;

        internal Ramp Ramp;

        internal EffectState Effects = new();
    }

    private struct Slot
    {
        internal AudioClip Clip;

        // Index into the bus table. Index 0 is master.
        internal int Bus;

        internal float Volume;

        internal float Pitch;

        // The voice's own pan, which a positional voice ignores for SpatialPan.
        internal float Pan;

        internal AudioRange Range;

        // Where a positional voice sounds from, refreshed from Anchor at each settle when it has one.
        internal Vector2 Position;

        internal IAudioAnchor? Anchor;

        // The distance gain and pan the last spatialize settled. 1 and 0 for a voice that is not positional.
        internal float Attenuation;

        internal float SpatialPan;

        internal bool Loop;

        internal bool Live;

        // Paused in its own right, not by its bus.
        internal bool SelfPaused;

        // Held, by either cause: the state the host has been told.
        internal bool Paused;

        internal int Generation;

        internal long StartTick;

        // The tick this one-shot stops sounding on. Meaningless while held or looping.
        internal long EndTick;

        // The tick TimeAtClock was last measured at.
        internal long Clock;

        // Unwrapped clip time reached at Clock, kept unrounded so pitch changes neither add nor lose
        // playback time.
        internal double TimeAtClock;

        internal Ramp Ramp;

        // Whether the active ramp is a fade to 0 that stops and frees this slot on its landing tick.
        internal bool FadeStops;
    }

    // A linear-time ramp on one float field, stepped by BeginStep. From and To are the values at
    // StartTick and EndTick. Between them the field holds From plus the eased fraction of their span.
    private struct Ramp
    {
        internal float From;

        internal float To;

        internal long StartTick;

        internal long EndTick;

        internal Ease Ease;

        internal bool Active;
    }
}
