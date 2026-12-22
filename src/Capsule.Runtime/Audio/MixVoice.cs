using Capsule.Audio;

namespace Capsule.Runtime.Audio;

// One voice inside the mixer: its source, its cursor, the four-frame window the spline reads, its
// per-channel gains and the fade that starts, stops, pauses and resumes it without a click. Only the
// mix thread touches it.
//
// The cursor is 32.32 fixed point. Between output frames its integer part is 0 and its fraction is how
// far the output has moved from the window's second frame toward its third. Adding the step and
// shifting the window by the integer part reproduces exactly what one long-running cursor would, with
// no drift and nothing to overflow.
//
// Source frames are fetched in order into the window. A resident loop's fetch position jumps from the
// region's end back to its start, and a stream's worker has already joined its loop. Either way the
// window always holds the frames the voice actually plays, which keeps the taps around a loop seam
// continuous. A frame before sample 0, or past the end of a one-shot or of a spent stream, reads 0.
internal sealed class MixVoice
{
    private const long One = 1L << 32;
    private const long FractionMask = One - 1;
    private const float FractionScale = 1f / One;

    private const float QuarterPi = MathF.PI / 4f;
    private const float Sqrt2 = 1.41421356f;

    // The fetch position for a voice that never wraps.
    private const long NoLoop = long.MaxValue;

    // Frames a voice needs to have fetched past its source's end before all four taps read 0.
    private const int Window = 4;

    // The source's samples, interleaved: a resident clip's 16-bit or float samples, or a stream's ring.
    private short[]? _pcm16;
    private float[]? _float;
    private AudioStream? _stream;
    private int _channels;

    // Whether one channel plays as the identical stereo pair its source held, which pans as stereo.
    private bool _dualMono;
    private int _rate;
    private long _frames;

    // The next source frame a resident voice fetches, and the region its fetch position repeats.
    private long _read;
    private long _loopStart;
    private long _loopEnd;

    // Frames fetched past the end. The voice has ended once a whole window has been.
    private int _pastEnd;

    private long _cursor;
    private long _step;

    // The window: frames at the cursor's integer position minus 1, 0, +1 and +2, left then right. A
    // mono voice reads only the left.
    private float _l0;
    private float _l1;
    private float _l2;
    private float _l3;
    private float _r0;
    private float _r1;
    private float _r2;
    private float _r3;

    private float _gain;
    private float _pan;

    // The per-channel gain the last block ended on, which the next block ramps from.
    private float _left;
    private float _right;

    // Out of VoiceMixer.FadeFrames. Full while sounding, 0 while held, and between the two in a fade.
    private int _envelope;

    // How much of the source, as _cursor counts it, pauses have played past where the game held the voice while
    // they faded out. A resume waits it out in silence, and the voice is back where the game says it is.
    private long _ahead;
    private State _state;

    // Whether the window holds the voice's first frames, which happens on its first block.
    private bool _primed;

    // A stream's position for the block being mixed: what the mixer has read, what the worker had
    // written when the block began, and whether the worker had finished by then.
    private long _streamRead;
    private long _streamWritten;
    private bool _streamEnded;

    // Whether the voice has taken its stream's format, which the worker publishes as it arms the play.
    private bool _streamArmed;

    // The pitch last set, which a stream's rate scales once the worker has opened it.
    private float _pitch;

    private enum State : byte
    {
        Sounding,
        FadingIn,

        // A pause's fade, which ends held.
        FadingToHold,

        // A stop's fade, which ends the voice.
        FadingToEnd,

        // Paused and silent. A held voice neither sounds nor advances.
        Held,
    }

    internal bool Live { get; private set; }

    internal Voice Voice { get; private set; }

    internal int Bus { get; private set; }

    // Whether the voice repeats. A loop has no end of its own to play out to.
    internal bool Loops { get; private set; }

    internal bool Held => _state == State.Held;

    // Whether the game itself paused this voice. The host's suspension is layered over it.
    internal bool GamePaused { get; set; }

    // Whether the last block found a stream's ring empty before its end.
    internal bool Starved { get; private set; }

    internal AudioStream? Stream => _stream;

    internal bool Pausing => _state == State.FadingToHold;

    // Whether ending the voice now would cut off sound that was heard, which a fade avoids.
    internal bool Audible
    {
        get
        {
            TargetGains(out float left, out float right);

            return Live && _primed && !Held && _envelope > 0 && (_left != 0f || _right != 0f || left != 0f || right != 0f);
        }
    }

    private bool FadingOut => _state is State.FadingToHold or State.FadingToEnd;

