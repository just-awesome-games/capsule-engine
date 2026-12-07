namespace Capsule.Audio;

// An Ogg Vorbis file loaded to play (Vorbis I): its packets, its setup and the timeline that places
// every packet's samples. Immutable once loaded and shared by every play of the file, each of which
// reads it through a VorbisDecoder from Open.
//
// The timeline is fixed at load from each packet's block size alone. Every audio packet ends its
// samples at Ends[i], with the first one ending at 0, since it only primes the overlap, and each next
// one a quarter of its own block and of the one before it later. The granule positions of the first
// and last pages then trim the start and the end, and Frames is exact.
internal sealed class VorbisClip
{
    // The headers a stream opens with: identification, comment and setup.
    private const int Headers = 3;

    private readonly Lock _poolGate = new();
    private readonly Stack<VorbisDecoder> _pool = new();
    private readonly int _commentStart;
    private readonly int _commentLength;

    internal int Channels { get; private set; }

    internal int SampleRate { get; private set; }

    // Every frame the file plays, after its granule positions trim it.
    internal long Frames => EndFrame - StartFrame;

    // The comment header packet, whose tags the build reads.
    internal ReadOnlySpan<byte> Comments => Data.AsSpan(_commentStart, _commentLength);

    internal byte[] Data { get; }

    internal int ShortBlock { get; private set; }

    internal int LongBlock { get; private set; }

    internal VorbisCodebook[] Books { get; }

    internal VorbisFloor[] Floors { get; }

    internal VorbisResidue[] Residues { get; }

    internal VorbisMapping[] Mappings { get; }

    internal VorbisMode[] Modes { get; }

    internal int ModeBits { get; }

    // Per audio packet: where its bytes begin in Data and how many there are, and where its samples end
    // on the timeline.
    internal int[] Starts { get; private set; } = [];

    internal int[] Lengths { get; private set; } = [];

    internal long[] Ends { get; private set; } = [];

    internal int PacketCount { get; }

    // Where on the timeline the first and past the last played frame lie.
    internal long StartFrame { get; private set; }

    internal long EndFrame { get; private set; }

    private VorbisClip(OggPackets packets, bool verify)
    {
        if (packets.Count < Headers)
        {
            throw Malformed("ends before its three Vorbis headers");
        }

        Data = packets.Data;
        ReadIdentification(packets);

        _commentStart = packets.Bounds[1];
        _commentLength = packets.Bounds[2] - _commentStart;
        if (_commentLength < 7 || Data[_commentStart] != 3 || !Data.AsSpan(_commentStart + 1, 6).SequenceEqual("vorbis"u8))
        {
            throw Malformed("follows its Vorbis identification header with no comment header");
        }

        VorbisBits setup = Header(packets, 2, 5);
        Books = new VorbisCodebook[setup.Read(8) + 1];
        for (int i = 0; i < Books.Length; i++)
        {
            Books[i] = VorbisCodebook.Read(ref setup);
        }

        // The time-domain transforms Vorbis I reserved and never defined. Each is a 16-bit zero.
        int transforms = (int)setup.Read(6) + 1;
        for (int i = 0; i < transforms; i++)
        {
            if (setup.Read(16) != 0)
            {
                throw Malformed("carries a Vorbis time-domain transform, which the format never defined");
            }
        }

        Floors = new VorbisFloor[setup.Read(6) + 1];
        for (int i = 0; i < Floors.Length; i++)
        {
            Floors[i] = setup.Read(16) switch
            {
                1 => VorbisFloor.Read(ref setup, Books.Length),
                0 => throw new InvalidDataException("uses Vorbis floor type 0, which encoders stopped writing in 2002. Encode it again with a current Vorbis encoder."),
                uint type => throw Malformed($"a floor of type {type}"),
            };
        }

        Residues = new VorbisResidue[setup.Read(6) + 1];
        for (int i = 0; i < Residues.Length; i++)
        {
            uint type = setup.Read(16);
            Residues[i] = type <= 2 ? VorbisResidue.Read(ref setup, (int)type, Books) : throw Malformed($"a residue of type {type}");
        }

        Mappings = new VorbisMapping[setup.Read(6) + 1];
        for (int i = 0; i < Mappings.Length; i++)
        {
            Mappings[i] = VorbisMapping.Read(ref setup, Channels, Floors.Length, Residues.Length);
        }

        Modes = new VorbisMode[setup.Read(6) + 1];
        for (int i = 0; i < Modes.Length; i++)
        {
            bool isLong = setup.ReadFlag();
            uint window = setup.Read(16);
            uint transform = setup.Read(16);
            int mapping = (int)setup.Read(8);
            if (window != 0 || transform != 0 || mapping >= Mappings.Length)
            {
                throw Malformed($"a mode naming window {window}, transform {transform} and mapping {mapping} of {Mappings.Length}");
            }

            Modes[i] = new VorbisMode(isLong, mapping);
        }

        if (!setup.ReadFlag() || setup.Ended)
        {
            throw Malformed("a setup header that ends without its framing bit");
        }

        ModeBits = VorbisBits.Log(Modes.Length - 1);
        BuildTimeline(packets, verify, out int count);
        PacketCount = count;
    }

