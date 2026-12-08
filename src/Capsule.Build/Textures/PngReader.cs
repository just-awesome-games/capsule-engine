using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Capsule.Build.Textures;

/// <summary>Reads a non-interlaced PNG of any colour type and bit depth as RGBA8 texels, or an <c>r8</c> texture's one channel.</summary>
/// <remarks>Ancillary chunks such as gamma and colour profiles are ignored, and checksums are not checked.</remarks>
internal static class PngReader
{
    // 16384 x 16384.
    private const int MaxSingleChannelTexels = 1 << 28;

    // As many four-byte texels as one array holds.
    private static readonly int MaxRgbaTexels = Array.MaxLength / 4;

    private const string SingleChannelFix = "An r8 texture has one channel. Export it as 8-bit greyscale or indexed colour, not interlaced.";

    // The PNG colour types, numbered as the header stores them.
    private enum ColourType : byte
    {
        Greyscale = 0,
        Rgb = 2,
        Indexed = 3,
        GreyscaleAlpha = 4,
        Rgba = 6,
    }

    // The PNG row filters, numbered as the byte that starts each row.
    private enum RowFilter : byte
    {
        None,
        Sub,
        Up,
        Average,
        Paeth,
    }

    /// <summary>The texels of <paramref name="png"/> as RGBA8, four bytes a texel.</summary>
    /// <remarks>
    /// Sub-byte greyscale scales up to the whole byte range, 16-bit samples keep their high byte, and a
    /// palette or transparency chunk is applied.
    /// </remarks>
    /// <exception cref="FormatException">The file is no PNG, or a damaged or interlaced one.</exception>
    internal static Texels Rgba(byte[] png) => Read(png, singleChannel: false);

    /// <summary>The values of <paramref name="png"/>, one byte a texel: an 8-bit greyscale PNG's values, or an indexed PNG's raw palette indices.</summary>
    /// <remarks>The palette is only an editor's preview and is never applied. Two entries of one colour stay two values.</remarks>
    /// <exception cref="FormatException">The file is no PNG, or a PNG of a kind with no single channel.</exception>
    internal static Texels SingleChannel(byte[] png) => Read(png, singleChannel: true);

    /// <summary>The PNG Paeth predictor: whichever of the three neighbours is nearest their gradient estimate.</summary>
    internal static int Paeth(int left, int up, int corner)
    {
        int estimate = left + up - corner;
        int toLeft = Math.Abs(estimate - left);
        int toUp = Math.Abs(estimate - up);
        int toCorner = Math.Abs(estimate - corner);

        return toLeft <= toUp && toLeft <= toCorner ? left : toUp <= toCorner ? up : corner;
    }

    private static Texels Read(byte[] png, bool singleChannel)
    {
        if (!png.AsSpan().StartsWith(PngWriter.Signature))
        {
            throw new FormatException("is not a PNG. Export it as a PNG.");
        }

        int at = PngWriter.Signature.Length;
        if (!NextChunk(png, ref at, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> data) || !type.SequenceEqual("IHDR"u8))
        {
            throw new FormatException("is a PNG with no header. Export it again.");
        }

        Header header = ReadHeader(data, singleChannel);
        byte[]? palette = null;
        int[]? transparent = null;
        using MemoryStream compressed = new();

        while (NextChunk(png, ref at, out type, out data) && !type.SequenceEqual("IEND"u8))
        {
            if (type.SequenceEqual("IDAT"u8))
            {
                compressed.Write(data);
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                // An r8 texture keeps the raw indices, and never reads the palette or its alphas.
                palette = singleChannel ? null : ReadPalette(data);
            }
            else if (type.SequenceEqual("tRNS"u8) && !singleChannel)
            {
                if (header.Colour == ColourType.Indexed && palette is not null)
                {
                    for (int i = 0; i < Math.Min(data.Length, 256); i++)
                    {
                        palette[(i * 4) + 3] = data[i];
                    }
                }
                else if (header.Colour is ColourType.Greyscale or ColourType.Rgb)
                {
                    transparent = ReadTransparentColour(data, header);
                }
            }
            else if ((type[0] & 0x20) == 0)
            {
                // An upper-case first letter marks a chunk the image cannot be read without.
                throw new FormatException($"is a PNG with the chunk '{Encoding.ASCII.GetString(type)}', which the build cannot read. Export it again as a plain PNG.");
            }
        }

        if (header.Colour == ColourType.Indexed && palette is null && !singleChannel)
        {
            throw new FormatException("is an indexed PNG with no palette. Export it again.");
        }

        compressed.Position = 0;

        return ReadRows(compressed, header, singleChannel ? 1 : 4, palette, transparent);
    }

    // Steps past the chunk at `at`: its data's length, its four-letter type, its data and a checksum.
    // False once fewer bytes remain than a chunk's length and type.
    private static bool NextChunk(byte[] png, ref int at, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> data)
    {
        type = default;
        data = default;
        if (at + 8 > png.Length)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
        if (length < 0 || at + 12 + (long)length > png.Length)
        {
            throw new FormatException("is a truncated PNG. Export it again.");
        }

        type = png.AsSpan(at + 4, 4);
        data = png.AsSpan(at + 8, length);
        at += 12 + length;

        return true;
    }

