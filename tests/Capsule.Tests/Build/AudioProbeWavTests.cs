using Capsule.Audio;
using Capsule.Build.Audio;
using Capsule.Tests.Documents;
using static Capsule.Tests.Build.AudioProbeFixtures;

namespace Capsule.Tests.Build;

public sealed class AudioProbeWavTests
{
    [Theory]
    [InlineData(1, 16, 22050, 1764, 0.08)]
    [InlineData(2, 16, 44100, 22050, 0.5)]
    [InlineData(1, 8, 8000, 4000, 0.5)]

    // An odd-sized 'data' chunk that ends the file without its pad byte.
    [InlineData(1, 8, 8000, 4001, 0.500125)]
    public void AWavsDuration_IsItsDataChunkOverItsFrameSizeAndRate(
        int channels,
        int bits,
        int rate,
        int frames,
        double expected)
    {
        using TempWorkspace workspace = new("capsule-probe-");
        AudioProbe.Measurement measured = Measure(workspace, ".wav", Wav(channels, bits, rate, frames));

        Assert.Equal(expected, measured.DurationSeconds, 9);
        Assert.Equal(AudioLoopRegion.None, measured.Loop);
    }

    // The chunk walk skips whatever it does not read, whether it precedes 'data' or follows it.
    [Fact]
    public void AWavCarryingOtherChunks_IsMeasuredFromTheOnesThatMatter()
    {
        using TempWorkspace workspace = new("capsule-probe-");
        Assert.Equal(0.08, Measure(workspace, ".wav", Wav(1, 16, 22050, 1764, padded: true)).DurationSeconds, 9);
    }

    // A sampler chunk's loop end is the last sample sounded. The region ends one past it.
    [Fact]
    public void AWavsLoopRegion_IsTheFirstSampleLoopOfItsSamplerChunk()
    {
        using TempWorkspace workspace = new("capsule-probe-");
        AudioLoopRegion region = Measure(workspace, ".wav", Wav(1, 16, 22050, 1764, loop: (441, 881))).Loop;

        Assert.Equal(441 / 22050.0, region.StartSeconds, 12);
        Assert.Equal(882 / 22050.0, region.EndSeconds, 12);
    }

    // An extensible file carries its real format tag in its sub-format. PCM and float measure as a
    // plain file does, and any other sub-format is refused naming the fix.
    [Theory]
    [InlineData(1, null)]
    [InlineData(3, null)]
    [InlineData(2, "Re-encode it as 16-bit PCM.")]
    public void AnExtensibleWav_IsReadByItsSubFormat(int subFormat, string? refused)
    {
        using TempWorkspace workspace = new("capsule-probe-");
        byte[] file = Wav(2, subFormat == 3 ? 32 : 16, 22050, 1764, formatTag: subFormat, extensible: true);

        if (refused is null)
        {
            Assert.Equal(0.08, Measure(workspace, ".wav", file).DurationSeconds, 9);
        }
        else
        {
            Assert.EndsWith(refused, Assert.Throws<FormatException>(() => Measure(workspace, ".wav", file)).Message, StringComparison.Ordinal);
        }
    }
}
