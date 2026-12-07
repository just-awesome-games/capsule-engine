using System.Numerics;

namespace Capsule.Build.Textures;

/// <summary>Encodes premultiplied RGBA texels as BC7 blocks, every block in mode 6.</summary>
/// <remarks>
/// <para>
/// A mode 6 block holds two RGBA endpoints of seven bits a channel, a p-bit each endpoint appends to all
/// four of its channels, and a 4-bit index a texel that colour and alpha share. Each endpoint keeps its
/// colour at or below its alpha, and the decoder interpolates every channel with the same weight. No texel
/// then decodes brighter than its coverage. A block holding a clear texel pins one endpoint to zero, which
/// decodes exactly, and a block of opaque texels pins both endpoints' alpha to 255.
/// </para>
/// <para>
/// Each block fits a line through its texels, then refines its endpoints by least squares on the indices
/// it picked. Blocks are independent, and the blocks are the same on every run whatever the thread count.
/// </para>
/// </remarks>
internal static class Bc7Encoder
{
    /// <summary>The bytes one block of 4x4 texels takes.</summary>
    internal const int BlockBytes = 16;

    // The weight of the second endpoint at each index, out of 64.
    private static readonly int[] Weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    // Endpoint fits tried: the line, then two least-squares refinements.
    private const int Fits = 3;

    /// <summary>The blocks of <paramref name="texels"/>, premultiplied RGBA rows, in rows of blocks.</summary>
    /// <param name="parallelism">The maximum number of block rows encoded at once, or 0 for <see cref="Environment.ProcessorCount"/>.</param>
    /// <exception cref="ArgumentException">A dimension is not a whole number of blocks, or the texels do not fill them.</exception>
    internal static byte[] Encode(byte[] texels, int width, int height, int parallelism = 0)
    {
        if (width <= 0 || height <= 0 || width % 4 != 0 || height % 4 != 0 || texels.Length != width * height * 4)
        {
            throw new ArgumentException($"A {width}x{height} texture of {texels.Length} bytes is not whole blocks of RGBA texels.", nameof(texels));
        }

        int degree = parallelism > 0 ? parallelism : Environment.ProcessorCount;
        int columns = width / 4;
        byte[] blocks = new byte[columns * (height / 4) * BlockBytes];
        Concurrently.For(height / 4, degree, row =>
        {
            Span<int> block = stackalloc int[64];
            for (int column = 0; column < columns; column++)
            {
                for (int y = 0; y < 4; y++)
                {
                    int from = ((((row * 4) + y) * width) + (column * 4)) * 4;
                    for (int i = 0; i < 16; i++)
                    {
                        block[(y * 16) + i] = texels[from + i];
                    }
                }

                EncodeBlock(block, blocks.AsSpan(((row * columns) + column) * BlockBytes, BlockBytes));
            }
        });

        return blocks;
    }

    // Encodes 16 texels of four channels each, in rows.
    private static void EncodeBlock(ReadOnlySpan<int> texels, Span<byte> output)
    {
        bool clear = false;
        bool opaque = true;
        for (int i = 0; i < 16; i++)
        {
            int alpha = texels[(i * 4) + 3];
            clear |= alpha == 0;
            opaque &= alpha == 255;
        }

        (Vector4 first, Vector4 second) = clear ? FromZero(texels) : AlongAxis(texels);

        Span<int> endpoints = stackalloc int[8];
        Span<int> indices = stackalloc int[16];
        Span<int> bestEndpoints = stackalloc int[8];
        Span<int> bestIndices = stackalloc int[16];
        (int First, int Second) bestBits = default;
        long bestError = long.MaxValue;
        for (int fit = 0; fit < Fits; fit++)
        {
            for (int firstBit = 0; firstBit < 2; firstBit++)
            {
                for (int secondBit = 0; secondBit < 2; secondBit++)
                {
                    // A zero endpoint is exact only with a zero p-bit, and alpha reaches 255 only with a set one.
                    if ((clear && firstBit != 0) || (opaque && (firstBit & secondBit) == 0))
                    {
                        continue;
                    }

                    Quantize(first, firstBit, clear, opaque, endpoints[..4]);
                    Quantize(second, secondBit, zero: false, opaque, endpoints[4..]);
                    long error = Index(texels, endpoints, firstBit, secondBit, indices);
                    if (error < bestError)
                    {
                        bestError = error;
                        bestBits = (firstBit, secondBit);
                        endpoints.CopyTo(bestEndpoints);
                        indices.CopyTo(bestIndices);
                    }
                }
            }

            if (bestError == 0 || fit == Fits - 1)
            {
                break;
            }

            Refine(texels, bestIndices, clear, ref first, ref second);
        }

        Write(bestEndpoints, bestBits, bestIndices, output);
    }

