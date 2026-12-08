using System.Buffers.Binary;
using System.IO.Compression;
using Capsule.Build.Textures;
using Capsule.Runtime.Assets;

namespace Capsule.Tests.Build;

/// <summary>
/// The build's PNG reader against files of known texels through every row filter, colour type and bit
/// depth, its refusals, and an r8 texture's values surviving the build and the runtime's decode unchanged.
/// </summary>
public sealed class PngReaderTests
{
    private const int Width = 13;

    // Every row filter, twice over.
    private const int Height = 10;

    // Sub-byte greyscale spreads over the byte range and a 16-bit sample keeps its high byte. A tRNS
    // chunk names the first texel's colour transparent, compared at the file's own bit depth, or gives
    // the first half of a palette its alphas. The 16-bit RGBA file filters across eight-byte texels.
    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(0, 2, false)]
    [InlineData(0, 4, true)]
    [InlineData(0, 8, false)]
    [InlineData(0, 16, true)]
    [InlineData(2, 8, true)]
    [InlineData(2, 16, true)]
    [InlineData(3, 1, false)]
    [InlineData(3, 2, false)]
    [InlineData(3, 4, true)]
    [InlineData(3, 8, true)]
    [InlineData(4, 8, false)]
    [InlineData(4, 16, false)]
    [InlineData(6, 8, false)]
    [InlineData(6, 16, false)]
    public void Rgba_DecodesEveryColourTypeAndDepthThroughEveryFilter(byte colour, byte depth, bool transparency)
    {
        int samples = colour switch
        {
            2 => 3,
            4 => 2,
            6 => 4,
            _ => 1,
        };
        int sampleBytes = depth == 16 ? 2 : 1;
        int texelBytes = samples * sampleBytes;
        byte[] values = Values(depth, samples);
        byte[]? palette = colour == 3 ? [.. Enumerable.Range(0, (1 << depth) * 3).Select(static i => (byte)((i * 97) + 13))] : null;
        byte[]? alphas = !transparency ? null
            : colour == 3 ? [.. Enumerable.Range(0, (1 << depth) / 2).Select(static i => (byte)(i * 37))]
            : [.. Enumerable.Range(0, samples * 2).Select(i => depth == 16 ? values[i] : i % 2 == 0 ? (byte)0 : values[i / 2])];

        Texels read = PngReader.Rgba(Png(values, colour, depth, palette, samples, alphas));

        byte[] expected = new byte[Width * Height * 4];
        for (int t = 0; t < Width * Height; t++)
        {
            int at = t * texelBytes;
            byte Scaled(int sample) => depth == 16 ? values[at + (sample * 2)] : (byte)(values[at + sample] * (255 / ((1 << depth) - 1)));
            bool keyed = alphas is not null && values.AsSpan(at, texelBytes).SequenceEqual(values.AsSpan(0, texelBytes));
            int index = values[at];
            byte[] rgba = colour switch
            {
                0 => [Scaled(0), Scaled(0), Scaled(0), keyed ? (byte)0 : (byte)255],
                2 => [Scaled(0), Scaled(1), Scaled(2), keyed ? (byte)0 : (byte)255],
                3 => [.. palette!.AsSpan(index * 3, 3), index < (alphas?.Length ?? 0) ? alphas![index] : (byte)255],
                4 => [Scaled(0), Scaled(0), Scaled(0), Scaled(1)],
                _ => [Scaled(0), Scaled(1), Scaled(2), Scaled(3)],
            };
            rgba.CopyTo(expected, t * 4);
        }

        Assert.Equal((Width, Height, 4), (read.Width, read.Height, read.Channels));
        Assert.Equal(expected, read.Data);

        // The first texel is transparent exactly when the file names it so, and the check above is not vacuous.
        Assert.Equal(transparency, read.Data[3] == 0);
    }

    // Every palette entry is one colour, and the indices stay distinct.
    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(3, 4)]
    [InlineData(3, 8)]
    [InlineData(0, 8)]
    public void SingleChannel_ReadsGreyValuesOrRawPaletteIndicesThroughEveryFilter(byte colour, byte depth)
    {
        byte[] values = Values(depth);

        Texels read = PngReader.SingleChannel(Png(values, colour, depth, colour == 3 ? new byte[(1 << depth) * 3] : null));

        Assert.Equal((Width, Height, 1), (read.Width, read.Height, read.Channels));
        Assert.Equal(values, read.Data);
    }

    // A defect of the file is reported against it, and not a crash of the build.
    [Theory]
    [InlineData("not a PNG", false, "is not a PNG. Export it as a PNG.")]
    [InlineData("truncated", false, "is a truncated PNG. Export it again.")]
    [InlineData("damaged header", true, "is a PNG with a damaged header. Export it again.")]
    [InlineData("interlaced", false, "is an interlaced PNG. Export it again as a PNG, not interlaced.")]
    [InlineData("interlaced", true, "is an interlaced PNG. An r8 texture has one channel. Export it as 8-bit greyscale or indexed colour, not interlaced.")]
    [InlineData("damaged data", false, "is a PNG whose image data is damaged: ")]
    [InlineData("short data", true, "is a PNG whose image data is damaged: ")]
    [InlineData("unknown filter", false, "is a PNG with the unknown row filter 5. Export it again.")]
    [InlineData("rgb at 4 bits", false, "is a PNG of colour type 2 at bit depth 4, which the PNG format does not define. Export it again.")]
    [InlineData("indexed without a palette", false, "is an indexed PNG with no palette. Export it again.")]
    [InlineData("empty palette", false, "is a PNG with a damaged palette. Export it again.")]
    [InlineData("unknown method", false, "is a PNG with a compression or filter method the format does not define. Export it again.")]
    [InlineData("unknown critical chunk", true, "is a PNG with the chunk 'CgBI', which the build cannot read. Export it again as a plain PNG.")]
    [InlineData("rgb", true, "is a PNG of colour type 2 at bit depth 8. An r8 texture has one channel. Export it as 8-bit greyscale or indexed colour, not interlaced.")]
    public void ADefectiveFile_IsRefusedNamingTheDefectAndTheFix(string defect, bool singleChannel, string message)
    {
        byte[] grey = Png(Values(8), 0, 8, null);
        byte[] png = defect switch
        {
            "not a PNG" => "GIF89a"u8.ToArray(),
            "truncated" => grey[..^20],
            "damaged header" => Assemble([], palette: null, transparency: null, raw: null),
            "interlaced" => [.. grey[..28], 1, .. grey[29..]],

            // The zlib header's compression method is one no stream uses.
            "damaged data" => [.. grey[..41], 0, .. grey[42..]],
            "short data" => Assemble(Header(2, 1, 8, 0), null, null, [0, 0]),
            "unknown filter" => Assemble(Header(1, 1, 8, 0), null, null, [5, 0]),
            "rgb at 4 bits" => Assemble(Header(1, 1, 4, 2), null, null, [0, 0, 0]),
            "indexed without a palette" => Assemble(Header(1, 1, 8, 3), null, null, [0, 0]),
            "empty palette" => Assemble(Header(1, 1, 8, 3), [], null, [0, 0]),
            "unknown method" => Assemble([.. Header(1, 1, 8, 0)[..10], 1, 0, 0], null, null, [0, 0]),
            "unknown critical chunk" => [.. grey[..^12], .. Chunk("CgBI"u8), .. grey[^12..]],
            "rgb" => Assemble(Header(1, 1, 8, 2), null, null, [0, 0, 0, 0]),
            _ => throw new ArgumentOutOfRangeException(nameof(defect), defect, "No such defect."),
        };

        FormatException error = Assert.Throws<FormatException>(() => singleChannel ? PngReader.SingleChannel(png) : PngReader.Rgba(png));

        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    // A header whose texel count overflows a buffer is a defect of the file, not a crash of the build.
    // An r8 texture holds 2^28 texels, and an RGBA one what a byte array holds at four bytes a texel.
    // The widest header the texel limit allows, one row of 2^28 eight-bit texels, sizes its row without
    // overflowing, and the missing data is then the defect reported.
    [Theory]
    [InlineData(46341, 46341, true, "46341x46341")]
    [InlineData(1 << 28, 1, true, null)]
    [InlineData(23171, 23171, false, "23171x23171")]
    public void AnOversizedOrWidestAllowedHeader_IsRefusedAsAFormatDefect(int width, int height, bool singleChannel, string? named)
    {
        byte[] png = Assemble(Header(width, height, 8, 0), palette: null, transparency: null, raw: null);

        FormatException error = Assert.Throws<FormatException>(() => singleChannel ? PngReader.SingleChannel(png) : PngReader.Rgba(png));

        Assert.Contains(named ?? string.Empty, error.Message, StringComparison.Ordinal);
    }

    // The runtime reads the shipped file as one channel with no premultiply. Every value lands as
    // the author's index.
    [Fact]
    public void AnR8Texture_DecodesAtRunTimeToItsExactValues()
    {
        using ToolWorkspace workspace = new();
        byte[] values = Values(4);
        workspace.Write("Assets/mask.png", Png(values, colour: 3, depth: 4, palette: new byte[16 * 3]));
        workspace.Write("Assets/mask.png.config.json", """{ "format": "r8" }""");
        workspace.Succeed();

        using FileStream shipped = File.OpenRead(Path.Combine(workspace.Root, ToolWorkspace.Out, "assets", "mask.png"));
        using DecodedTexture decoded = TextureDecoder.Decode(shipped, "mask", singleChannel: true);

        Assert.Equal((Width, Height, 1), (decoded.Width, decoded.Height, decoded.BytesPerTexel));
        Assert.Equal(values, decoded.Texels.ToArray());
    }

    // Samples that fill the depth's range and vary along and across rows, channels to a texel. A
    // 16-bit sample is two bytes, high first. Every filter sees non-zero left, up and corner neighbours.
    internal static byte[] Values(int depth, int channels = 1) =>
        [.. Enumerable.Range(0, Width * Height * channels * (depth == 16 ? 2 : 1)).Select(i => (byte)(((i * 7) + (i / Width * 3)) % (1 << Math.Min(depth, 8))))];

    // A Width by Height PNG whose row y is written with filter y % 5. Values are samples as Values
    // lays them out, channels to a texel. Transparency is a tRNS chunk's data.
    internal static byte[] Png(byte[] values, byte colour, byte depth, byte[]? palette, int channels = 1, byte[]? transparency = null)
    {
        int stride = ((Width * depth * channels) + 7) / 8;
        int texelBytes = Math.Max(1, depth * channels / 8);
        using MemoryStream raw = new();
        byte[] previous = new byte[stride];
        for (int y = 0; y < Height; y++)
        {
            byte[] row = new byte[stride];
            if (depth == 16)
            {
                values.AsSpan(y * stride, stride).CopyTo(row);
            }
            else
            {
                for (int x = 0; x < Width * channels; x++)
                {
                    int bit = x * depth;
                    row[bit / 8] |= (byte)(values[(y * Width * channels) + x] << (8 - depth - (bit % 8)));
                }
            }

            byte filter = (byte)(y % 5);
            raw.WriteByte(filter);
            for (int i = 0; i < stride; i++)
            {
                int left = i >= texelBytes ? row[i - texelBytes] : 0;
                int up = previous[i];
                int corner = i >= texelBytes ? previous[i - texelBytes] : 0;
                int predicted = filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => PngReader.Paeth(left, up, corner),
                    _ => 0,
                };
                raw.WriteByte((byte)(row[i] - predicted));
            }

            previous = row;
        }

        return Assemble(Header(Width, Height, depth, colour), palette, transparency, raw.ToArray());
    }

    // The chunks of a PNG holding raw, its filtered rows, as one compressed IDAT chunk. No IDAT
    // chunk is written when raw is null.
    private static byte[] Assemble(byte[] header, byte[]? palette, byte[]? transparency, byte[]? raw)
    {
        using MemoryStream png = new();
        png.Write(PngWriter.Signature);
        PngWriter.Chunk(png, "IHDR"u8, header);
        if (palette is not null)
        {
            PngWriter.Chunk(png, "PLTE"u8, palette);
        }

        if (transparency is not null)
        {
            PngWriter.Chunk(png, "tRNS"u8, transparency);
        }

        if (raw is not null)
        {
            using MemoryStream compressed = new();
            using (ZLibStream deflate = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(raw);
            }

            PngWriter.Chunk(png, "IDAT"u8, compressed.ToArray());
        }

        PngWriter.Chunk(png, "IEND"u8, []);

        return png.ToArray();
    }

    // One empty chunk of type, as the file holds it.
    private static byte[] Chunk(ReadOnlySpan<byte> type)
    {
        using MemoryStream chunk = new();
        PngWriter.Chunk(chunk, type, []);

        return chunk.ToArray();
    }

    // An IHDR body: the size, the bit depth and colour type, and no interlace.
    private static byte[] Header(int width, int height, byte depth, byte colour)
    {
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = depth;
        header[9] = colour;

        return header;
    }
}
