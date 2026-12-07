namespace Capsule.Audio;

// One codebook of a Vorbis setup header (spec section 3): a Huffman code over its entries and, for a
// vector codebook, the values each entry stands for. Only the entries the code uses are held, and a
// decode yields a used entry's index.
//
// A code of up to FastBits bits resolves in one table lookup of the next bits. A longer one is found by
// binary search among the longer codewords, which works because a prefix code's match is the largest
// codeword not above the bits that follow.
internal sealed class VorbisCodebook
{
    private const int FastBits = 10;

    // The most vector values one book expands to, 64 MB of floats, far past any encoder's books. A header
    // claiming more is refused before it is allocated.
    private const long MaxValues = 1 << 24;

    // The fast table's slot for bits that begin no short codeword.
    private const short NoShortCode = -1;

    // Indexed by the next fastBits bits: the used entry whose codeword they begin with, or NoShortCode.
    private readonly short[] _fast;
    private readonly int _fastMask;

    // Per used entry, in entry order: its codeword's length and its entry number.
    private readonly byte[] _lengths;
    private readonly int[] _entries;

    // The codewords longer than the fast table resolves, first bit as the most significant, ascending,
    // and the used entry each one is.
    private readonly uint[] _longCodes;
    private readonly int[] _longUsed;

    // A vector codebook's Dimensions values per used entry.
    private readonly float[]? _values;

    internal int Dimensions { get; }

    private VorbisCodebook(int dimensions, byte[] lengths, int[] entries, float[]? values)
    {
        Dimensions = dimensions;
        _lengths = lengths;
        _entries = entries;
        _values = values;

        uint[] codes = Codewords(lengths);

        // One used entry takes every pattern and reads its length's bits, whatever they are. A table of
        // short indices names at most short.MaxValue used entries. A book with more searches only.
        int maxLength = lengths.Length == 0 ? 0 : lengths.Max();
        int fastBits = lengths.Length is 1 or > short.MaxValue ? 0 : Math.Min(FastBits, maxLength);

        _fast = new short[1 << fastBits];
        _fast.AsSpan().Fill(lengths.Length == 1 ? (short)0 : NoShortCode);
        _fastMask = (1 << fastBits) - 1;

        int longCount = 0;
        for (int used = 0; used < lengths.Length; used++)
        {
            if (lengths[used] > fastBits)
            {
                longCount++;
            }
            else if (lengths.Length > 1)
            {
                // The table is indexed by bits in stream order, which is the codeword reversed.
                int step = 1 << lengths[used];
                for (int slot = (int)Reverse(codes[used]); slot < _fast.Length; slot += step)
                {
                    _fast[slot] = (short)used;
                }
            }
        }

        _longCodes = new uint[lengths.Length == 1 ? 0 : longCount];
        _longUsed = new int[_longCodes.Length];
        for (int used = 0, next = 0; next < _longCodes.Length; used++)
        {
            if (lengths[used] > fastBits)
            {
                _longCodes[next] = codes[used];
                _longUsed[next++] = used;
            }
        }

        Array.Sort(_longCodes, _longUsed);
    }

    // Every used entry's values, Dimensions at a time. Empty for a book that carries none.
    internal ReadOnlySpan<float> Values => _values;

    // Reads a codebook (spec 3.2.1). Throws InvalidDataException for a malformed one.
    internal static VorbisCodebook Read(ref VorbisBits bits)
    {
        if (bits.Read(24) != 0x56_4342)
        {
            throw VorbisClip.Malformed("a codebook without its sync pattern");
        }

        int dimensions = (int)bits.Read(16);
        int entries = (int)bits.Read(24);
        byte[] allLengths = ReadLengths(ref bits, entries);

        int usedCount = 0;
        foreach (byte length in allLengths)
        {
            usedCount += length > 0 ? 1 : 0;
        }

        byte[] lengths = new byte[usedCount];
        int[] entryOf = new int[usedCount];
        for (int entry = 0, used = 0; entry < entries; entry++)
        {
            if (allLengths[entry] > 0)
            {
                lengths[used] = allLengths[entry];
                entryOf[used++] = entry;
            }
        }

        float[]? values = ReadValues(ref bits, dimensions, entries, entryOf);
        if (bits.Ended)
        {
            throw VorbisClip.Malformed("a codebook cut short by the end of the header");
        }

        return new VorbisCodebook(dimensions, lengths, entryOf, values);
    }

