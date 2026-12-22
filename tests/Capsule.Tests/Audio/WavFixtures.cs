using System.Buffers.Binary;
using Capsule.Runtime.Audio;

namespace Capsule.Tests.Audio;

// One RIFF/WAVE file: the 'fmt ' chunk its arguments describe, whatever extra chunks a case needs
// ahead of the data, and the sample bytes it carries.
internal static class WavFixtures
{
    /// <summary>
    /// A WAV file over <paramref name="samples"/>, whose length is the data chunk's.
    /// </summary>
    /// <param name="formatTag">1 for PCM, 3 for IEEE float, anything else for a format Capsule refuses.</param>
    /// <param name="padded">Whether an odd-sized chunk the walk must step over precedes the data.</param>
    /// <param name="loop">The sampler chunk's one loop, in samples, or none.</param>
    /// <param name="extensible">Whether the chunk is WAVE_FORMAT_EXTENSIBLE carrying the format tag as its sub-format.</param>
    internal static byte[] Wav(
        int rate,
        int bits,
        int channels,
        byte[] samples,
        int formatTag = 1,
        bool padded = false,
        (uint Start, uint End)? loop = null,
        bool extensible = false)
    {
        int blockAlign = channels * (bits / 8);

        using MemoryStream file = new();
        using BinaryWriter writer = new(file);

        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WAVE"u8);

        writer.Write("fmt "u8);
        writer.Write(extensible ? 40 : 16);
        writer.Write(extensible ? unchecked((short)0xFFFE) : (short)formatTag);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write((short)bits);

        if (extensible)
        {
            // The extension's size, valid bits and channel mask, then the sub-format GUID: the format
            // tag and the suffix every standard sub-format shares, 0000-0010-8000-00aa00389b71.
            writer.Write((short)22);
            writer.Write((short)bits);
            writer.Write(0);
            writer.Write((short)formatTag);
            writer.Write([0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71]);
        }

        if (padded)
        {
            // An odd-sized chunk the walk must step over its pad byte to leave.
            writer.Write("LIST"u8);
            writer.Write(5);
            writer.Write("INFOx"u8);
            writer.Write((byte)0);
        }

        if (loop is { } region)
        {
            // 36 fixed bytes, the last of which count the loops, then 24 bytes for the one loop.
            writer.Write("smpl"u8);
            writer.Write(36 + 24);
            writer.Write(new byte[28]);
            writer.Write(1);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(region.Start);
            writer.Write(region.End);
            writer.Write(0);
            writer.Write(0);
        }

        writer.Write("data"u8);
        writer.Write(samples.Length);
        writer.Write(samples);

        writer.Flush();
        byte[] bytes = file.ToArray();

        // The RIFF size covers everything after it.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);

        return bytes;
    }

    // What the host holds for a clip whose 'data' chunk is samples, integers at bits. 8- and 16-bit ones are held as
    // 16-bit integers and wider ones as floats.
    internal static PcmAudio Held(byte[] samples, int rate, int bits, int channels)
    {
        int width = bits / 8;
        int[] values = [.. samples.Chunk(width).Select(sample => width switch
        {
            1 => (sample[0] - 128) << 8,
            2 => BinaryPrimitives.ReadInt16LittleEndian(sample),
            3 => sample[0] | (sample[1] << 8) | ((sbyte)sample[2] << 16),
            _ => BinaryPrimitives.ReadInt32LittleEndian(sample),
        })];
        float scale = 1f / (1L << (bits - 1));

        return width <= 2
            ? new PcmAudio([.. values.Select(static value => (short)value)], channels, rate)
            : new PcmAudio([.. values.Select(value => value * scale)], channels, rate);
    }
}
