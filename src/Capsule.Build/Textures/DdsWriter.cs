using System.Buffers.Binary;
using Capsule.Assets;

namespace Capsule.Build.Textures;

/// <summary>Writes a texture as the DDS file the runtime loads for a BC7 page: one level of premultiplied BC7 blocks.</summary>
internal static class DdsWriter
{
    // The magic, the 124-byte header and its 20-byte DX10 extension.
    private const int HeaderBytes = 4 + 124 + 20;

    /// <summary>Writes straight RGBA <paramref name="texels"/> to <paramref name="file"/> as BC7, premultiplied as the runtime premultiplies a PNG.</summary>
    /// <remarks>A dimension short of a whole block repeats its last texel to the next one. The bytes of <paramref name="texels"/> may be overwritten.</remarks>
    internal static void WriteBc7(Texels texels, Stream file, int parallelism = 0)
    {
        int width = (texels.Width + 3) & ~3;
        int height = (texels.Height + 3) & ~3;
        byte[] padded = Padded(texels, width, height);
        PremultipliedAlpha.Apply(padded);
        byte[] blocks = Bc7Encoder.Encode(padded, width, height, parallelism);

        Span<byte> header = stackalloc byte[HeaderBytes];
        header.Clear();
        "DDS "u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 124);
        // Caps, height, width, pixel format and linear size are set.
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], height);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], blocks.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], 1); // One level.
        // The pixel format: its size, then a four-character code naming the DX10 extension.
        BinaryPrimitives.WriteInt32LittleEndian(header[76..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(header[80..], 0x4);
        "DX10"u8.CopyTo(header[84..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[108..], 0x1000); // A texture.
        // DXGI_FORMAT_BC7_UNORM, a 2D texture of one layer, its alpha premultiplied.
        BinaryPrimitives.WriteInt32LittleEndian(header[128..], 98);
        BinaryPrimitives.WriteInt32LittleEndian(header[132..], 3);
        BinaryPrimitives.WriteInt32LittleEndian(header[140..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[144..], 2);

        file.Write(header);
        file.Write(blocks);
    }

    // The texels with their last column and row repeated out to width and height.
    private static byte[] Padded(Texels texels, int width, int height)
    {
        if (width == texels.Width && height == texels.Height)
        {
            return texels.Data;
        }

        byte[] padded = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> line = texels.Data.AsSpan(Math.Min(y, texels.Height - 1) * texels.Width * 4, texels.Width * 4);
            Span<byte> target = padded.AsSpan(y * width * 4, width * 4);
            line.CopyTo(target);
            for (int x = texels.Width; x < width; x++)
            {
                line[^4..].CopyTo(target.Slice(x * 4, 4));
            }
        }

        return padded;
    }
}