    // The next codeword's entry number (spec 3.3), or -1 at the packet's end or at bits that begin no
    // codeword.
    internal int DecodeEntry(ref VorbisBits bits)
    {
        int used = DecodeUsed(ref bits);

        return used < 0 ? -1 : _entries[used];
    }

    // Where the next codeword's values begin in Values, or -1 at the packet's end or at bits that begin
    // no codeword.
    internal int DecodeVector(ref VorbisBits bits)
    {
        int used = DecodeUsed(ref bits);

        return used < 0 ? -1 : used * Dimensions;
    }

    private int DecodeUsed(ref VorbisBits bits)
    {
        ulong window = bits.Peek();
        int used = _fast[(int)window & _fastMask];
        if (used < 0)
        {
            used = DecodeLong((uint)window);
            if (used < 0)
            {
                bits.End();

                return -1;
            }
        }

        bits.Skip(_lengths[used]);

        return bits.Ended ? -1 : used;
    }

    private int DecodeLong(uint window)
    {
        uint code = Reverse(window);
        int found = _longCodes.AsSpan().BinarySearch(code);
        int at = found >= 0 ? found : ~found - 1;
        if (at < 0)
        {
            return -1;
        }

        int used = _longUsed[at];
        int unmatched = 32 - _lengths[used];

        return (code ^ _longCodes[at]) >> unmatched == 0 ? used : -1;
    }

    private static byte[] ReadLengths(ref VorbisBits bits, int entries)
    {
        byte[] lengths = new byte[entries];

        if (bits.ReadFlag())
        {
            // Ordered: runs of entries at each length in turn, from the first length up.
            int length = (int)bits.Read(5) + 1;
            for (int entry = 0; entry < entries; length++)
            {
                int run = (int)bits.Read(VorbisBits.Log(entries - entry));
                if (length > 32 || run > entries - entry || bits.Ended)
                {
                    throw VorbisClip.Malformed("a codebook whose ordered lengths overrun its entries");
                }

                lengths.AsSpan(entry, run).Fill((byte)length);
                entry += run;
            }

            return lengths;
        }

        // A sparse book flags each entry used or not. A length of zero marks one unused.
        bool sparse = bits.ReadFlag();
        for (int entry = 0; entry < entries && !bits.Ended; entry++)
        {
            if (!sparse || bits.ReadFlag())
            {
                lengths[entry] = (byte)(bits.Read(5) + 1);
            }
        }

        return lengths;
    }

    // The vector values of the used entries (spec 3.2.1, lookup types 1 and 2), or null for a book
    // that carries no lookup.
    private static float[]? ReadValues(ref VorbisBits bits, int dimensions, int entries, int[] entryOf)
    {
        int lookup = (int)bits.Read(4);
        if (lookup == 0)
        {
            return null;
        }

        if (lookup > 2 || dimensions == 0)
        {
            throw VorbisClip.Malformed(lookup > 2 ? $"a codebook of lookup type {lookup}" : "a vector codebook of no dimensions");
        }

        double minimum = Unpack(bits.Read(32));
        double delta = Unpack(bits.Read(32));
        int valueBits = (int)bits.Read(4) + 1;
        bool sequence = bits.ReadFlag();

        // Type 1 is a lattice whose every dimension draws from one short list. Type 2 lists each value.
        long count = lookup == 1 ? Lattice(entries, dimensions) : (long)entries * dimensions;
        if (count * valueBits > bits.Remaining || (long)entryOf.Length * dimensions > MaxValues)
        {
            throw VorbisClip.Malformed("a codebook whose values outrun its header");
        }

        uint[] multiplicands = new uint[count];
        for (int i = 0; i < multiplicands.Length && !bits.Ended; i++)
        {
            multiplicands[i] = bits.Read(valueBits);
        }

        float[] values = new float[(long)entryOf.Length * dimensions];
        for (int used = 0; used < entryOf.Length; used++)
        {
            long entry = entryOf[used];
            long divisor = 1;
            double last = 0;
            for (int d = 0; d < dimensions; d++)
            {
                long index = lookup == 1 ? entry / divisor % count : (entry * dimensions) + d;
                double value = (multiplicands[index] * delta) + minimum + last;
                if (!float.IsFinite((float)value))
                {
                    throw VorbisClip.Malformed("a codebook value past the range of a float");
                }

                values[(used * dimensions) + d] = (float)value;
                last = sequence ? value : 0;
                divisor *= count;
            }
        }

        return values;
    }

