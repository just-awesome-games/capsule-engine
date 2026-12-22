using System.Buffers.Binary;
using System.Text;
using Capsule.Build.Audio;
using Capsule.Tests.Audio;

namespace Capsule.Tests.Build;

internal static class AudioProbeFixtures
{
    // Writes file as a clip ending in extension in the workspace, and measures it.
    internal static AudioProbe.Measurement Measure(TempWorkspace workspace, string extension, byte[] file)
    {
        string path = workspace.PathTo("clip" + extension);
        File.WriteAllBytes(path, file);

        return AudioProbe.Measure(path);
    }

    internal static byte[] Malformed(string defect)
    {
        switch (defect)
        {
            case "unfinished-comment-header":
                byte[] whole = Ogg(48000, 24000, Comments(["PADDING=" + new string('x', 300), "LOOPSTART=6000"]), 255);

                // Cut before the comment header's second page. The file ends on a page whose
                // lacing says the packet runs on.
                return whole[..VorbisFixtures.PageOffsets(whole)[2]];

            case "comment-overrunning-its-packet":
                return OggPairedOnAPage(48000, 24000, Overrunning("LOOPSTART=6000"));

            case "loop-past-the-end":
                return Wav(1, 16, 22050, 1764, loop: (441, 2000));

            case "loop-tag-not-a-sample-count":
                return Ogg(48000, 24000, Comments(["LOOPSTART=one bar"]));

            case "no-vorbis-header":
                // The packet type, at the head of the first page's payload: 1 is the identification header.
                byte[] unidentified = Ogg(48000, 24000);
                unidentified[28] = 5;
                VorbisFixtures.Seal(unidentified.AsSpan(0, VorbisFixtures.PageOffsets(unidentified)[1]));

                return unidentified;

            case "ogg-six-channels":
                // The channel count, eleven bytes into the identification header.
                byte[] surround = Ogg(48000, 24000);
                surround[28 + 11] = 6;
                VorbisFixtures.Seal(surround.AsSpan(0, VorbisFixtures.PageOffsets(surround)[1]));

                return surround;

            case "ima-adpcm":
                return Wav(1, 16, 22050, 8, formatTag: 0x11);

            case "40-bit-pcm":
                return Wav(1, 40, 22050, 8);

            case "64-bit-float":
                return Wav(1, 64, 22050, 8, formatTag: 3);

            case "float-not-finite":
                byte[] samples = new byte[8 * sizeof(float)];
                BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(3 * sizeof(float)), float.NaN);

                return WavFixtures.Wav(22050, 32, 1, samples, formatTag: 3);

            case "wav-six-channels":
                return Wav(6, 16, 22050, 8);

            case "wav-no-frames":
                return Wav(1, 16, 22050, 0);

            default:
                return [];
        }
    }

    internal static byte[] Wav(
        int channels,
        int bits,
        int rate,
        int frames,
        bool padded = false,
        (uint Start, uint End)? loop = null,
        int formatTag = 1,
        bool extensible = false) =>
        WavFixtures.Wav(rate, bits, channels, new byte[frames * channels * (bits / 8)], formatTag, padded, loop, extensible);

    // A silent Ogg Vorbis stream of frames at rate whose comment header is comments, on pages of its
    // own, then the setup header on its own page. commentPage laces the comment header across as many
    // pages as it needs, which is what an encoder writes for a header too long for one page. Every page
    // but its last then ends on a maximum-length lacing value. commentPage is a multiple of 255.
    internal static byte[] Ogg(int rate, long frames, byte[]? comments = null, int commentPage = 0)
    {
        comments ??= Comments([]);
        int run = commentPage == 0 ? comments.Length : commentPage;
        List<byte> file = [.. VorbisFixtures.Page(1, 0, 0x02, 0, VorbisFixtures.Identification(rate))];

        int sequence = 1;
        for (int offset = 0; offset == 0 || offset < comments.Length; offset += run)
        {
            byte[] piece = comments[offset..Math.Min(offset + run, comments.Length)];
            bool closes = offset + run >= comments.Length;
            byte[] lacing = [.. Enumerable.Repeat((byte)255, piece.Length / 255), .. closes ? [(byte)(piece.Length % 255)] : Array.Empty<byte>()];
            file.AddRange(Laced(sequence++, offset == 0 ? (byte)0 : (byte)0x01, lacing, piece));
        }

        file.AddRange(VorbisFixtures.Page(1, sequence++, 0, 0, VorbisFixtures.Setup()));
        file.AddRange(Silence(sequence, frames));

        return [.. file];
    }

    // The identification page, then one page lacing the comment header and the setup header behind
    // it: what an encoder writes whenever both fit in a page together.
    internal static byte[] OggPairedOnAPage(int rate, long frames, byte[] comments) =>
        [.. VorbisFixtures.Page(1, 0, 0x02, 0, VorbisFixtures.Identification(rate)), .. VorbisFixtures.Page(1, 1, 0, 0, comments, VorbisFixtures.Setup()), .. Silence(2, frames)];

    // Enough silent 256-frame packets to reach frames, each adding 128, on pages of 200 whose granule
    // positions agree with their packets. The last page's granule cuts the stream at frames.
    private static List<byte> Silence(int sequence, long frames)
    {
        byte[] silent = VorbisFixtures.AudioPacket(mode: 0);
        long packets = ((frames + 127) / 128) + 1;
        List<byte> pages = [];
        for (long first = 0; first < packets; first += 200)
        {
            long last = Math.Min(first + 200, packets) - 1;
            bool final = last == packets - 1;
            pages.AddRange(VorbisFixtures.Page(1, sequence++, final ? (byte)0x04 : (byte)0, final ? frames : last * 128, [.. Enumerable.Repeat(silent, (int)(last - first + 1))]));
        }

        return pages;
    }

    // A page of the given lacing and body, with its checksum set.
    private static byte[] Laced(int sequence, byte flags, byte[] lacing, byte[] body)
    {
        byte[] page = [.. "OggS"u8, 0, flags, .. BitConverter.GetBytes(0L), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(sequence), 0, 0, 0, 0, (byte)lacing.Length, .. lacing, .. body];
        VorbisFixtures.Seal(page);

        return page;
    }

    // A comment header holding one tag whose length prefix claims 64 bytes more than the packet
    // carries.
    private static byte[] Overrunning(string tag)
    {
        byte[] header = Comments([tag]);
        int length = header.Length - Encoding.UTF8.GetByteCount(tag) - sizeof(int);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(length), Encoding.UTF8.GetByteCount(tag) + 64);

        return header;
    }

    // The Vorbis comment header: its packet type, the vendor string, then one length-prefixed
    // "NAME=value" per comment.
    internal static byte[] Comments(string[] tags)
    {
        using MemoryStream header = new();
        using BinaryWriter writer = new(header);

        writer.Write((byte)3);
        writer.Write("vorbis"u8);

        byte[] vendor = Encoding.UTF8.GetBytes("capsule");
        writer.Write(vendor.Length);
        writer.Write(vendor);
        writer.Write(tags.Length);

        foreach (string tag in tags)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(tag);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        writer.Flush();

        return header.ToArray();
    }
}
