using Capsule.Audio;
using Capsule.Runtime.Audio;
using static Capsule.Tests.Audio.VorbisFixtures;

namespace Capsule.Tests.Audio;

// The decoder against the NVorbis 0.10.4 package, which Capsule.Tests references as the reference
// decoder, and its seek against its own whole decode.
public sealed class VorbisDecodeTests
{
    private const int SampleRate = 44_100;

    [Theory]
    [InlineData("loop.ogg")]
    [InlineData("many-pages.ogg")]
    public void AFile_DecodesAsTheReferenceDecoderDoes(string fixture)
    {
        byte[] file = Read(fixture);

        AssertMatches(Reference(file), DecodeAll(file));
    }

    // A seek lands on its frame exactly, wherever it falls in a packet, and a seek to the end reads
    // nothing. many-pages.ogg is stereo, 88,200 frames long.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(50_000)]
    [InlineData(88_199)]
    [InlineData(88_200)]
    public void ASeek_ReadsWhatTheWholeDecodeHoldsFromItsFrame(long frame)
    {
        byte[] file = Read("many-pages.ogg");
        float[] whole = DecodeAll(file);
        using VorbisDecoder decoder = Load(file).Open();

        ReadToEnd(decoder);
        decoder.SeekTo(frame);

        Assert.Equal(whole[(int)(frame * 2)..], ReadToEnd(decoder));
    }

    // A streamed voice's path: the loop reader over the decoder, in 0.25 s buffers, through an intro
    // and three passes of a loop region, each wrap a seek back to the region's start. loop.ogg is mono.
    [Fact]
    public void ALoopRegion_RepeatsTheReferenceDecodeAcrossItsSeeks()
    {
        byte[] file = Read("loop.ogg");
        float[] reference = Reference(file);
        long start = SampleRate;
        long end = 3 * SampleRate;

        LoopedPcmReader loop = new();
        using VorbisDecoder decoder = Load(file).Open();
        loop.Arm(decoder, new AudioLoopRegion(1.0, 3.0), loop: true, startFrame: 0);

        float[] played = new float[end + (3 * (end - start))];
        float[] buffer = new float[SampleRate / 4];
        for (int written = 0; written < played.Length;)
        {
            int read = loop.Read(buffer);
            int copied = Math.Min(read, played.Length - written);
            buffer.AsSpan(0, copied).CopyTo(played.AsSpan(written));
            written += copied;
        }

        float[] expected = [.. reference[..(int)end], .. Enumerable.Repeat(reference[(int)start..(int)end], 3).SelectMany(static pass => pass)];
        AssertMatches(expected, played);
    }

    // A decoder disposed twice goes back to its clip's pool once. The next two plays get a decoder each,
    // and neither hears the other. Its old holder can no longer read or seek it.
    [Fact]
    public void ADecoderDisposedTwice_IsPooledOnceAndRefusesItsOldHolder()
    {
        VorbisClip clip = Load(Read("many-pages.ogg"));
        VorbisDecoder played = clip.Open();
        played.Dispose();
        played.Dispose();

        Assert.Throws<ObjectDisposedException>(() => played.Read(new float[2]));
        Assert.Throws<ObjectDisposedException>(() => played.Read(new short[2]));
        Assert.Throws<ObjectDisposedException>(() => played.SeekTo(0));

        using VorbisDecoder first = clip.Open();
        using VorbisDecoder second = clip.Open();
        Assert.NotSame(first, second);
    }

    // A short clip held resident is its whole decode at 16 bits, exactly as long as the file.
    [Fact]
    public void AResidentClip_HoldsItsDecodeAt16Bits()
    {
        float[] reference = Reference(Read("loop.ogg"));

        PcmAudio resident = AudioFiles.ReadResident(new FixturePlatform("loop.ogg"), new AudioClip("loop", ".ogg", LoopFrames / (double)SampleRate));

        Assert.Equal(LoopFrames, resident.Frames);
        Assert.Equal(SampleRate, resident.SampleRate);
        for (int i = 0; i < reference.Length; i++)
        {
            Assert.Equal(reference[i], resident.Pcm16![i] * PcmAudio.Pcm16Scale, 1f / 32768f);
        }
    }
}
