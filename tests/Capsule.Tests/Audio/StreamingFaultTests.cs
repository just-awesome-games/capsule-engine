using System.Collections.Concurrent;
using Capsule.Audio;
using Capsule.Diagnostics;
using Capsule.Runtime.Audio;

namespace Capsule.Tests.Audio;

// A log sink is written on the simulation thread only. A fault on the streaming worker is
// recorded there and logged by the game thread's next call into the streamer or the stream.
[Collection(LogSinkCollection.Name)]
public sealed class StreamingFaultTests : IDisposable
{
    private const int Rate = 8000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly ThreadSink _sink = new();

    public StreamingFaultTests() => Log.UseSink(_sink);

    public void Dispose() => Log.UseSink(null);

    [Fact]
    public void AStreamThatFaultsOnTheWorker_IsLoggedOnTheGameThread()
    {
        using AudioStreamer streamer = new();
        AudioClip clip = new("hum", ".ogg", 1.0, default);

        // The worker's first read arms the stream, and its next read throws.
        AudioStream stream = streamer.Play(_ => new FaultingSource(readsBeforeFault: 1), clip, loop: true);

        Assert.True(SpinWait.SpinUntil(() => stream.Ended, Patience), "the stream did not fault in time");
        Assert.Empty(_sink.Lines);

        streamer.Update();
        streamer.Update();

        (int thread, string message) = Assert.Single(_sink.Lines);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Contains("'hum'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AStoppedWorker_IsLoggedOnTheGameThread()
    {
        using AudioStreamer streamer = new();
        AudioClip clip = new("hum", ".ogg", 1.0, default);

        // Closing the source happens outside Fill's containment, which stops the worker.
        AudioStream stream = streamer.Play(_ => new FaultingSource(readsBeforeFault: int.MaxValue, failOnDispose: true), clip, loop: true);
        Assert.True(SpinWait.SpinUntil(() => stream.Armed, Patience), "the worker did not open the stream in time");
        stream.Retire();

        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    streamer.Update();

                    return _sink.Lines.Count > 0;
                },
                Patience),
            "the worker fault was not logged in time");

        (int thread, string message) = Assert.Single(_sink.Lines);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Contains("streaming worker stopped", message, StringComparison.Ordinal);
    }

    // The worker's decode fails after the stream was retired. The pooled stream's next play hears it.
    [Fact]
    public void AFaultWhileAStreamRetires_IsLoggedOnTheGameThreadWhenItPlaysAgain()
    {
        using AudioStreamer streamer = new();
        AudioClip clip = Retire(streamer);

        streamer.Play(_ => new FaultingSource(readsBeforeFault: int.MaxValue), clip, loop: true).Retire();

        (int thread, string message) = Assert.Single(_sink.Lines);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Contains("'hum'", message, StringComparison.Ordinal);
    }

    // The same fault on a stream that never plays again is heard when the streamer is torn down.
    [Fact]
    public void AFaultWhileAStreamRetires_IsLoggedOnTheGameThreadAtTeardown()
    {
        AudioStreamer streamer = new();
        _ = Retire(streamer);

        streamer.Dispose();

        (int thread, string message) = Assert.Single(_sink.Lines);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Contains("'hum'", message, StringComparison.Ordinal);
    }

    // The play's file opens on the worker, and an open that throws there is heard on the game thread.
    [Fact]
    public void AStreamOpensOnTheWorker_AndAFailedOpenIsLoggedOnTheGameThread()
    {
        using AudioStreamer streamer = new();
        AudioClip clip = new("hum", ".ogg", 1.0, default);
        int opener = Environment.CurrentManagedThreadId;

        AudioStream stream = streamer.Play(
            _ =>
            {
                opener = Environment.CurrentManagedThreadId;
                throw new FileNotFoundException("hum.ogg is missing");
            },
            clip,
            loop: true);

        Assert.True(SpinWait.SpinUntil(() => stream.Armed, Patience), "the worker did not open the stream in time");
        Assert.NotEqual(Environment.CurrentManagedThreadId, opener);
        Assert.True(stream.Ended);
        Assert.Equal(0, stream.WrittenSamples);
        Assert.Empty(_sink.Lines);

        streamer.Update();

        (int thread, string message) = Assert.Single(_sink.Lines);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Contains("opening 'hum' failed", message, StringComparison.Ordinal);
    }

    // Plays a clip whose worker read fails only once the stream is retired, and waits for it to pool.
    private AudioClip Retire(AudioStreamer streamer)
    {
        AudioClip clip = new("hum", ".ogg", 1.0, default);
        FaultingSource source = new(readsBeforeFault: 1, held: true);

        AudioStream stream = streamer.Play(_ => source, clip, loop: true);
        Assert.True(source.Reading.Wait(Patience), "the worker did not read in time");
        stream.Retire();
        source.Release.Set();

        Assert.True(SpinWait.SpinUntil(() => streamer.Pooled == 1, Patience), "the stream did not retire in time");
        Assert.Empty(_sink.Lines);

        return clip;
    }

    private sealed class ThreadSink : ILogSink
    {
        internal ConcurrentQueue<(int Thread, string Message)> Lines { get; } = new();

        public void Write(LogLevel level, string message) => Lines.Enqueue((Environment.CurrentManagedThreadId, message));
    }

    // Reads silence readsBeforeFault times, then fails every read. A held source first signals Reading and
    // waits for Release. failOnDispose fails the first close.
    private sealed class FaultingSource(int readsBeforeFault, bool held = false, bool failOnDispose = false) : IPcmSource
    {
        private int _reads;
        private bool _failOnDispose = failOnDispose;

        internal ManualResetEventSlim Reading { get; } = new();

        internal ManualResetEventSlim Release { get; } = new();

        public int Channels => 1;

        public int SampleRate => Rate;

        public void SeekTo(long frame)
        {
        }

        public int Read(Span<float> target)
        {
            if (_reads++ < readsBeforeFault)
            {
                target.Clear();

                return target.Length;
            }

            if (held)
            {
                Reading.Set();
                Release.Wait(Patience);
            }

            throw new InvalidDataException("corrupt packet");
        }

        public void Dispose()
        {
            if (_failOnDispose)
            {
                _failOnDispose = false;
                throw new IOException("handle lost");
            }
        }
    }
}
