namespace Capsule.Audio;

// A residue (spec section 8): the fine spectral detail under the floor, coded as vector-quantized
// partitions over up to eight passes. Type 0 interleaves each partition's vectors, type 1 lays them end
// to end, and type 2 codes every channel as one vector, interleaved sample by sample, laid out as type 1.
internal sealed class VorbisResidue
{
    private const int Passes = 8;

    private readonly int _type;
    private readonly int _begin;
    private readonly int _end;
    private readonly int _partitionSize;
    private readonly int _classifications;
    private readonly int _classbook;

    // The book for each classification and pass, at [classification * Passes + pass], -1 for none.
    private readonly short[] _books;

    private VorbisResidue(int type, int begin, int end, int partitionSize, int classifications, int classbook, short[] books)
    {
        _type = type;
        _begin = begin;
        _end = end;
        _partitionSize = partitionSize;
        _classifications = classifications;
        _classbook = classbook;
        _books = books;
    }

    // Reads a residue of type 0, 1 or 2 (spec 8.6.1). Throws InvalidDataException for a malformed one.
    internal static VorbisResidue Read(ref VorbisBits bits, int type, VorbisCodebook[] books)
    {
        int begin = (int)bits.Read(24);
        int end = (int)bits.Read(24);
        int partitionSize = (int)bits.Read(24) + 1;
        int classifications = (int)bits.Read(6) + 1;
        int classbook = (int)bits.Read(8);
        if (classbook >= books.Length || books[classbook].Dimensions == 0)
        {
            throw VorbisClip.Malformed($"a residue naming classbook {classbook} of {books.Length}");
        }

        Span<int> cascades = stackalloc int[classifications];
        for (int i = 0; i < classifications; i++)
        {
            int low = (int)bits.Read(3);
            cascades[i] = bits.ReadFlag() ? ((int)bits.Read(5) << 3) | low : low;
        }

        short[] passBooks = new short[classifications * Passes];
        for (int i = 0; i < passBooks.Length; i++)
        {
            if ((cascades[i / Passes] & (1 << (i % Passes))) == 0)
            {
                passBooks[i] = -1;

                continue;
            }

            // A partition's vectors must tile it exactly, which a book whose dimension divides it does.
            int book = (int)bits.Read(8);
            if (book >= books.Length || books[book].Values.IsEmpty || partitionSize % books[book].Dimensions != 0)
            {
                throw VorbisClip.Malformed($"a residue naming codebook {book}, which cannot code its partitions of {partitionSize}");
            }

            passBooks[i] = (short)book;
        }

        return new VorbisResidue(type, begin, end, partitionSize, classifications, classbook, passBooks);
    }

    // The scratch Decode needs for channels vectors of half spectral lines each.
    internal int ScratchLength(int half, int channels, VorbisCodebook[] books)
    {
        int length = _type == 2 ? half * channels : half;
        int vectors = _type == 2 ? 1 : channels;

        return vectors * ((length / _partitionSize) + books[_classbook].Dimensions);
    }

    // Adds the packet's residue to the spectra of channels (spec 8.6.2), half lines each. decode marks
    // the channels the packet codes. Stops where the packet ends, leaving the rest as decoded so far.
    internal void Decode(ref VorbisBits bits, VorbisCodebook[] books, float[][] spectra, ReadOnlySpan<int> channels, ReadOnlySpan<bool> decode, int half, int[] classes)
    {
        int count = channels.Length;
        int vectors = _type == 2 ? 1 : count;
        int length = _type == 2 ? half * count : half;
        int begin = Math.Min(_begin, length);
        int partitions = (Math.Min(_end, length) - begin) / _partitionSize;
        if (partitions <= 0 || !decode.Contains(true))
        {
            return;
        }

        VorbisCodebook classbook = books[_classbook];
        int perWord = classbook.Dimensions;
        int stride = partitions + perWord;

        for (int pass = 0; pass < Passes; pass++)
        {
            for (int partition = 0; partition < partitions;)
            {
                // Each classword names the classes of the next perWord partitions, first one most significant.
                if (pass == 0)
                {
                    for (int vector = 0; vector < vectors; vector++)
                    {
                        if (_type != 2 && !decode[vector])
                        {
                            continue;
                        }

                        int word = classbook.DecodeEntry(ref bits);
                        if (word < 0)
                        {
                            return;
                        }

                        for (int i = perWord - 1; i >= 0; i--)
                        {
                            classes[(vector * stride) + partition + i] = word % _classifications;
                            word /= _classifications;
                        }
                    }
                }

                for (int i = 0; i < perWord && partition < partitions; i++, partition++)
                {
                    for (int vector = 0; vector < vectors; vector++)
                    {
                        if (_type != 2 && !decode[vector])
                        {
                            continue;
                        }

                        int book = _books[(classes[(vector * stride) + partition] * Passes) + pass];
                        int offset = begin + (partition * _partitionSize);
                        if (book >= 0 && !AddPartition(ref bits, books[book], spectra, channels, vector, offset))
                        {
                            return;
                        }
                    }
                }
            }
        }
    }

    // Adds one partition's vectors at offset of the coded vector. False at the packet's end.
    private bool AddPartition(ref VorbisBits bits, VorbisCodebook book, float[][] spectra, ReadOnlySpan<int> channels, int vector, int offset)
    {
        ReadOnlySpan<float> values = book.Values;
        int dimensions = book.Dimensions;

        if (_type == 0)
        {
            float[] spectrum = spectra[channels[vector]];
            int step = _partitionSize / dimensions;
            for (int j = 0; j < step; j++)
            {
                int at = book.DecodeVector(ref bits);
                if (at < 0)
                {
                    return false;
                }

                for (int k = 0; k < dimensions; k++)
                {
                    spectrum[offset + j + (k * step)] += values[at + k];
                }
            }

            return true;
        }

        if (_type == 1)
        {
            Span<float> partition = spectra[channels[vector]].AsSpan(offset, _partitionSize);
            for (int i = 0; i < partition.Length; i += dimensions)
            {
                int at = book.DecodeVector(ref bits);
                if (at < 0)
                {
                    return false;
                }

                for (int k = 0; k < dimensions; k++)
                {
                    partition[i + k] += values[at + k];
                }
            }

            return true;
        }

        // Type 2: position p of the interleaved vector is line p / count of channel p % count.
        int count = channels.Length;
        int channel = offset % count;
        int line = offset / count;
        for (int i = 0; i < _partitionSize; i += dimensions)
        {
            int at = book.DecodeVector(ref bits);
            if (at < 0)
            {
                return false;
            }

            for (int k = 0; k < dimensions; k++)
            {
                spectra[channels[channel]][line] += values[at + k];
                if (++channel == count)
                {
                    channel = 0;
                    line++;
                }
            }
        }

        return true;
    }
}
