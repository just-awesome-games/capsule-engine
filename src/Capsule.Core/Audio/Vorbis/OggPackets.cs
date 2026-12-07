using System.Buffers.Binary;

namespace Capsule.Audio;

// The packets of an Ogg file's one logical stream (RFC 3533), each moved into one contiguous run of
// the file's own array. A file that ends inside a packet is refused as truncated.
//
// Packet i spans Data[Bounds[i]..Bounds[i + 1]]. Granules[i] is the granule position of the page packet
// i is the last to finish on, or -1 when another packet finishes after it on the same page.
internal readonly record struct OggPackets(byte[] Data, int[] Bounds, long[] Granules, int Count)
{
    private const int HeaderBytes = 27;

    // A lacing value of 255 continues its packet into the next segment. Any less ends it.
    private const int Continues = 255;

    private static readonly uint[] ChecksumTable = BuildChecksumTable();

    // Walks the pages in order. Each page's header and lacing are read before its payload moves down over
    // them, and no payload ever lands past the start of the page it came from. With verify, each page
    // is verified before it moves. Throws InvalidDataException naming the defect and its fix.
    internal static OggPackets Unpack(byte[] file, int length, bool verify)
    {
        Span<byte> lacing = stackalloc byte[Continues];
        int[] bounds = new int[64];
        long[] granules = new long[64];
        int count = 0;

        int read = 0;
        int write = 0;
        bool open = false;
        bool ended = false;
        uint serial = 0;
        uint sequence = 0;

        while (read < length)
        {
            if (length - read < HeaderBytes)
            {
                throw Malformed("ends inside an Ogg page header. The file is truncated");
            }

            ReadOnlySpan<byte> header = file.AsSpan(read, HeaderBytes);
            if (!header[..4].SequenceEqual("OggS"u8))
            {
                throw Malformed($"holds bytes at offset {read} that begin no Ogg page. Export it as Ogg Vorbis");
            }

            if (header[4] != 0)
            {
                throw Malformed($"carries an Ogg page of version {header[4]}. Only version 0 is defined. Export it as Ogg Vorbis");
            }

            bool continued = (header[5] & 1) != 0;
            bool lastPage = (header[5] & 4) != 0;
            long granule = BinaryPrimitives.ReadInt64LittleEndian(header[6..]);
            uint pageSerial = BinaryPrimitives.ReadUInt32LittleEndian(header[14..]);
            uint pageSequence = BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
            int segments = header[26];

            int payloadStart = read + HeaderBytes + segments;
            if (payloadStart > length)
            {
                throw Malformed("ends inside an Ogg page header. The file is truncated");
            }

            file.AsSpan(read + HeaderBytes, segments).CopyTo(lacing);
            int payload = 0;
            foreach (byte value in lacing[..segments])
            {
                payload += value;
            }

            int pageEnd = payloadStart + payload;
            if (pageEnd > length)
            {
                throw Malformed("ends inside an Ogg page. The file is truncated");
            }

            if (read == 0)
            {
                serial = pageSerial;
            }
            else if (pageSerial != serial)
            {
                throw Malformed("holds more than one logical stream, chained or interleaved. Capsule plays one. Export the sound as a single Ogg Vorbis stream");
            }
            else if (verify && ended)
            {
                throw Malformed($"carries an Ogg page at offset {read} after the page that ends its stream. Export it again");
            }
            else if (pageSequence != sequence + 1)
            {
                throw Malformed($"skips from Ogg page {sequence} to page {pageSequence}. A page is missing. Export it again");
            }

            sequence = pageSequence;

            if (verify && Checksum(file.AsSpan(read, pageEnd - read)) != stored)
            {
                throw Malformed($"fails the checksum of the Ogg page at offset {read}. The file is damaged. Export it again");
            }

            if (continued != open)
            {
                throw Malformed(continued
                    ? $"continues a packet on the Ogg page at offset {read} that no earlier page began. Export it again"
                    : $"leaves a packet unfinished before the Ogg page at offset {read}. Export it again");
            }

            file.AsSpan(payloadStart, payload).CopyTo(file.AsSpan(write));

            int last = -1;
            foreach (byte value in lacing[..segments])
            {
                write += value;
                if (value < Continues)
                {
                    if (count + 1 == bounds.Length)
                    {
                        Array.Resize(ref bounds, bounds.Length * 2);
                        Array.Resize(ref granules, granules.Length * 2);
                    }

                    granules[count] = -1;
                    bounds[++count] = write;
                    last = count - 1;
                }
            }

            if (segments > 0)
            {
                open = lacing[segments - 1] == Continues;
            }

            if (last >= 0)
            {
                // A page that finishes a packet says where on the timeline it ends.
                if (verify && granule == -1)
                {
                    throw Malformed($"finishes a packet on the Ogg page at offset {read} without a granule position. Export it again");
                }

                granules[last] = granule;
            }

            ended = lastPage;

            read = pageEnd;
        }

        if (read == 0)
        {
            throw Malformed("holds no Ogg page. Export it as Ogg Vorbis");
        }

        if (open)
        {
            throw Malformed("ends inside an Ogg packet. The file is truncated. Export it again");
        }

        if (verify && !ended)
        {
            throw Malformed("ends without the Ogg page that ends its stream. The file is truncated. Export it again");
        }

        return new OggPackets(file, bounds, granules, count);
    }

    internal static InvalidDataException Malformed(string defect) => new(defect + ".");

    // The page's CRC-32 (polynomial 0x04C11DB7, no reflection, zero start), read with its own checksum
    // field as zeros.
    private static uint Checksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            byte value = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc = (crc << 8) ^ ChecksumTable[(int)((crc >> 24) ^ value)];
        }

        return crc;
    }

    private static uint[] BuildChecksumTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint remainder = i << 24;
            for (int bit = 0; bit < 8; bit++)
            {
                remainder = (remainder & 0x8000_0000) != 0 ? (remainder << 1) ^ 0x04C1_1DB7 : remainder << 1;
            }

            table[i] = remainder;
        }

        return table;
    }
}
