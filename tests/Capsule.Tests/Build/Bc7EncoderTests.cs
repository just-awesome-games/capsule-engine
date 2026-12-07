using Capsule.Assets;
using Capsule.Build.Textures;

namespace Capsule.Tests.Build;

/// <summary>
/// The build's BC7 encoder against the premultiplied contract the sprite shader blends by, read back
/// through a mode 6 decoder written from the format's specification.
/// </summary>
public sealed class Bc7EncoderTests
{
    private static readonly int[] Weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    // A texel brighter than its alpha adds light where the art has none, a clear texel holding anything
    // draws a faint halo, and an opaque block losing alpha shows what is behind it. Blocks of every kind:
    // opaque, holding clear texels, soft, and noise of every alpha.
    [Fact]
    public void EveryTexel_DecodesNoBrighterThanItsAlpha_ClearTexelsClear_AndOpaqueBlocksOpaque()
    {
        const int Size = 64;
        byte[] source = new byte[Size * Size * 4];
        Random random = new(20261130);
        random.NextBytes(source);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int at = ((y * Size) + x) * 4;
                int band = y / 16;
                source[at + 3] = band switch
                {
                    0 => 255,
                    1 => (byte)(x % 3 == 0 ? 0 : source[at + 3]),
                    2 => (byte)(x * 4),
                    _ => source[at + 3],
                };
            }
        }

        PremultipliedAlpha.Apply(source);
        byte[] decoded = Decode(Bc7Encoder.Encode(source, Size, Size), Size, Size);

        for (int texel = 0; texel < Size * Size; texel++)
        {
            int at = texel * 4;
            byte alpha = decoded[at + 3];
            Assert.True(decoded[at] <= alpha && decoded[at + 1] <= alpha && decoded[at + 2] <= alpha, $"Texel {texel} decodes brighter than its alpha.");
            if (source[at + 3] == 0)
            {
                Assert.Equal(new byte[4], decoded[at..(at + 4)]);
            }

            if (texel < Size * 16)
            {
                Assert.Equal(255, alpha);
            }
        }
    }

    // Painted art is smooth at the scale of a block, and a gradient of three independent channels is a
    // hard case of it for one pair of endpoints. It still decodes above 40 dB, and the same texels
    // encode to the same blocks on every run.
    [Fact]
    public void ASmoothTexture_DecodesCloseToItsSource_AndTheSameEveryRun()
    {
        const int Size = 64;
        byte[] source = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int at = ((y * Size) + x) * 4;
                source[at] = (byte)(x * 4);
                source[at + 1] = (byte)(y * 4);
                source[at + 2] = (byte)(128 + ((x - y) / 2));
                source[at + 3] = 255;
            }
        }

        byte[] blocks = Bc7Encoder.Encode(source, Size, Size);
        byte[] decoded = Decode(blocks, Size, Size);

        double squared = 0;
        for (int i = 0; i < source.Length; i++)
        {
            squared += (source[i] - decoded[i]) * (source[i] - decoded[i]);
        }

        double psnr = 10 * Math.Log10(255.0 * 255.0 / (squared / source.Length));
        Assert.True(psnr > 40, $"The gradient decodes at {psnr:F1} dB.");
        Assert.Equal(blocks, Bc7Encoder.Encode(source, Size, Size));
    }

    // Two colours whose channels sum the same sit square to an axis through (1, 1, 1, 1). Mode 6 holds
    // both exactly, and a fit that misses the axis would flatten them into one.
    [Fact]
    public void TwoColoursOfOneChannelSum_KeepTheirOwnColours()
    {
        byte[] source = new byte[4 * 4 * 4];
        for (int texel = 0; texel < 16; texel++)
        {
            byte[] colour = texel % 4 < 2 ? [239, 17, 1, 255] : [17, 239, 1, 255];
            colour.CopyTo(source, texel * 4);
        }

        byte[] decoded = Decode(Bc7Encoder.Encode(source, 4, 4), 4, 4);

        Assert.Equal(source, decoded);
    }

    // The encoder splits block rows across threads, and one thread makes the same bytes. Noise of every alpha, with
    // opaque rows and clear texels.
    [Fact]
    public void EncodingOnOneThread_MatchesTheDefaultParallelism()
    {
        const int Size = 64;
        byte[] texels = new byte[Size * Size * 4];
        new Random(20261206).NextBytes(texels);
        for (int texel = 0; texel < Size * 32; texel++)
        {
            texels[(texel * 4) + 3] = texel < Size * 16 ? (byte)255 : texel % 3 == 0 ? (byte)0 : texels[(texel * 4) + 3];
        }

        PremultipliedAlpha.Apply(texels);

        Assert.Equal(Bc7Encoder.Encode(texels, Size, Size), Bc7Encoder.Encode(texels, Size, Size, parallelism: 1));
    }

    [Fact]
    public void Encode_RefusesTexelsThatAreNotWholeBlocks() =>
        Assert.Throws<ArgumentException>(() => Bc7Encoder.Encode(new byte[6 * 4 * 4], 6, 4));

    // Mode 6 as the format specifies it: the mode bit, seven bits of each channel's two endpoints, a
    // p-bit each, then a 3-bit anchor index and fifteen 4-bit indices. A block in another mode fails.
    internal static byte[] Decode(byte[] blocks, int width, int height)
    {
        byte[] texels = new byte[width * height * 4];
        for (int block = 0; block < blocks.Length / 16; block++)
        {
            UInt128 bits = 0;
            for (int i = 0; i < 16; i++)
            {
                bits |= (UInt128)blocks[(block * 16) + i] << (i * 8);
            }

            Assert.Equal(1u << 6, (uint)(bits & 0x7F));
            int at = 7;
            int Take(int count)
            {
                int value = (int)(uint)((bits >> at) & ((UInt128.One << count) - 1));
                at += count;
                return value;
            }

            int[] first = new int[4];
            int[] second = new int[4];
            for (int channel = 0; channel < 4; channel++)
            {
                first[channel] = Take(7);
                second[channel] = Take(7);
            }

            int firstBit = Take(1);
            int secondBit = Take(1);
            int column = block % (width / 4);
            int row = block / (width / 4);
            for (int i = 0; i < 16; i++)
            {
                int weight = Weights[Take(i == 0 ? 3 : 4)];
                int target = ((((row * 4) + (i / 4)) * width) + (column * 4) + (i % 4)) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    int low = (first[channel] << 1) | firstBit;
                    int high = (second[channel] << 1) | secondBit;
                    texels[target + channel] = (byte)((((64 - weight) * low) + (weight * high) + 32) >> 6);
                }
            }
        }

        return texels;
    }
}