    // Loads the first length bytes of file, which the clip keeps and rearranges. With verify, as the
    // build loads it, every page's checksum and granule position is checked too. Throws
    // InvalidDataException naming the defect and its fix.
    internal static VorbisClip Load(byte[] file, int length, bool verify) =>
        new(OggPackets.Unpack(file, length, verify), verify);

    // A decoder at the clip's first frame, reused from an ended play where one is pooled.
    internal VorbisDecoder Open()
    {
        VorbisDecoder? decoder;
        lock (_poolGate)
        {
            _pool.TryPop(out decoder);
        }

        decoder ??= new VorbisDecoder(this);
        decoder.Start();

        return decoder;
    }

    internal void Return(VorbisDecoder decoder)
    {
        lock (_poolGate)
        {
            _pool.Push(decoder);
        }
    }

    internal static InvalidDataException Malformed(string defect) =>
        new($"carries a malformed Vorbis stream: {defect}. Export it again.");

    private void ReadIdentification(OggPackets packets)
    {
        VorbisBits identification = Header(packets, 0, 1);
        uint version = identification.Read(32);
        Channels = (int)identification.Read(8);
        SampleRate = (int)identification.Read(32);
        identification.Skip(96);
        int shortBits = (int)identification.Read(4);
        int longBits = (int)identification.Read(4);
        bool framed = identification.ReadFlag();

        if (version != 0 || !framed || identification.Ended)
        {
            throw Malformed($"an identification header of version {version}");
        }

        if (Channels is not (1 or 2))
        {
            throw new InvalidDataException($"carries {Channels} channels. Capsule plays mono and stereo. Mix it down to stereo.");
        }

        if (SampleRate <= 0)
        {
            throw new InvalidDataException("declares a Vorbis sample rate of zero. Export it again at the rate it plays at.");
        }

        // Blocks run from 64 to 8192 samples, and a long block is never shorter than a short one.
        if (shortBits is < 6 or > 13 || longBits is < 6 or > 13 || shortBits > longBits)
        {
            throw Malformed($"blocks of {1 << shortBits} and {1 << longBits} samples");
        }

        ShortBlock = 1 << shortBits;
        LongBlock = 1 << longBits;
    }

    // A header packet's bits past its type and the "vorbis" signature.
    private VorbisBits Header(OggPackets packets, int index, byte type)
    {
        int start = packets.Bounds[index];
        int end = packets.Bounds[index + 1];
        if (end - start < 7 || Data[start] != type || !Data.AsSpan(start + 1, 6).SequenceEqual("vorbis"u8))
        {
            throw Malformed($"no Vorbis header of type {type} as packet {index}");
        }

        return new VorbisBits(Data, start + 7, end);
    }