    // The greatest count whose dimensions-th power fits in entries: lookup1_values in spec 9.2.3.
    private static int Lattice(int entries, int dimensions)
    {
        int count = (int)Math.Floor(Math.Pow(entries, 1.0 / dimensions));
        while (Fits(count + 1, dimensions, entries))
        {
            count++;
        }

        while (count > 0 && !Fits(count, dimensions, entries))
        {
            count--;
        }

        return count;
    }

    private static bool Fits(long value, int dimensions, int entries)
    {
        long power = 1;
        for (int i = 0; i < dimensions && power <= entries; i++)
        {
            power *= value;
        }

        return power <= entries;
    }

    // float32_unpack in spec 9.2.2: a 21-bit mantissa, a 10-bit exponent biased by 788, and a sign. Held
    // as a double, since a value past a float's range can still scale a multiplicand of zero.
    private static double Unpack(uint packed)
    {
        double mantissa = packed & 0x1F_FFFF;
        int exponent = (int)((packed >> 21) & 0x3FF);

        return Math.ScaleB((packed & 0x8000_0000) != 0 ? -mantissa : mantissa, exponent - 788);
    }

    // Assigns codewords as the format does (spec 3.2.1): each used entry in order takes the lowest free
    // codeword of its length. A codeword is held with its first bit as the most significant of 32. The
    // code must fill its tree, except a book of one used entry, whose one codeword is a single bit.
    private static uint[] Codewords(byte[] lengths)
    {
        uint[] codes = new uint[lengths.Length];
        if (lengths.Length == 0)
        {
            return codes;
        }

        // available[length] is the lowest free codeword of that length, or 0 for none.
        Span<uint> available = stackalloc uint[33];
        for (int length = 1; length <= lengths[0]; length++)
        {
            available[length] = 1u << (32 - length);
        }

        for (int used = 1; used < lengths.Length; used++)
        {
            int length = lengths[used];
            int shorter = length;
            while (shorter > 0 && available[shorter] == 0)
            {
                shorter--;
            }

            if (shorter == 0)
            {
                throw VorbisClip.Malformed("a codebook with more codewords than its lengths allow");
            }

            uint code = available[shorter];
            available[shorter] = 0;
            codes[used] = code;

            // Taking a codeword shorter than wanted frees the siblings along the rest of its length.
            for (int longer = length; longer > shorter; longer--)
            {
                available[longer] = code + (1u << (32 - longer));
            }
        }

        bool single = lengths.Length == 1;
        if (single ? lengths[0] != 1 : available.ContainsAnyExcept(0u))
        {
            throw VorbisClip.Malformed(single ? $"a codebook whose one codeword is {lengths[0]} bits long" : "a codebook whose codewords leave its tree incomplete");
        }

        return codes;
    }

    private static uint Reverse(uint value)
    {
        value = ((value >> 1) & 0x5555_5555) | ((value & 0x5555_5555) << 1);
        value = ((value >> 2) & 0x3333_3333) | ((value & 0x3333_3333) << 2);
        value = ((value >> 4) & 0x0F0F_0F0F) | ((value & 0x0F0F_0F0F) << 4);
        value = ((value >> 8) & 0x00FF_00FF) | ((value & 0x00FF_00FF) << 8);

        return (value >> 16) | (value << 16);
    }
}
