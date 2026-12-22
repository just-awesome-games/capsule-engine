namespace Capsule.Audio;

// What the build's FLAC encoder and the host's decoder share of RFC 9639: the stream marker, the
// header codes and the checksums a frame carries. The host reads only the forms the build writes, which are
// standard FLAC.
internal static class FlacFormat
{
    // The STREAMINFO block's length in bytes, after its 4-byte block header.
    internal const int StreamInfoBytes = 34;

    // The frame header's sync code with its reserved bit, then the blocking-strategy bit. 0xFFF8 opens
    // a fixed-blocksize frame and 0xFFF9 a variable one.
    internal const int Sync = 0xFFF8;

    // The metadata block type of a VORBIS_COMMENT, where the build tags a dual-mono clip.
    internal const int VorbisCommentType = 4;

    // The comment on a clip whose source held two identical channels. It ships as one, and the host plays it as the
    // stereo it was authored as. A stock decoder reads one channel and skips the tag.
    internal static ReadOnlySpan<byte> DualMonoComment => "CAPSULE=dual-mono"u8;

    // The four bytes a FLAC stream opens with.
    internal static ReadOnlySpan<byte> Marker => "fLaC"u8;

    // A frame header's third byte: a 16-bit block size follows the frame number, and STREAMINFO holds the rate.
    internal const byte SizeAndRateCodes = 0x70;

    // The channel assignment that codes a stereo pair as its mid and side. One below 2 codes that many
    // channels, less one, each on its own.
    internal const int MidSide = 10;

    // CRC-8 with polynomial x^8 + x^2 + x + 1 and initial value zero, over a frame header.
    internal static byte Crc8(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0;
        foreach (byte value in bytes)
        {
            crc = Tables.Crc8[(int)(crc ^ value)];
        }

        return (byte)crc;
    }

    // CRC-16 with polynomial x^16 + x^15 + x^2 + 1 and initial value zero, over a whole frame.
    internal static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0;
        foreach (byte value in bytes)
        {
            crc = ((crc << 8) ^ Tables.Crc16[(int)((crc >> 8) ^ value)]) & 0xFFFF;
        }

        return (ushort)crc;
    }

    private static class Tables
    {
        internal static readonly byte[] Crc8 = Build8();

        internal static readonly ushort[] Crc16 = Build16();

        private static byte[] Build8()
        {
            byte[] table = new byte[256];
            for (int i = 0; i < table.Length; i++)
            {
                uint crc = (uint)i;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1;
                }

                table[i] = (byte)crc;
            }

            return table;
        }

        private static ushort[] Build16()
        {
            ushort[] table = new ushort[256];
            for (int i = 0; i < table.Length; i++)
            {
                uint crc = (uint)i << 8;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x8005 : crc << 1;
                }

                table[i] = (ushort)crc;
            }

            return table;
        }
    }
}
