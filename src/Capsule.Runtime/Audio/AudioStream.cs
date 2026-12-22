using Capsule.Audio;
using Capsule.Diagnostics;

namespace Capsule.Runtime.Audio;

// One streamed voice's decoded frames: a fixed ring of float samples the decode worker fills ahead
// and the mix thread reads. The source and the loop reader over it belong to the worker for the
// length of a play, and the loop region is honoured there. The mixer sees a plain run of frames that
// ends only when the source does. The ring and the loop reader outlive every play, and an ended
// stream is armed in place over the next play's source.
//
// The worker owns the written count and the mixer the read count, and each only reads the other's.
// The end flag is published after the last written count. A mixer that sees the end has every frame.
// The game thread hands a stream its play before the worker or the mixer can see it, and retires it
// only once the mixer has reported the voice ended. The worker opens the play's source and publishes the
// stream armed after its first samples. The mixer reads nothing from it before then.
internal sealed class AudioStream
{
    // Samples, which is 16,384 stereo frames: about a third of a second at 48 kHz. The worker looks
    // again every few milliseconds.
    internal const int Capacity = 1 << 15;

    // What the worker decodes before it publishes a play armed, which covers the mixer's lead before
    // the worker's next pass.
    private const int ArmedSamples = 1 << 13;

    // The least the worker decodes in one pass, which keeps a nearly full ring from costing a call per
    // frame.
    private const int MinimumFill = 1 << 10;

    private const int Mask = Capacity - 1;

    private readonly LoopedPcmReader _reader = new();
    private readonly AudioStreamer _streamer;

    // Owned by the worker for the length of a play.
    private IPcmSource? _source;

    // The play the game thread handed over, which the worker opens once.
    private Func<AudioClip, IPcmSource> _open = null!;
    private AudioClip _clip;
    private bool _loop;
    private double _startSeconds;

    private string _clipName = "";

    private long _written;

    private long _read;

    // Set once the source is spent or has faulted, after the last write.
    private volatile bool _ended;

    private volatile bool _returning;

    private volatile bool _armed;

    // The warning for a decode fault, written by whichever thread faulted and logged by the game
    // thread, because a log sink is written only on the simulation thread.
    private string? _fault;

    // The ring the mixer reads, at ReadPosition and below WrittenSamples, masked by Capacity.
    internal float[] Ring { get; } = new float[Capacity];

    internal int Channels { get; private set; } = 1;

    internal int SampleRate { get; private set; } = 1;

    // Silent and holding no source. The streamer's pool hands one out, Start gives it a play, and the
    // worker arms it.
    internal AudioStream(AudioStreamer streamer) => _streamer = streamer;

    // Whether the game thread has retired this stream and the worker may release its source.
    internal bool Returning => _returning;

    // Whether the source is spent or has faulted. Every frame it yielded is already counted written.
    internal bool Ended => _ended;

    // Whether the worker has opened the play. Channels, SampleRate and the ring are the play's only
    // once this reads true.
    internal bool Armed => _armed;

    // On the mixer. Its own count, read without a barrier.
    internal long ReadPosition => _read;

    // On the mixer. Read after Ended, which makes a seen end cover every sample.
    internal long WrittenSamples => Volatile.Read(ref _written);

    internal void Consume(long position) => Volatile.Write(ref _read, position);

    // Hands this stream, fresh or played before, a play of clip from startSeconds on, which the worker
    // opens with open. Called on the game thread while nothing else holds the stream.
    internal void Start(Func<AudioClip, IPcmSource> open, in AudioClip clip, bool loop, double startSeconds)
    {
        _open = open;
        _clip = clip;
        _loop = loop;
        _startSeconds = startSeconds;
        _clipName = clip.Name;

        // A fault the worker recorded while this stream retired from its last play is heard, not dropped.
        ReportFault();

        _written = 0;
        _read = 0;
        _ended = false;
        _returning = false;
        _armed = false;
    }

    // On the worker. Opens the play's source, seeks it to the start and decodes the first samples, which
    // keeps the mixer from starting on an empty ring. A source that fails to open is a fault the game
    // thread logs, and the voice ends silent.
    internal void Arm()
    {
        try
        {
            IPcmSource source = _open(_clip);
            _source = source;

            // Rounded to the frame the clip time names, like the loop region's bounds.
            _reader.Arm(source, _clip.LoopRegion, _loop, (long)Math.Round(_startSeconds * source.SampleRate));
            Channels = source.Channels;
            SampleRate = source.SampleRate;
            Fill(ArmedSamples);
        }
        catch (Exception failure)
        {
            Volatile.Write(ref _fault, $"audio: opening '{_clipName}' failed and it falls silent. {failure.Message}");
            _ended = true;
        }

        _armed = true;
    }

    // On the game thread, once the mixer has reported this stream's voice ended. The worker closes the
    // source and pools the stream.
    internal void Retire()
    {
        _returning = true;
        _streamer.Wake();
    }

    // Called on the worker once this stream is retiring, and on the streamer's teardown after the
    // worker has been joined. The reader is emptied and not dropped. A stream in the pool holds no
    // decoder, and no opener that would keep its clip's file loaded.
    internal void CloseSource()
    {
        _source?.Dispose();
        _source = null;
        _open = null!;
        _reader.Clear();
    }

    // On the game thread. Logs a recorded fault once.
    internal void ReportFault()
    {
        if (Interlocked.Exchange(ref _fault, null) is { } fault)
        {
            Log.Warning(fault);
        }
    }

    // Decodes up to most samples into the ring's free space, on the worker. Returns whether it did work,
    // letting an idle worker wait instead of spin.
    internal bool Fill(int most = Capacity)
    {
        if (_ended || _returning)
        {
            return false;
        }

        long written = _written;
        int free = Capacity - (int)(written - Volatile.Read(ref _read));
        if (free < Math.Min(MinimumFill, most))
        {
            return false;
        }

        // One contiguous run, whole frames only. The capacity is even, which keeps a stereo frame from
        // straddling the wrap.
        int start = (int)written & Mask;
        int room = Math.Min(Math.Min(free, most), Capacity - start);
        room -= room % Channels;

        int read;
        try
        {
            read = _reader.Read(Ring.AsSpan(start, room));
        }
        catch (Exception failure)
        {
            Volatile.Write(ref _fault, $"audio: streaming '{_clipName}' failed and it falls silent. {failure.Message}");
            _ended = true;

            return false;
        }

        if (read == 0)
        {
            _ended = true;

            return true;
        }

        Volatile.Write(ref _written, written + read);

        return true;
    }
}
