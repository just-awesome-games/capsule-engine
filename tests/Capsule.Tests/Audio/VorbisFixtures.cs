using System.Buffers.Binary;
using Capsule.Audio;
using Capsule.Persistence;
using Capsule.Runtime;

namespace Capsule.Tests.Audio;

// The Ogg Vorbis files the decoder's tests read, and the means to decode, damage and hand-build them.
// loop.ogg is 4 s of 44.1 kHz mono on five pages. many-pages.ogg is 2 s of stereo on 31 pages of uneven
// size.
internal static class VorbisFixtures
{
    internal const int LoopFrames = 176_400;

    internal static byte[] Read(string fixture) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio/Fixtures", fixture));

    // Loads a copy, since loading rearranges the bytes it is given.
    internal static VorbisClip Load(byte[] file, bool verify = false) => VorbisClip.Load([.. file], file.Length, verify);

    // Every interleaved sample from the decoder's position on.
    internal static float[] ReadToEnd(VorbisDecoder decoder)
    {
        List<float> samples = [];
        float[] scratch = new float[decoder.Channels * 1000];
        for (int read; (read = decoder.Read(scratch)) > 0;)
        {
            samples.AddRange(scratch.AsSpan(0, read));
        }

        return [.. samples];
    }

    internal static float[] DecodeAll(byte[] file)
    {
        using VorbisDecoder decoder = Load(file).Open();

        return ReadToEnd(decoder);
    }

    // Every interleaved sample the NVorbis 0.10.4 package decodes, which the tests take as the reference.
    internal static float[] Reference(byte[] file)
    {
        using NVorbis.VorbisReader reader = new(new MemoryStream(file), closeOnDispose: true);
        List<float> samples = [];
        float[] scratch = new float[reader.Channels * 4096];
        for (int read; (read = reader.ReadSamples(scratch, 0, scratch.Length)) > 0;)
        {
            samples.AddRange(scratch.AsSpan(0, read));
        }

        return [.. samples];
    }

    // Asserts two decodes hold the same samples to within float rounding, which a different transform
    // order leaves. The reference clamps to full scale, and the decoder does not.
    internal static void AssertMatches(float[] reference, float[] decoded)
    {
        Assert.Equal(reference.Length, decoded.Length);

        float worst = 0f;
        for (int i = 0; i < reference.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(reference[i] - Math.Clamp(decoded[i], -0.99999994f, 0.99999994f)));
        }

        Assert.True(worst <= 1e-5f, $"a sample differs from the reference by {worst}");
    }

    // Where each page starts, read from each page's header.
    internal static int[] PageOffsets(byte[] file)
    {
        List<int> offsets = [];
        for (int at = 0; at < file.Length;)
        {
            offsets.Add(at);
            int segments = file[at + 26];
            int body = 0;
            for (int i = 0; i < segments; i++)
            {
                body += file[at + 27 + i];
            }

            at += 27 + segments + body;
        }

        return [.. offsets];
    }

    // A page of whole packets, each shorter than a lacing value's 255 bytes, with its checksum set.
    internal static byte[] Page(int serial, int sequence, byte flags, long granule, params byte[][] packets)
    {
        byte[] page = [.. "OggS"u8, 0, flags, .. BitConverter.GetBytes(granule), .. BitConverter.GetBytes(serial), .. BitConverter.GetBytes(sequence), 0, 0, 0, 0, (byte)packets.Length, .. packets.Select(static packet => (byte)packet.Length), .. packets.SelectMany(static packet => packet)];
        Seal(page);

        return page;
    }

    // Sets a page's checksum over its bytes with the checksum field zeroed.
    internal static void Seal(Span<byte> page)
    {
        page.Slice(22, 4).Clear();
        uint crc = 0;
        foreach (byte value in page)
        {
            crc ^= (uint)value << 24;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000_0000) != 0 ? (crc << 1) ^ 0x04C1_1DB7 : crc << 1;
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], crc);
    }

    // A mono stream of 256-frame blocks whose setup has three modes, in a mode field of two bits that
    // can name a fourth. The audio packets given decode silent with their floors unused, and the last
    // page's granule position is granule.
    internal static byte[] ThreeModeStream(long granule, params byte[][] audio) => ModeStream(3, longModes: false, granule, audio);

    // The same stream with modes modes, each a long one when longModes is set. Both block sizes are 256.
    internal static byte[] ModeStream(int modes, bool longModes, long granule, params byte[][] audio)
    {
        byte[] comment = [0x03, .. "vorbis"u8, .. new byte[8], 1];

        return [.. Page(1, 0, 0x02, 0, Identification(48_000)), .. Page(1, 1, 0, 0, comment, Setup(modes, longModes)), .. Page(1, 2, 0x04, granule, audio)];
    }

    // The identification header of a mono stream at rate whose blocks are all 256 frames.
    internal static byte[] Identification(int rate) => [0x01, .. "vorbis"u8, 0, 0, 0, 0, 1, .. BitConverter.GetBytes(rate), .. new byte[12], 0x88, 1];

    // The three-mode stream's setup header, or one of modes modes, each long when longModes is set.
    internal static byte[] Setup(int modes = 3, bool longModes = false)
    {
        VorbisBitWriter setup = new();
        setup.Write([0x05, .. "vorbis"u8]);

        // One codebook of one dimension and two one-bit entries, with no lookup table.
        setup.Write(0, 8);
        setup.Write(0x564342, 24);
        setup.Write(1, 16);
        setup.Write(2, 24);
        setup.Write(0, 2 + 5 + 5 + 4);

        // The one placeholder time transform, then a floor 1 with no partitions and eight range bits.
        setup.Write(0, 6 + 16 + 6);
        setup.Write(1, 16);
        setup.Write(0, 5 + 2);
        setup.Write(8, 4);

        // A residue 0 that covers nothing, classified by the codebook, then a mapping of both.
        setup.Write(0, 6 + 16);
        setup.Write(0, 24 + 24 + 24);
        setup.Write(0, 6 + 8 + 4);
        setup.Write(0, 6 + 16 + 4 + 8 + 8 + 8);

        // The modes, each on the mapping, then the framing bit.
        setup.Write(modes - 1, 6);
        for (int mode = 0; mode < modes; mode++)
        {
            setup.Write(longModes ? 1 : 0, 1);
            setup.Write(0, 16 + 16 + 8);
        }

        setup.Write(1, 1);

        return setup.ToArray();
    }

    // An audio packet of the three-mode stream naming the mode, with its floor unused.
    internal static byte[] AudioPacket(int mode)
    {
        VorbisBitWriter bits = new();
        bits.Write(0, 1);
        bits.Write(mode, 2);
        bits.Write(0, 1);

        return bits.ToArray()[..1];
    }

    // A host whose every content file is one fixture.
    internal sealed class FixturePlatform(string fixture) : HostPlatform
    {
        protected internal override Stream OpenContent(string relativePath) => new MemoryStream(Read(fixture));

        protected internal override ISaveStorage OpenSaveStorage(string localFolderName) => throw new NotSupportedException();
    }
}