    // The texels' principal axis by power iteration, spanned from the texel lowest along it to the highest.
    private static (Vector4 First, Vector4 Second) AlongAxis(ReadOnlySpan<int> texels)
    {
        Vector4 mean = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            mean += Texel(texels, i);
        }

        mean /= 16f;

        // The covariance's upper triangle.
        float xx = 0, xy = 0, xz = 0, xw = 0, yy = 0, yz = 0, yw = 0, zz = 0, zw = 0, ww = 0;
        for (int i = 0; i < 16; i++)
        {
            Vector4 d = Texel(texels, i) - mean;
            xx += d.X * d.X;
            xy += d.X * d.Y;
            xz += d.X * d.Z;
            xw += d.X * d.W;
            yy += d.Y * d.Y;
            yz += d.Y * d.Z;
            yw += d.Y * d.W;
            zz += d.Z * d.Z;
            zw += d.Z * d.W;
            ww += d.W * d.W;
        }

        // Seeded from the covariance's row of the channel that varies most. A fixed seed can sit square to
        // the axis, as (1, 1, 1, 1) does for two colours of the same channel sum.
        Vector4 axis = xx >= yy && xx >= zz && xx >= ww ? new(xx, xy, xz, xw)
            : yy >= zz && yy >= ww ? new(xy, yy, yz, yw)
            : zz >= ww ? new(xz, yz, zz, zw)
            : new(xw, yw, zw, ww);
        for (int step = 0; step < 8; step++)
        {
            Vector4 next = new(
                (xx * axis.X) + (xy * axis.Y) + (xz * axis.Z) + (xw * axis.W),
                (xy * axis.X) + (yy * axis.Y) + (yz * axis.Z) + (yw * axis.W),
                (xz * axis.X) + (yz * axis.Y) + (zz * axis.Z) + (zw * axis.W),
                (xw * axis.X) + (yw * axis.Y) + (zw * axis.Z) + (ww * axis.W));
            float length = next.Length();
            if (length < 1e-6f)
            {
                break;
            }

            axis = next / length;
        }

