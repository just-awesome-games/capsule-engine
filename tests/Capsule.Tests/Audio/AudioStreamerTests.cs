using System.Runtime.CompilerServices;
using Capsule.Audio;
using Capsule.Runtime.Audio;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Audio;

public sealed class AudioStreamerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // The worker refills the streams already sounding between two opens. Two plays queue while a third
    // opens, and the sounding stream drains while the first of the two opens. It is refilled before the
    // second is opened.
    [Fact]
    public void ASoundingStream_IsRefilledBetweenTheOpensOfABurstOfPlays()
    {
        AudioClip clip = new("music", ".ogg", 90.0);
        using ManualResetEventSlim busyEntered = new();
        using ManualResetEventSlim busyRelease = new();
        using ManualResetEventSlim firstEntered = new();
        using ManualResetEventSlim firstRelease = new();
        using AudioStreamer streamer = new();
        try
        {
            AudioStream sounding = streamer.Play(_ => new SampleSource(new float[2 * AudioStream.Capacity], 2, 48_000), clip, loop: true);
            Assert.True(SpinWait.SpinUntil(() => sounding.Armed && sounding.WrittenSamples == AudioStream.Capacity, Patience), "the sounding stream did not fill in time");

            streamer.Play(_ => Held(busyEntered, busyRelease), clip, loop: true);
            Assert.True(busyEntered.Wait(Patience), "the worker did not reach the first open in time");

            long seen = -1;
            streamer.Play(_ => Held(firstEntered, firstRelease), clip, loop: true);
            AudioStream second = streamer.Play(
                _ =>
                {
                    seen = sounding.WrittenSamples;

                    return new SampleSource(new float[2], 2, 48_000);
                },
                clip,
                loop: true);

            busyRelease.Set();
            Assert.True(firstEntered.Wait(Patience), "the worker did not reach the queued open in time");
            sounding.Consume(sounding.WrittenSamples);
            long drained = sounding.WrittenSamples;
            firstRelease.Set();

            Assert.True(SpinWait.SpinUntil(() => second.Armed, Patience), "the worker did not open the second play in time");
            Assert.True(seen > drained, "the second play opened before the drained stream was refilled");
        }
        finally
        {
            busyRelease.Set();
            firstRelease.Set();
        }
    }

    // A pooled stream keeps nothing of its last play. Its opener can hold a scene's loaded clip, which
    // would otherwise stay in memory after the scene and the voice both let it go.
    [Fact]
    public void ARetiredStream_ReleasesItsOpener()
    {
        using AudioStreamer streamer = new();
        WeakReference opener = PlayAndRetire(streamer);
        Assert.True(SpinWait.SpinUntil(() => streamer.Pooled == 1, Patience), "the stream did not return to the pool in time");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(opener.IsAlive);
    }

    // Kept out of line. Nothing in the test's own frame then holds the opener.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PlayAndRetire(AudioStreamer streamer)
    {
        float[] samples = new float[2];
        Func<AudioClip, IPcmSource> open = _ => new SampleSource(samples, 2, 48_000);
        AudioStream stream = streamer.Play(open, new AudioClip("music", ".ogg", 90.0), loop: false);
        Assert.True(SpinWait.SpinUntil(() => stream.Armed, Patience), "the stream did not open in time");
        stream.Retire();

        return new WeakReference(open);
    }

    // Signals entered, then waits for release before opening.
    private static SampleSource Held(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        entered.Set();
        release.Wait(Patience);

        return new SampleSource(new float[2], 2, 48_000);
    }
}