    // A voice played while the host is suspended starts held.
    internal void Start(in MixCommand posted, bool held)
    {
        AudioCommand play = posted.Command;
        Live = true;
        GamePaused = false;
        Voice = play.Voice;
        Bus = play.Bus;
        Loops = play.Loop;
        _primed = false;
        _pastEnd = 0;
        _cursor = 0;
        _ahead = 0;

        // An authored attack stays sharp. Only a start mid-clip, which cuts into a waveform, fades in.
        bool fadesIn = play.StartSeconds > 0.0;

        if (posted.Stream is { } stream)
        {
            // Its channels and rate arrive with its first samples, which may already be here.
            _stream = stream;
            _float = stream.Ring;
            _dualMono = false;
            _streamArmed = false;
        }
        else
        {
            PcmAudio samples = posted.Samples!;
            _pcm16 = samples.Pcm16;
            _float = samples.Float;
            _channels = samples.Channels;
            _dualMono = samples.DualMono;
            _rate = samples.SampleRate;
            _frames = samples.Frames;

            long start = (long)Math.Round(play.StartSeconds * _rate);
            fadesIn = start > 0;
            _loopEnd = NoLoop;
            if (play.Loop)
            {
                AudioLoopRegion region = play.Clip.LoopRegion;
                (long from, long to) = region.HasRegion ? region.FramesAt(_rate) : (0, _frames);
                _loopEnd = Math.Clamp(to, 1, Math.Max(1, _frames));
                _loopStart = Math.Clamp(from, 0, _loopEnd - 1);
                if (start >= _loopEnd)
                {
                    start = _loopStart + ((start - _loopEnd) % (_loopEnd - _loopStart));
                }
            }

            // The window opens on the frame before the start, which a start at 0 reads as silence.
            _read = start - 1;
        }

        SetPitch(play.Pitch);
        _gain = play.Gain;
        _pan = play.Pan;
        TargetGains(out _left, out _right);

        // A change the same block brings then ramps from the play's own gain and pan.
        if (posted.Stream is { Armed: true, WrittenSamples: > 0 } armed)
        {
            TakeFormat(armed);
        }

        _state = held ? State.Held : fadesIn ? State.FadingIn : State.Sounding;
        _envelope = _state == State.Sounding ? VoiceMixer.FadeFrames : 0;
    }

    internal void SetGain(float gain) => _gain = gain;

    internal void SetPan(float pan) => _pan = pan;

    internal void SetPitch(float pitch)
    {
        _pitch = pitch;
        // The mixer's own clamp as well. No pitch stalls or races the mix.
        double rate = Math.Clamp(double.IsNaN(pitch) ? 1.0 : pitch, AudioMixer.MinPitch, AudioMixer.MaxPitch);
        _step = (long)Math.Round(rate * _rate / VoiceMixer.SampleRate * One);
    }

    // Fades the voice out and holds it. A voice that has rendered nothing yet, or is silent, holds at
    // once. Fading it would sound a fresh voice's first frames, and passing a silent block would spend
    // time the game holds. A resume fades it in from 0.
    internal void Pause()
    {
        if (!Audible)
        {
            _state = State.Held;
            _envelope = 0;

            return;
        }

        _state = State.FadingToHold;
    }

    // Fades a held voice in, or turns back a pause still fading out.
    internal void Resume()
    {
        if (_state is State.Held or State.FadingToHold)
        {
            _state = State.FadingIn;
        }
    }

    // Fades the voice out to its end. The caller checked Audible.
    internal void Stop() => _state = State.FadingToEnd;

    // Lets go of the source. The voice is free for the next play.
    internal void Clear()
    {
        Live = false;
        _pcm16 = null;
        _float = null;
        _stream = null;
    }

    // Adds the next frames of this voice into bus, interleaved stereo. Returns whether the voice ended
    // in them, by running out or by a stop's fade reaching 0. Gain and pan changes since the last
    // block ramp linearly across this one. A silent block adds nothing and only keeps the voice's time.
    internal bool Render(Span<float> bus, int frames, bool silent)
    {
        Starved = false;

        // A stream the worker has not opened yet holds the voice where it starts, and no time passes. One
        // whose file failed to open, or held nothing, ends the voice held or not.
        if (_stream is { } pending && !_streamArmed)
        {
            if (!pending.Armed)
            {
                return false;
            }

            if (pending.Ended && pending.WrittenSamples == 0)
            {
                return true;
            }

            TakeFormat(pending);
        }

        if (Held)
        {
            return false;
        }

        if (_ahead > 0 && _envelope == 0)
        {
            int waited = (int)Math.Min((_ahead + _step - 1) / _step, frames);
            _ahead = Math.Max(0, _ahead - (waited * _step));
            frames -= waited;
            bus = bus[(waited * VoiceMixer.Channels)..];
            if (frames == 0)
            {
                return false;
            }
        }

        if (_stream is { } stream)
        {
            // The end is read before the count. A seen end then covers every sample.
            _streamEnded = stream.Ended;
            _streamWritten = stream.WrittenSamples;
        }

        int fading = _state == State.FadingToHold ? _envelope : 0;
        bool ended = Mix(bus, frames, silent);
        if (fading > 0)
        {
            _ahead += (fading - _envelope) * _step;
        }

        if (_stream is { } read)
        {
            read.Consume(_streamRead);

            // An end the worker published mid-block, with nothing written after the block began, is the
            // stream running out, not an underrun.
            Starved &= !(read.Ended && read.WrittenSamples == _streamWritten);
        }

        return ended;
    }