        float low = float.MaxValue;
        float high = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float along = Vector4.Dot(Texel(texels, i) - mean, axis);
            low = MathF.Min(low, along);
            high = MathF.Max(high, along);
        }

        return (mean + (axis * low), mean + (axis * high));
    }

    // Zero, and the texel farthest from it.
    private static (Vector4 First, Vector4 Second) FromZero(ReadOnlySpan<int> texels)
    {
        Vector4 farthest = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            Vector4 texel = Texel(texels, i);
            if (texel.LengthSquared() > farthest.LengthSquared())
            {
                farthest = texel;
            }
        }

        return (Vector4.Zero, farthest);
    }

    private static Vector4 Texel(ReadOnlySpan<int> texels, int i) =>
        new(texels[i * 4], texels[(i * 4) + 1], texels[(i * 4) + 2], texels[(i * 4) + 3]);

    // Seven bits a channel beside the p-bit, colour at or below alpha. A zero endpoint stays zero, and an
    // opaque block's alpha decodes as 255.
    private static void Quantize(Vector4 endpoint, int bit, bool zero, bool opaque, Span<int> channels)
    {
        if (zero)
        {
            channels.Clear();
            return;
        }

        channels[3] = opaque ? 127 : Seven(endpoint.W, bit);
        channels[0] = Math.Min(channels[3], Seven(endpoint.X, bit));
        channels[1] = Math.Min(channels[3], Seven(endpoint.Y, bit));
        channels[2] = Math.Min(channels[3], Seven(endpoint.Z, bit));
    }

    private static int Seven(float value, int bit) => Math.Clamp((int)MathF.Round((value - bit) / 2f), 0, 127);

    // Picks each texel's nearest index between the endpoints, and returns the block's squared error.
    private static long Index(ReadOnlySpan<int> texels, ReadOnlySpan<int> endpoints, int firstBit, int secondBit, Span<int> indices)
    {
        Span<int> palette = stackalloc int[64];
        for (int channel = 0; channel < 4; channel++)
        {
            int first = (endpoints[channel] << 1) | firstBit;
            int second = (endpoints[4 + channel] << 1) | secondBit;
            for (int index = 0; index < 16; index++)
            {
                palette[(index * 4) + channel] = (((64 - Weights[index]) * first) + (Weights[index] * second) + 32) >> 6;
            }
        }

        long total = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = int.MaxValue;
            for (int index = 0; index < 16; index++)
            {
                int error = 0;
                for (int channel = 0; channel < 4; channel++)
                {
                    int difference = palette[(index * 4) + channel] - texels[(i * 4) + channel];
                    error += difference * difference;
                }

                if (error < best)
                {
                    best = error;
                    indices[i] = index;
                }
            }

            total += best;
        }

        return total;
    }

    // The endpoints that best fit the texels at the indices picked, by least squares. A zero first
    // endpoint stays zero.
    private static void Refine(ReadOnlySpan<int> texels, ReadOnlySpan<int> indices, bool zero, ref Vector4 first, ref Vector4 second)
    {
        float firstFirst = 0;
        float firstSecond = 0;
        float secondSecond = 0;
        Vector4 towardFirst = Vector4.Zero;
        Vector4 towardSecond = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            float weight = Weights[indices[i]] / 64f;
            Vector4 texel = Texel(texels, i);
            firstFirst += (1 - weight) * (1 - weight);
            firstSecond += weight * (1 - weight);
            secondSecond += weight * weight;
            towardFirst += texel * (1 - weight);
            towardSecond += texel * weight;
        }

        if (zero)
        {
            if (secondSecond > 1e-6f)
            {
                second = towardSecond / secondSecond;
            }

            return;
        }

        float determinant = (firstFirst * secondSecond) - (firstSecond * firstSecond);
        if (MathF.Abs(determinant) < 1e-6f)
        {
            return;
        }

        first = ((towardFirst * secondSecond) - (towardSecond * firstSecond)) / determinant;
        second = ((towardSecond * firstFirst) - (towardFirst * firstSecond)) / determinant;
    }

    // Packs the block: the mode bit, each channel's two endpoints, the two p-bits, then the indices.
    // Texel 0's index has three bits. A block whose texel 0 indexes the second half swaps its endpoints
    // and mirrors every index.
    private static void Write(Span<int> endpoints, (int First, int Second) bits, Span<int> indices, Span<byte> output)
    {
        if (indices[0] >= 8)
        {
            for (int channel = 0; channel < 4; channel++)
            {
                (endpoints[channel], endpoints[4 + channel]) = (endpoints[4 + channel], endpoints[channel]);
            }

            bits = (bits.Second, bits.First);
            for (int i = 0; i < 16; i++)
            {
                indices[i] = 15 - indices[i];
            }
        }

        UInt128 block = 1u << 6;
        int at = 7;
        void Put(int value, int width)
        {
            block |= (UInt128)(uint)value << at;
            at += width;
        }

        for (int channel = 0; channel < 4; channel++)
        {
            Put(endpoints[channel], 7);
            Put(endpoints[4 + channel], 7);
        }

        Put(bits.First, 1);
        Put(bits.Second, 1);
        Put(indices[0], 3);
        for (int i = 1; i < 16; i++)
        {
            Put(indices[i], 4);
        }

        for (int i = 0; i < BlockBytes; i++)
        {
            output[i] = (byte)(block >> (i * 8));
        }
    }
}