    private static Header ReadHeader(ReadOnlySpan<byte> data, bool singleChannel)
    {
        if (data.Length != 13)
        {
            throw new FormatException("is a PNG with a damaged header. Export it again.");
        }

        Header header = new(BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]), data[8], (ColourType)data[9]);
        CheckColourTypeAndDepth(header, singleChannel);

        // The compression, filter and interlace methods. The format defines only method 0 of the first two.
        if (data[10] != 0 || data[11] != 0)
        {
            throw new FormatException("is a PNG with a compression or filter method the format does not define. Export it again.");
        }

        if (data[12] != 0)
        {
            throw new FormatException($"is an interlaced PNG. {(singleChannel ? SingleChannelFix : "Export it again as a PNG, not interlaced.")}");
        }

        if (header.Width <= 0 || header.Height <= 0)
        {
            throw new FormatException("is a PNG with no texels. Export the texture with at least one texel.");
        }

        int limit = singleChannel ? MaxSingleChannelTexels : MaxRgbaTexels;
        if ((long)header.Width * header.Height > limit)
        {
            throw new FormatException($"is a PNG of {header.Width}x{header.Height} texels, more than the {limit} {(singleChannel ? "an r8 texture" : "a texture")} holds. Scale it down or split it.");
        }

        return header;
    }

    private static void CheckColourTypeAndDepth(Header header, bool singleChannel)
    {
        (ColourType colour, int depth) = (header.Colour, header.Depth);
        if (singleChannel)
        {
            bool greyscale = colour == ColourType.Greyscale && depth == 8;
            bool indexed = colour == ColourType.Indexed && depth is 1 or 2 or 4 or 8;
            if (!greyscale && !indexed)
            {
                throw new FormatException($"is a PNG of colour type {(byte)colour} at bit depth {depth}. {SingleChannelFix}");
            }

            return;
        }

        bool defined = colour switch
        {
            ColourType.Greyscale => depth is 1 or 2 or 4 or 8 or 16,
            ColourType.Indexed => depth is 1 or 2 or 4 or 8,
            ColourType.Rgb or ColourType.GreyscaleAlpha or ColourType.Rgba => depth is 8 or 16,
            _ => false,
        };
        if (!defined)
        {
            throw new FormatException($"is a PNG of colour type {(byte)colour} at bit depth {depth}, which the PNG format does not define. Export it again.");
        }
    }

    // Each entry as red, green, blue and an opaque alpha that a tRNS chunk may lower. An index past the
    // last entry reads transparent black.
    private static byte[] ReadPalette(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length % 3 != 0 || data.Length > 256 * 3)
        {
            throw new FormatException("is a PNG with a damaged palette. Export it again.");
        }

        byte[] palette = new byte[256 * 4];
        for (int i = 0; i < data.Length / 3; i++)
        {
            data.Slice(i * 3, 3).CopyTo(palette.AsSpan(i * 4));
            palette[(i * 4) + 3] = 255;
        }

        return palette;
    }

    // The samples of the one colour a greyscale or RGB file marks transparent, or null when the chunk is
    // too short. Each sample is stored in two bytes, and one of eight bits or fewer is the low byte.
    private static int[]? ReadTransparentColour(ReadOnlySpan<byte> data, Header header)
    {
        if (data.Length < header.Samples * 2)
        {
            return null;
        }

        int[] colour = new int[header.Samples];
        for (int i = 0; i < colour.Length; i++)
        {
            int sample = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]);
            colour[i] = header.Depth == 16 ? sample : sample & 0xFF;
        }

        return colour;
    }

    // Inflates the image data a row at a time, reverses each row's filter against the row above, and
    // writes the row's samples as texels of `channels` bytes.
    private static Texels ReadRows(Stream compressed, Header header, int channels, byte[]? palette, int[]? transparent)
    {
        // The size is widened first, because a row of 16-bit RGBA texels at the texel limit holds about 2^35 bits.
        long rowBytes = (((long)header.Width * header.Depth * header.Samples) + 7) / 8;
        if (rowBytes >= Array.MaxLength)
        {
            throw new FormatException($"is a PNG of {header.Width}x{header.Height} texels, a row wider than a texture holds. Scale it down or split it.");
        }

        // A filter predicts each byte from the byte one texel to its left, or one byte back when a texel is
        // smaller.
        int texelBytes = Math.Max(1, header.Depth * header.Samples / 8);
        byte[] texels = new byte[header.Width * header.Height * channels];

        // Each line is a row's filter byte, then the row. The line above the first is zeros.
        byte[] line = new byte[rowBytes + 1];
        byte[] above = new byte[rowBytes + 1];
        using ZLibStream inflate = new(compressed, CompressionMode.Decompress);
        for (int y = 0; y < header.Height; y++)
        {
            try
            {
                inflate.ReadExactly(line);
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
            {
                throw new FormatException($"is a PNG whose image data is damaged: {ex.Message.TrimEnd('.')}. Export it again.", ex);
            }

            Span<byte> row = line.AsSpan(1);
            Unfilter((RowFilter)line[0], row, above.AsSpan(1), texelBytes);

            Span<byte> target = texels.AsSpan(y * header.Width * channels, header.Width * channels);
            if (header.Depth == 8 && header.Samples == channels)
            {
                // 8-bit RGBA, 8-bit greyscale or 8-bit indices into one channel: the row is already its texels.
                row.CopyTo(target);
            }
            else if (channels == 1)
            {
                for (int x = 0; x < header.Width; x++)
                {
                    target[x] = (byte)Sample(row, x, header.Depth);
                }
            }
            else
            {
                Expand(row, header, palette, transparent, target);
            }

            (line, above) = (above, line);
        }

        return new Texels(texels, header.Width, header.Height, channels);
    }

    // Each byte is stored as its difference from the filter's prediction. A neighbour past the image's left
    // or top edge reads 0.
    private static void Unfilter(RowFilter filter, Span<byte> row, ReadOnlySpan<byte> above, int texelBytes)
    {
        switch (filter)
        {
            case RowFilter.None:
                break;
            case RowFilter.Sub:
                for (int i = texelBytes; i < row.Length; i++)
                {
                    row[i] += row[i - texelBytes];
                }

                break;
            case RowFilter.Up:
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] += above[i];
                }

                break;
            case RowFilter.Average:
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] += (byte)((Left(row, i, texelBytes) + above[i]) / 2);
                }

                break;
            case RowFilter.Paeth:
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] += (byte)Paeth(Left(row, i, texelBytes), above[i], Left(above, i, texelBytes));
                }

                break;
            default:
                throw new FormatException($"is a PNG with the unknown row filter {(byte)filter}. Export it again.");
        }
    }

    private static int Left(ReadOnlySpan<byte> row, int i, int texelBytes) => i >= texelBytes ? row[i - texelBytes] : 0;

    // Writes a row of samples as RGBA8. Grey repeats in red, green and blue, an index reads its palette
    // entry, and a texel with no alpha sample is opaque unless it is the file's transparent colour.
    private static void Expand(ReadOnlySpan<byte> row, Header header, ReadOnlySpan<byte> palette, int[]? transparent, Span<byte> texels)
    {
        int depth = header.Depth;
        for (int x = 0; x < header.Width; x++)
        {
            Span<byte> texel = texels.Slice(x * 4, 4);
            int first = x * header.Samples;
            switch (header.Colour)
            {
                case ColourType.Indexed:
                    palette.Slice(Sample(row, first, depth) * 4, 4).CopyTo(texel);
                    break;
                case ColourType.Greyscale:
                    int grey = Sample(row, first, depth);
                    texel.Fill(ToByte(grey, depth));
                    texel[3] = transparent is [int key] && grey == key ? (byte)0 : (byte)255;
                    break;
                case ColourType.GreyscaleAlpha:
                    texel.Fill(ToByte(Sample(row, first, depth), depth));
                    texel[3] = ToByte(Sample(row, first + 1, depth), depth);
                    break;
                case ColourType.Rgb:
                    int red = Sample(row, first, depth);
                    int green = Sample(row, first + 1, depth);
                    int blue = Sample(row, first + 2, depth);
                    (texel[0], texel[1], texel[2]) = (ToByte(red, depth), ToByte(green, depth), ToByte(blue, depth));
                    texel[3] = transparent is [int r, int g, int b] && red == r && green == g && blue == b ? (byte)0 : (byte)255;
                    break;
                default:
                    for (int channel = 0; channel < 4; channel++)
                    {
                        texel[channel] = ToByte(Sample(row, first + channel, depth), depth);
                    }

                    break;
            }
        }
    }

    // The sample at `index` along a row. Samples narrower than a byte are packed from each byte's high
    // bits, and a 16-bit sample is big-endian.
    private static int Sample(ReadOnlySpan<byte> row, int index, int depth)
    {
        if (depth == 8)
        {
            return row[index];
        }

        if (depth == 16)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(row[(index * 2)..]);
        }

        int bit = index * depth;
        return (row[bit / 8] >> (8 - depth - (bit % 8))) & ((1 << depth) - 1);
    }

    // A narrower sample spreads over the byte's whole range, and a 16-bit one keeps its high byte.
    private static byte ToByte(int sample, int depth) => depth switch
    {
        8 => (byte)sample,
        16 => (byte)(sample >> 8),
        _ => (byte)(sample * 255 / ((1 << depth) - 1)),
    };

    // The image's size in texels, the bits a sample holds, and how a texel's samples are stored.
    private readonly record struct Header(int Width, int Height, int Depth, ColourType Colour)
    {
        // The samples one texel stores.
        internal int Samples => Colour switch
        {
            ColourType.Rgb => 3,
            ColourType.GreyscaleAlpha => 2,
            ColourType.Rgba => 4,
            _ => 1,
        };
    }
}