    // The 4-point Catmull-Rom spline through p1 and p2 at t in [0, 1).
    private static float Spline(float p0, float p1, float p2, float p3, float t) =>
        p1 + (0.5f * t * (p2 - p0 + (t * ((2f * p0) - (5f * p1) + (4f * p2) - p3 + (t * ((3f * (p1 - p2)) + p3 - p0))))));

    private bool Mix(Span<float> bus, int frames, bool silent)
    {
        if (!_primed)
        {
            Prime();
        }

        float left = _left;
        float right = _right;
        TargetGains(out float targetLeft, out float targetRight);
        _left = targetLeft;
        _right = targetRight;

        // Not mixed, but the cursor and any fade still run. The voice resumes where its time says.
        if (silent || (left == 0f && right == 0f && targetLeft == 0f && targetRight == 0f))
        {
            return AdvanceSilently(frames);
        }

        float leftSlope = (targetLeft - left) / frames;
        float rightSlope = (targetRight - right) / frames;

        // At unit pitch on a whole frame, with no fade, each output frame is the window's second frame
        // at full envelope and the window moves one frame.
        if (_step == One && _cursor == 0 && _state == State.Sounding)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                int at = VoiceMixer.Channels * frame;
                bus[at] += _l1 * (left + (leftSlope * frame));
                bus[at + 1] += _r1 * (right + (rightSlope * frame));
                Shift(1);
                if (_pastEnd >= Window)
                {
                    return true;
                }
            }