    // Indexes every audio packet past the headers, and trims the timeline to the granule positions. A
    // packet with no audio, empty or ending before its mode, adds no samples and is left out, while a
    // granule position it carries stands for the audio packet before it.
    //
    // Timeline frame t is granule position t - offset, where offset is Ends[first] - granules[first] for
    // the first granule the table names. A positive offset trims the start, and the last granule plus the
    // offset trims the end (Vorbis I appendix A.2, and libvorbis for a stream of one page). Granule
    // positions never decrease, which keeps every end at or past its start.
    //
    //   Granules in the stream                         first           start          end
    //   none                                           none            0              Ends[last packet]
    //   one page of samples, none before it            none            0              its granule
    //   one page of samples and the priming packet's   priming packet  0              last + offset
    //   two or more pages of samples                   first of them   max(offset, 0) last + offset
    //
    // No end passes the last packet's. The priming packet, the first, yields no samples. A page holding
    // only it says nothing of a start trim, though with one page of samples after it, its granule places
    // the stream's origin.
    private void BuildTimeline(OggPackets packets, bool verify, out int count)
    {
        int capacity = packets.Count - Headers;
        Starts = new int[capacity];
        Lengths = new int[capacity];
        Ends = new long[capacity];
        long[] granules = new long[capacity];

        count = 0;
        int previous = 0;
        long latest = 0;
        for (int i = Headers; i < packets.Count; i++)
        {
            // -1 is the one negative granule position, and it means none. The rest never decrease.
            long granule = packets.Granules[i];
            if (granule < -1 || (granule != -1 && granule < latest))
            {
                throw Malformed($"a granule position of {granule} after one of {latest}");
            }

            latest = Math.Max(latest, granule);

            int start = packets.Bounds[i];
            int end = packets.Bounds[i + 1];
            VorbisBits bits = new(Data, start, end);
            bool audio = end > start && !bits.ReadFlag();
            int mode = audio ? (int)bits.Read(ModeBits) : 0;

            // A long block's two window flags belong to the packet's header too (spec 4.3.1).
            if (audio && mode < Modes.Length && Modes[mode].Long)
            {
                bits.Skip(2);
            }

            if (!audio || mode >= Modes.Length || bits.Ended)
            {
                if (count > 0 && packets.Granules[i] != -1)
                {
                    granules[count - 1] = packets.Granules[i];
                }

                continue;
            }

            int size = Modes[mode].Long ? LongBlock : ShortBlock;
            Starts[count] = start;
            Lengths[count] = end - start;
            Ends[count] = count == 0 ? 0 : Ends[count - 1] + (previous / 4) + (size / 4);
            granules[count] = packets.Granules[i];

            previous = size;
            count++;
        }

        if (count == 0)
        {
            return;
        }

        int from = Math.Min(1, count - 1);
        int first = Array.FindIndex(granules, from, count - from, static granule => granule != -1);
        int last = Array.FindLastIndex(granules, count - 1, count, static granule => granule != -1);
        if (first == last && granules[0] != -1)
        {
            first = 0;
        }

        EndFrame = Ends[count - 1];
        if (first < 0)
        {
            return;
        }

        long offset = Ends[first] - granules[first];
        if (first == last)
        {
            EndFrame = Math.Min(EndFrame, granules[last]);

            return;
        }

        // A start trim never reaches past the second packet, the end of the first samples decoded.
        if (offset > Ends[Math.Min(1, count - 1)])
        {
            throw Malformed($"a first granule position {offset} frames before its first samples");
        }

        StartFrame = Math.Max(offset, 0);

        // The last granule plus the offset, taken as a distance between granules, which no granule
        // position up to long.MaxValue can overflow.
        EndFrame = Ends[first] + Math.Min(EndFrame - Ends[first], granules[last] - granules[first]);

        if (verify)
        {
            for (int i = first; i < last; i++)
            {
                if (granules[i] != -1 && granules[i] - granules[first] != Ends[i] - Ends[first])
                {
                    throw Malformed($"a page granule position of {granules[i]} where its packets end at {granules[first] + Ends[i] - Ends[first]}. A page is missing or the file was cut");
                }
            }
        }
    }
}

// A mode (spec 4.2.4): the block size a packet uses and the mapping it decodes with.
internal readonly record struct VorbisMode(bool Long, int Mapping);

// A mapping (spec 4.2.4): which floor and residue each channel decodes with, and the channel pairs coded
// as magnitude and angle.
internal sealed class VorbisMapping(byte[] submapOf, byte[] submapFloor, byte[] submapResidue, byte[] magnitude, byte[] angle)
{
    internal byte[] SubmapOf { get; } = submapOf;

    internal byte[] SubmapFloor { get; } = submapFloor;

    internal byte[] SubmapResidue { get; } = submapResidue;

    internal byte[] Magnitude { get; } = magnitude;

    internal byte[] Angle { get; } = angle;

    internal static VorbisMapping Read(ref VorbisBits bits, int channels, int floors, int residues)
    {
        if (bits.Read(16) != 0)
        {
            throw VorbisClip.Malformed("a mapping of a type other than 0");
        }

        int submaps = bits.ReadFlag() ? (int)bits.Read(4) + 1 : 1;

        int steps = bits.ReadFlag() ? (int)bits.Read(8) + 1 : 0;
        byte[] magnitude = new byte[steps];
        byte[] angle = new byte[steps];
        int channelBits = VorbisBits.Log(channels - 1);
        for (int i = 0; i < steps; i++)
        {
            magnitude[i] = (byte)bits.Read(channelBits);
            angle[i] = (byte)bits.Read(channelBits);
            if (magnitude[i] == angle[i] || magnitude[i] >= channels || angle[i] >= channels)
            {
                throw VorbisClip.Malformed($"a channel coupling of channels {magnitude[i]} and {angle[i]}");
            }
        }

        if (bits.Read(2) != 0)
        {
            throw VorbisClip.Malformed("a mapping whose reserved bits are set");
        }

        byte[] submapOf = new byte[channels];
        for (int i = 0; i < channels && submaps > 1; i++)
        {
            submapOf[i] = (byte)bits.Read(4);
            if (submapOf[i] >= submaps)
            {
                throw VorbisClip.Malformed($"a channel in submap {submapOf[i]} of {submaps}");
            }
        }

        byte[] submapFloor = new byte[submaps];
        byte[] submapResidue = new byte[submaps];
        for (int i = 0; i < submaps; i++)
        {
            bits.Skip(8);
            submapFloor[i] = (byte)bits.Read(8);
            submapResidue[i] = (byte)bits.Read(8);
            if (submapFloor[i] >= floors || submapResidue[i] >= residues)
            {
                throw VorbisClip.Malformed($"a submap naming floor {submapFloor[i]} of {floors} and residue {submapResidue[i]} of {residues}");
            }
        }

        return new VorbisMapping(submapOf, submapFloor, submapResidue, magnitude, angle);
    }
}
