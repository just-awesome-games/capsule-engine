using Capsule.Audio;
using Capsule.Runtime.Audio;
using Capsule.Tests.Audio;

namespace Capsule.Tests.Allocation;

public sealed class VorbisAllocationTests
{
    // A scratch of 0.25 s at the fixture's rate and channel count. A streamed voice's decode worker
    // reads up to its ring's third of a second in one pass.
    private const double BufferSeconds = 0.25;

    // Twelve seconds a play, through eleven wraps of its one-second region.
    private const int Buffers = 48;

    // A clip loaded the way a scene loads it holds a decoder ready. Its first play opens that decoder,
    // reads through loop wraps that each seek back to the region's start, seeks once more and returns
    // it, allocating nothing. A clip of five pages and one of 31 pages of uneven size behave alike. A
    // play of another clip first settles the runtime's compiled code.
    [Theory]
    [InlineData("loop.ogg")]
    [InlineData("many-pages.ogg")]
    public void TheFirstPlayOfAClipLoadedWithItsScene_AllocatesNothing(string fixture)
    {
        VorbisClip warm = VorbisFixtures.Load(VorbisFixtures.Read(fixture));
        LoopedPcmReader loop = new();
        float[] scratch = new float[warm.Channels * (int)(warm.SampleRate * BufferSeconds)];
        Play(warm.Open(), warm.Frames, loop, scratch);
        Play(warm.Open(), warm.Frames, loop, scratch);

        AudioClip clip = new(fixture, ".ogg", warm.Frames / (double)warm.SampleRate);
        StreamedClip loaded = AudioFiles.LoadStreamed(new VorbisFixtures.FixturePlatform(fixture), clip);
        long before = StepMeasurement.Start();
        int last = Play(loaded.Open(clip), warm.Frames, loop, scratch);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(warm.Channels, last);
    }

    // Returns what the read after the last seek returned, the one frame left. The loop never ends, and
    // an assertion inside the measured play would be what allocates.
    private static int Play(IPcmSource source, long frames, LoopedPcmReader loop, float[] scratch)
    {
        using (source)
        {
            loop.Arm(source, new AudioLoopRegion(0.5, 1.5), loop: true, startFrame: source.SampleRate / 10);
            for (int i = 0; i < Buffers; i++)
            {
                loop.Read(scratch);
            }

            source.SeekTo(frames - 1);

            return source.Read(scratch);
        }
    }
}
