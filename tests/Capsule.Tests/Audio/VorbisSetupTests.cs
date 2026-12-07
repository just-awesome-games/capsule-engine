using Capsule.Audio;

namespace Capsule.Tests.Audio;

// How the setup header's codebooks and floors are read, and what the reading refuses.
public sealed class VorbisSetupTests
{
    // A code must fill its binary tree, or bits would reach no codeword. The one exception is a book of
    // one used entry, whose codeword is a single bit.
    [Theory]
    [InlineData(new[] { 1, 2, 2 }, null)]
    [InlineData(new[] { 1 }, null)]
    [InlineData(new[] { 1, 2 }, "leave its tree incomplete")]
    [InlineData(new[] { 3 }, "one codeword is 3 bits long")]
    public void ACodebooksCodewordLengths_MustFillItsTree(int[] lengths, string? defect)
    {
        VorbisBitWriter book = Book(lengths);

        if (defect is null)
        {
            Assert.Equal(1, Read(book).Dimensions);
        }
        else
        {
            InvalidDataException refused = Assert.Throws<InvalidDataException>(() => Read(book));
            Assert.Contains(defect, refused.Message, StringComparison.Ordinal);
        }
    }

    // A value is computed wider than a float, then stored as one. A delta of 2^130 times a multiplicand
    // of zero is zero, and a value past a float's range is refused rather than stored as infinity.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void ACodebooksValues_AreComputedWideAndStoredOnlyWhenTheyFit(int multiplicand, bool fits)
    {
        VorbisBitWriter book = Book([1, 1], lookup: 2);
        book.Write(0, 32);
        book.Write((918 << 21) | 1, 32);
        book.Write(0, 4 + 1);
        book.Write(0, 1);
        book.Write(multiplicand, 1);

        if (fits)
        {
            Assert.Equal([0f, 0f], Read(book).Values.ToArray());
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => Read(book));
        }
    }

    // Vorbis I caps a floor 1 at 65 points, the two fixed ones included. A floor at the cap decodes.
    [Fact]
    public void AFloorAtTheSpecLimit_DecodesEveryPoint()
    {
        VorbisBitWriter setup = new();
        setup.Write(9, 5);
        for (int i = 0; i < 9; i++)
        {
            setup.Write(0, 4);
        }

        // One class of seven dimensions with no subclass books, then multiplier 1, eight range bits and
        // a distinct x for every point.
        setup.Write(7 - 1, 3);
        setup.Write(0, 2);
        setup.Write(0, 8);
        setup.Write(0, 2);
        setup.Write(8, 4);
        for (int x = 2; x < 2 + 63; x++)
        {
            setup.Write(x, 8);
        }

        byte[] setupBytes = setup.ToArray();
        VorbisBits setupBits = new(setupBytes, 0, setupBytes.Length - 8);
        VorbisFloor floor = VorbisFloor.Read(ref setupBits, books: 0);

        VorbisBitWriter audio = new();
        audio.Write(1, 1);
        audio.Write(10, 8);
        audio.Write(20, 8);
        byte[] audioBytes = audio.ToArray();
        VorbisBits audioBits = new(audioBytes, 0, audioBytes.Length - 8);
        int[] y = new int[VorbisFloor.MaxPoints];

        Assert.True(floor.Decode(ref audioBits, [], y));

        float[] spectrum = new float[256];
        Array.Fill(spectrum, 1f);
        floor.Apply(y, new bool[VorbisFloor.MaxPoints], spectrum);
        Assert.All(spectrum, static line => Assert.True(line > 0f));
    }

    // A peek reads eight bytes from the packet's last one. A reader needs Slack bytes past the packet in
    // its array, and a packet without them is refused when the reader is made, not at the last peek.
    [Theory]
    [InlineData(7, true)]
    [InlineData(6, false)]
    public void ABitReader_NeedsSlackPastItsPacket(int slack, bool accepted)
    {
        byte[] data = new byte[4 + slack];

        if (accepted)
        {
            VorbisBits bits = new(data, 0, 4);
            bits.Skip(31);
            Assert.Equal(0UL, bits.Peek());
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new VorbisBits(data, 0, 4).Remaining);
        }
    }

    // A codebook of one dimension whose used entries have these codeword lengths, up to its lookup type.
    private static VorbisBitWriter Book(int[] lengths, int lookup = 0)
    {
        VorbisBitWriter book = new();
        book.Write(0x564342, 24);
        book.Write(1, 16);
        book.Write(lengths.Length, 24);
        book.Write(0, 1 + 1);
        foreach (int length in lengths)
        {
            book.Write(length - 1, 5);
        }

        book.Write(lookup, 4);

        return book;
    }

    private static VorbisCodebook Read(VorbisBitWriter book)
    {
        byte[] bytes = book.ToArray();
        VorbisBits bits = new(bytes, 0, bytes.Length - 8);

        return VorbisCodebook.Read(ref bits);
    }
}
