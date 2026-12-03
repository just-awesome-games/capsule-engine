using Capsule.Audio;
using Capsule.Diagnostics;

namespace Capsule.Runtime.Audio;

// The background thread every streamed voice opens and decodes on, and the pool those streams come
// from. Opening and decoding off both the game thread and the mix thread keeps a frame and a mix block
// from paying for a file's decoder setup or a Vorbis packet. A stream that falls behind starves only
// its own voice, which plays silence.
//
// A retired stream's source is closed by the worker, not by whoever retired it, and nothing is freed
// under a decode in progress. The worker then returns the stream to the pool, and a stream handed out
// again is one no decode still holds. The pool holds no more streams than a run has sounded at once,
// and a replay allocates none of them.
internal sealed class AudioStreamer : IDisposable
{
    // How long an idle worker waits before looking again. A retirement wakes it. A ring holds a third
    // of a second, far beyond this.
    private const int IdleMilliseconds = 5;

    private readonly Lock _gate = new();
    private readonly List<AudioStream> _streams = [];
    private readonly Stack<AudioStream> _pooled = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;

    // The warning for a worker that stopped, written by the worker and logged by the game thread,
    // because a log sink is written only on the simulation thread.
    private string? _fault;
    private volatile bool _stopping;
    private bool _disposed;

    internal AudioStreamer()
    {
        _worker = new Thread(Work)
        {
            IsBackground = true,
            Name = "Capsule audio streaming",
        };

        _worker.Start();
    }

    internal int Pooled
    {
        get
        {
            lock (_gate)
            {
                return _pooled.Count;
            }
        }
    }

    // Hands a play of clip from startSeconds on to a stream, reusing a pooled one. The worker opens the
    // clip's file with open, since a file handle is not poolable, and the stream owns it from there on.
    internal AudioStream Play(Func<AudioClip, IPcmSource> open, in AudioClip clip, bool loop, double startSeconds = 0.0)
    {
        AudioStream? stream = null;
        lock (_gate)
        {
            _pooled.TryPop(out stream);
        }

        stream ??= new AudioStream(this);
        stream.Start(open, clip, loop, startSeconds);

        lock (_gate)
        {
            _streams.Add(stream);
        }

        Wake();

        return stream;
    }

    // On the game thread once no mix will read a stream again. Every stream goes back to the pool.
    internal void RetireAll()
    {
        lock (_gate)
        {
            foreach (AudioStream stream in _streams)
            {
                stream.Retire();
            }
        }
    }

    internal void Wake()
    {
        if (!_disposed)
        {
            _wake.Set();
        }
    }

    // Once a frame, on the game thread. Logs a worker fault and each stream's decode fault once.
    internal void Update()
    {
        if (Interlocked.Exchange(ref _fault, null) is { } fault)
        {
            Log.Warning(fault);
        }

        lock (_gate)
        {
            foreach (AudioStream stream in _streams)
            {
                stream.ReportFault();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _stopping = true;
        _wake.Set();
        _worker.Join();
        _disposed = true;

        // The worker is joined. This thread releases what it left and logs any fault a stream holds.
        foreach (AudioStream stream in _streams)
        {
            stream.ReportFault();
            stream.CloseSource();
        }

        foreach (AudioStream stream in _pooled)
        {
            stream.ReportFault();
        }

        _streams.Clear();
        _pooled.Clear();
        _wake.Dispose();
    }

    private void Work()
    {
        try
        {
            Decode();
        }
        catch (Exception failure)
        {
            // A decode fault silences its own stream inside Fill. Reaching here means the worker is
            // gone and every streamed voice from now on stays silent. This is not the frame's thread.
            // It must not crash, and Update logs the fault on the game thread.
            Volatile.Write(ref _fault, $"audio: the streaming worker stopped and streamed sound falls silent. {failure.Message}");
        }
    }

    private void Decode()
    {
        List<AudioStream> pass = [];

        while (!_stopping)
        {
            pass.Clear();
            lock (_gate)
            {
                pass.AddRange(_streams);
            }

            bool worked = false;
            AudioStream? unopened = null;

            foreach (AudioStream stream in pass)
            {
                if (stream.Returning)
                {
                    // Released before it is pooled. The game thread takes from the pool, and a stream
                    // reaches it holding no source a decode could still read.
                    stream.CloseSource();

                    lock (_gate)
                    {
                        _streams.Remove(stream);
                        _pooled.Push(stream);
                    }

                    worked = true;

                    continue;
                }

                if (stream.Armed)
                {
                    worked |= stream.Fill();
                }
                else
                {
                    unopened ??= stream;
                }
            }

            // One open a pass, after every armed stream has been filled. The streams already sounding
            // then refill between the opens of a burst of plays.
            if (unopened is not null)
            {
                unopened.Arm();
                worked = true;
            }

            if (!worked)
            {
                _wake.WaitOne(IdleMilliseconds);
            }
        }
    }
}
