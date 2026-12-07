using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Capsule.Audio;
using static Capsule.Build.Audio.AudioProbe;

namespace Capsule.Build.Audio;

/// <summary>Measures an Ogg Vorbis source by decoding it whole, and reads its loop from the comment header's tags.</summary>
internal static class OggProbe
{
    // The decoder the host runs loads the file with every page checksum and granule position checked,
    // then decodes every packet. A file the host would refuse, or play with a gap, fails the build
    // instead of its first play.
    internal static Measurement Measure(FileStream stream)
    {
        byte[] file = new byte[stream.Length];
        stream.ReadExactly(file);

        VorbisClip clip;
        try
        {
            clip = VorbisClip.Load(file, file.Length, verify: true);
            DecodeWhole(clip);
        }
        catch (InvalidDataException failure)
        {
            throw new FormatException(failure.Message, failure);
        }

        (long? start, long? length, long? end) = LoopTags(clip.Comments);

        // LOOPSTART with LOOPLENGTH is the common pair. LOOPSTART with LOOPEND is the same authoring
        // spelt the other way, and LOOPSTART alone loops the rest of the file.
        long? region = start is null ? null
            : length is { } run ? start + run
            : end ?? clip.Frames;

        uint rate = (uint)clip.SampleRate;

        return new Measurement(clip.Frames / (double)rate, Region(start, region, clip.Frames, rate));
    }

    private static void DecodeWhole(VorbisClip clip)
    {
        using VorbisDecoder decoder = clip.Open();
        float[] block = new float[clip.LongBlock * clip.Channels];
        long decoded = 0;
        for (int read; (read = decoder.Read(block)) > 0;)
        {
            decoded += read;
        }

        if (decoded != clip.Frames * clip.Channels)
        {
            throw new InvalidDataException($"decodes {decoded / clip.Channels} of its {clip.Frames} frames. Export it again.");
        }
    }

    // The comment header: its type and signature, a length-prefixed vendor string, a comment count,
    // then one length-prefixed "NAME=value" per comment.
    private static (long? Start, long? Length, long? End) LoopTags(ReadOnlySpan<byte> header)
    {
        long? start = null;
        long? length = null;
        long? end = null;

        ReadOnlySpan<byte> rest = header[7..];
        Take(ref rest, Length(ref rest));

        for (uint count = Length(ref rest); count > 0; count--)
        {
            ReadOnlySpan<byte> comment = Take(ref rest, Length(ref rest));
            int separator = comment.IndexOf((byte)'=');
            if (separator < 0)
            {
                continue;
            }

            ReadOnlySpan<byte> name = comment[..separator];
            ReadOnlySpan<byte> value = comment[(separator + 1)..];

            // Vorbis comment names are case-insensitive ASCII.
            if (Ascii.EqualsIgnoreCase(name, "LOOPSTART"u8))
            {
                start = Samples(name, value);
            }
            else if (Ascii.EqualsIgnoreCase(name, "LOOPLENGTH"u8))
            {
                length = Samples(name, value);
            }
            else if (Ascii.EqualsIgnoreCase(name, "LOOPEND"u8))
            {
                end = Samples(name, value);
            }
        }

        return (start, length, end);
    }

    private static uint Length(ref ReadOnlySpan<byte> rest) => BinaryPrimitives.ReadUInt32LittleEndian(Take(ref rest, sizeof(uint)));

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> rest, uint bytes)
    {
        if (bytes > (uint)rest.Length)
        {
            throw new FormatException("ends its Vorbis comment header before the comments it declares. The packet is truncated. Export it again.");
        }

        ReadOnlySpan<byte> taken = rest[..(int)bytes];
        rest = rest[(int)bytes..];

        return taken;
    }

    private static long Samples(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        string text = Encoding.UTF8.GetString(value);

        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long samples))
        {
            throw new FormatException(
                $"tags {Encoding.UTF8.GetString(name)}=\"{text}\". A loop tag is a whole number of samples. Write the sample count in decimal.");
        }

        return samples;
    }
}
