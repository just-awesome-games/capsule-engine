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

    // Signals entered, then waits for release before opening.
    private static SampleSource Held(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        entered.Set();
        release.Wait(Patience);

        return new SampleSource(new float[2], 2, 48_000);
    }
}