            return false;
        }

        bool stereo = _channels != 1;
        for (int frame = 0; frame < frames; frame++)
        {
            float envelope = _state == State.Sounding ? 1f : StepEnvelope();

            float sampleLeft;
            float sampleRight;
            if ((_cursor & FractionMask) == 0)
            {
                // On a source frame exactly. A mono frame holds its sample on both sides.
                sampleLeft = _l1;
                sampleRight = _r1;
            }
            else
            {
                float t = (_cursor & FractionMask) * FractionScale;
                sampleLeft = Spline(_l0, _l1, _l2, _l3, t);
                sampleRight = stereo ? Spline(_r0, _r1, _r2, _r3, t) : sampleLeft;
            }

            int at = VoiceMixer.Channels * frame;
            bus[at] += sampleLeft * ((left + (leftSlope * frame)) * envelope);
            bus[at + 1] += sampleRight * ((right + (rightSlope * frame)) * envelope);

            _cursor += _step;
            Shift(_cursor >> 32);
            _cursor &= FractionMask;

            if (_pastEnd >= Window)
            {
                return true;
            }

            if (_envelope == 0 && FadingOut)
            {
                return FinishFadeOut();
            }
        }

        return false;
    }

    // A silent block: the cursor moves as far as the frames would have moved it, in one shift, and a
    // fade runs on unheard. A fade out plays no frame past its last.
    private bool AdvanceSilently(int frames)
    {
        if (FadingOut)
        {
            frames = Math.Min(frames, _envelope);
        }

        long cursor = _cursor + (_step * frames);
        Shift(cursor >> 32);
        _cursor = cursor & FractionMask;

        if (FadingOut)
        {
            _envelope -= frames;
            if (_envelope == 0)
            {
                return _pastEnd >= Window || FinishFadeOut();
            }
        }
        else if (_state == State.FadingIn)
        {
            _envelope = Math.Min(VoiceMixer.FadeFrames, _envelope + frames);
            if (_envelope == VoiceMixer.FadeFrames)
            {
                _state = State.Sounding;
            }
        }

        return _pastEnd >= Window;
    }

    // A fade out has reached 0. Returns whether that ended the voice, as a stop's does. A pause's
    // holds it instead.
    private bool FinishFadeOut()
    {
        if (_state == State.FadingToEnd)
        {
            return true;
        }

        _state = State.Held;

        return false;
    }

    // This frame's envelope. A fade out's last frame is exactly 0, and a fade in's first.
    private float StepEnvelope()
    {
        if (FadingOut)
        {
            _envelope--;

            return (float)_envelope / VoiceMixer.FadeFrames;
        }

        float envelope = (float)_envelope / VoiceMixer.FadeFrames;
        if (++_envelope == VoiceMixer.FadeFrames)
        {
            _state = State.Sounding;
        }

        return envelope;
    }

    private void Prime()
    {
        _primed = true;
        if (_stream is null)
        {
            Shift(Window);

            return;
        }

        // A stream's ring starts on its first frame. The frame before it reads 0.
        (_l3, _r3) = (0f, 0f);
        Shift(Window - 1);
    }

    // Moves the window frames ahead. The frames a move past a whole window drops are skipped unread.
    private void Shift(long frames)
    {
        if (frames > Window)
        {
            if (_stream is null)
            {
                SkipResident(frames - Window);
            }
            else
            {
                SkipStream(frames - Window);
            }

            frames = Window;
        }

        for (; frames > 0; frames--)
        {
            (_l0, _l1, _l2) = (_l1, _l2, _l3);
            (_r0, _r1, _r2) = (_r1, _r2, _r3);

            // A frame NextResident or NextStream finds none for reads 0, and a mono frame reads its one
            // sample on both sides.
            long at = _stream is null ? NextResident() : NextStream();
            _l3 = at < 0 ? 0f : Sample(at);
            _r3 = at < 0 || _channels == 1 ? _l3 : Sample(at + 1);
        }
    }

    private float Sample(long at) => _pcm16 is { } pcm16 ? pcm16[at] * PcmAudio.Pcm16Scale : _float![at];

    // The per-channel gains the voice's gain and pan ask for. A mono voice pans at equal power, and its
    // centre is cos(pi/4) on each side. A stereo voice balances, keeping the near side at full and
    // turning the far side down, and its centre is exact unity on each side. A dual-mono voice balances as
    // the stereo it was authored as, and mixes bit for bit as that stereo would.
    private void TargetGains(out float left, out float right)
    {
        float pan = Math.Clamp(_pan, -1f, 1f);
        float angle = (pan + 1f) * QuarterPi;
        float cosine = DeterministicMath.Cos(angle);
        float sine = DeterministicMath.Sin(angle);

        if (_channels == 1 && !_dualMono)
        {
            (left, right) = (Math.Max(0f, cosine), Math.Max(0f, sine));
        }
        else
        {
            // Clamped at 0 as well. The cosine at a hard right pan lands a hair below it.
            left = pan > 0f ? Math.Clamp(Sqrt2 * cosine, 0f, 1f) : 1f;
            right = pan < 0f ? Math.Clamp(Sqrt2 * sine, 0f, 1f) : 1f;
        }

        left *= _gain;
        right *= _gain;
    }

    // The next resident frame's first sample, after its loop's jump, or -1 past the end and before the
    // start.
    private long NextResident()
    {
        long frame = _read == _loopEnd ? _loopStart : _read;
        _read = frame + 1;
        if ((ulong)frame < (ulong)_frames)
        {
            return frame * _channels;
        }

        if (frame >= _frames)
        {
            PassEnd(1);
        }

        return -1;
    }

    private void SkipResident(long frames)
    {
        long read = _read + frames;
        if (_loopEnd != NoLoop)
        {
            if (read > _loopEnd)
            {
                read = _loopStart + ((read - _loopEnd) % (_loopEnd - _loopStart));
            }
        }
        else
        {
            PassEnd(Math.Max(0, read - Math.Max(_read, _frames)));
        }

        _read = read;
    }

    // Takes an armed stream's format and starts reading it. The pan law and the step follow from it.
    private void TakeFormat(AudioStream stream)
    {
        _streamArmed = true;
        _channels = stream.Channels;
        _rate = stream.SampleRate;
        _streamRead = stream.ReadPosition;
        SetPitch(_pitch);
        TargetGains(out _left, out _right);
    }

    private void SkipStream(long frames)
    {
        long available = (_streamWritten - _streamRead) / _channels;
        long taken = Math.Min(frames, available);
        _streamRead += taken * _channels;

        if (taken < frames)
        {
            RunDry(frames - taken);
        }
    }

    // The next streamed frame's first sample in the ring, or -1 when the ring is empty.
    private long NextStream()
    {
        if (_streamRead < _streamWritten)
        {
            int at = (int)_streamRead & (AudioStream.Capacity - 1);
            _streamRead += _channels;

            return at;
        }

        RunDry(1);

        return -1;
    }

    // Counts frames fetched at or past the source's end toward the voice's end.
    private void PassEnd(long frames) => _pastEnd = (int)Math.Min(Window, _pastEnd + frames);

    // Frames a stream's ring lacked count toward the voice's end once the stream has ended, and are an
    // underrun before then.
    private void RunDry(long frames)
    {
        if (_streamEnded)
        {
            PassEnd(frames);
        }
        else
        {
            Starved = true;
        }
    }
}
