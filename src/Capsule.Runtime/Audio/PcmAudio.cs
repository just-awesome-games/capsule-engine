using System.Buffers.Binary;

namespace Capsule.Runtime.Audio;

// One resident clip's samples, decoded whole when its scene loads it and read in place by every voice
// that plays it. Interleaved, at the clip's own rate and channel count. 8- and 16-bit sources and short
// Ogg Vorbis clips are held as 16-bit integers, half the memory of floats, and 24- and 32-bit integer
// and float sources as floats. A 16-bit sample s reads as s / 32768. An integer source whose two
// channels match ships and is held as one, marked dual mono.
internal sealed class PcmAudio : IDisposable
{
    // The scale from a 16-bit sample to [-1, 1). A power of two, which keeps the conversion exact.
    internal const float Pcm16Scale = 1f / 32768f;

    // The WAVE format tags read: IEEE float, and an extensible chunk naming it.
    private const int IeeeFloat = 3;
    private const int Extensible = 0xFFFE;

    // Exactly one of Pcm16 and Float holds the samples.
    internal short[]? Pcm16 { get; }

    internal float[]? Float { get; }

    internal int Channels { get; }

    internal int SampleRate { get; }

    internal long Frames { get; }

    // Whether the clip's source held two identical channels, held here as one. A voice pans it as the stereo it was
    // authored as, which plays it exactly as the source would.
    internal bool DualMono { get; private init; }

    internal PcmAudio(short[] samples, int channels, int sampleRate)
        : this(channels, sampleRate, samples.Length) => Pcm16 = samples;

    internal PcmAudio(float[] samples, int channels, int sampleRate)
        : this(channels, sampleRate, samples.Length) => Float = samples;

    // These samples marked dual mono. Only one channel can be.
    internal PcmAudio AsDualMono()
    {
        if (Channels != 1)
        {
            throw new InvalidOperationException($"A {Channels}-channel clip cannot be dual mono, which holds one channel.");
        }

        return Pcm16 is { } pcm16
            ? new PcmAudio(pcm16, Channels, SampleRate) { DualMono = true }
            : new PcmAudio(Float!, Channels, SampleRate) { DualMono = true };
    }

    private PcmAudio(int channels, int sampleRate, int samples)
    {
        Channels = channels;
        SampleRate = sampleRate;
        Frames = samples / channels;
    }

    // Decodes a WAVE file already in memory, which leaves the bytes with the caller. A shipped WAVE is
    // 32-bit IEEE float, because the build ships integer samples as FLAC.
    internal static PcmAudio FromWav(ReadOnlySpan<byte> bytes, string clipName)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException($"Audio clip '{clipName}' is no RIFF/WAVE file.");
        }

        int tag = 0;
        int channels = 0;
        int bits = 0;
        int rate = 0;
        ReadOnlySpan<byte> data = default;

        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            ReadOnlySpan<byte> id = bytes.Slice(offset, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            offset += 8;

            int length = (int)Math.Min(size, (uint)(bytes.Length - offset));

            if (id.SequenceEqual("fmt "u8) && length >= 16)
            {
                ReadOnlySpan<byte> format = bytes.Slice(offset, length);
                tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);

                // An extensible chunk names its format in the first two bytes of its sub-format GUID.
                if (tag == Extensible && length >= 26)
                {
                    tag = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
                }
            }
            else if (id.SequenceEqual("data"u8))
            {
                data = bytes.Slice(offset, length);
            }

            offset += length + (length & 1);
        }

        if (channels is not (1 or 2))
        {
            throw new NotSupportedException(
                $"Audio clip '{clipName}' is {channels}-channel. Capsule plays mono and stereo.");
        }

        if (tag != IeeeFloat || bits != 32)
        {
            throw new NotSupportedException(
                $"Audio clip '{clipName}' is WAVE format {tag} at {bits} bits, and only 32-bit float ships as WAVE. Rebuild the game to ship it again.");
        }

        float[] samples = new float[data.Length / sizeof(float) / channels * channels];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(i * sizeof(float))..]);
        }

        return new PcmAudio(samples, channels, rate);
    }

    // Frees nothing. A voice still playing the clip holds its own reference, and the collector frees
    // the samples once no voice and no scene holds them.
    public void Dispose()
    {
    }
}
