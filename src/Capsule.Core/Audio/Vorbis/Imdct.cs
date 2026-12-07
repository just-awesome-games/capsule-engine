using System.Numerics;

namespace Capsule.Audio;

// The inverse MDCT of one block size (spec 1.3.2 and 4.3.7), and the rising half of the Vorbis window
// over half that size.
//
// With M = n/2 coefficients X and t0 = n/4 + 1/2, the n outputs are
//
//   y[t] = sum over k < M of X[k] cos(pi/M (t + t0)(k + 1/2)).
//
// Pairing k = 2p with k = M - 1 - 2p for p < n/4, and using that n/4 is even for every Vorbis block, gives
//
//   y[t] = sum over p of X[2p] cos(phi) + (-1)^t X[M - 1 - 2p] sin(phi),   phi = pi/M (t + t0)(2p + 1/2).
//
// For even t = 2r this is the real part of the sum of z[p] e^(i phi), with z[p] = X[2p] - i X[M - 1 - 2p].
// The exponential factors into e^(i 2 pi r p / (n/4)) pre[p] post[r], where
//
//   pre[p] = (-1)^p e^(i 2 pi p / n)   and   post[r] = e^(i pi (2r + t0) / n).
//
// Take H as the n/4-point FFT, with a positive exponent, of z[p] pre[p]. Then y[2r] = Re(post[r] H[r])
// for r < n/4. H repeats every n/4 points while post[r + n/4] = i post[r]. The second half's even
// outputs are therefore y[2r + M] = -Im(post[r] H[r]).
// The odd outputs follow from the cosine's symmetries: y[t] = -y[M - 1 - t] below M, and
// y[t] = y[3M - 1 - t] from M on.
internal sealed class Imdct
{
    // One per block size, 2^6 to 2^13 samples, shared by every clip. Each is built on first use and
    // never changes after. Two threads racing to build one only build it twice.
    private static readonly Imdct?[] BySize = new Imdct?[14];

    // Per point p of the FFT, complex: (-1)^p e^(i 2 pi p / n).
    private readonly float[] _pre;

    // Per output pair r, complex: e^(i pi (2r + n/4 + 1/2) / n).
    private readonly float[] _post;

    // The FFT's roots, complex: e^(i 2 pi k / (n/4)) for k below n/8.
    private readonly float[] _roots;

    // Each FFT input's place in bit-reversed order, as a float offset.
    private readonly int[] _reversed;

    // The window's rising half for a slope of this block's half length, ascending from 0 to 1.
    internal float[] Slope { get; }

    private Imdct(int size)
    {
        int points = size / 4;
        _pre = new float[points * 2];
        _post = new float[points * 2];
        _roots = new float[points];
        _reversed = new int[points];
        Slope = new float[size / 2];

        int bits = BitOperations.Log2((uint)points);
        for (int p = 0; p < points; p++)
        {
            double pre = 2 * Math.PI * p / size;
            double sign = (p & 1) == 0 ? 1 : -1;
            _pre[2 * p] = (float)(sign * Math.Cos(pre));
            _pre[(2 * p) + 1] = (float)(sign * Math.Sin(pre));

            double post = Math.PI * ((2 * p) + (size / 4) + 0.5) / size;
            _post[2 * p] = (float)Math.Cos(post);
            _post[(2 * p) + 1] = (float)Math.Sin(post);

            _reversed[p] = (int)(ReverseBits((uint)p, bits) * 2);
        }

        for (int k = 0; k < points / 2; k++)
        {
            double root = 2 * Math.PI * k / points;
            _roots[2 * k] = (float)Math.Cos(root);
            _roots[(2 * k) + 1] = (float)Math.Sin(root);
        }

        // The Vorbis window: sin(pi/2 sin^2((i + 1/2) / length pi/2)).
        for (int i = 0; i < Slope.Length; i++)
        {
            double inner = Math.Sin((i + 0.5) / Slope.Length * Math.PI / 2);
            Slope[i] = (float)Math.Sin(Math.PI / 2 * inner * inner);
        }
    }

    internal static Imdct Of(int size) => BySize[BitOperations.Log2((uint)size)] ??= new Imdct(size);

    // Transforms the first n/2 values of block, the spectrum, into n samples in place. scratch holds at
    // least n/2 floats.
    internal void Inverse(Span<float> block, Span<float> scratch)
    {
        int points = _reversed.Length;
        int half = points * 2;
        block = block[..(half * 2)];
        scratch = scratch[..half];

        for (int p = 0; p < points; p++)
        {
            float a = block[2 * p];
            float b = block[half - 1 - (2 * p)];
            float c = _pre[2 * p];
            float s = _pre[(2 * p) + 1];
            int at = _reversed[p];
            scratch[at] = (a * c) + (b * s);
            scratch[at + 1] = (a * s) - (b * c);
        }

        Fft(scratch, points);

        for (int r = 0; r < points; r++)
        {
            float gr = scratch[2 * r];
            float gi = scratch[(2 * r) + 1];
            float c = _post[2 * r];
            float s = _post[(2 * r) + 1];
            block[2 * r] = (gr * c) - (gi * s);
            block[(2 * r) + half] = -((gr * s) + (gi * c));
        }

        for (int t = 1; t < half; t += 2)
        {
            block[t] = -block[half - 1 - t];
        }

        for (int t = half + 1; t < half * 2; t += 2)
        {
            block[t] = block[(3 * half) - 1 - t];
        }
    }

    // A radix-2 FFT with a positive exponent over points complex values held in bit-reversed order.
    private void Fft(Span<float> data, int points)
    {
        for (int span = 1; span < points; span <<= 1)
        {
            int stride = points / (span * 2) * 2;
            for (int start = 0; start < points; start += span * 2)
            {
                for (int k = 0; k < span; k++)
                {
                    float wr = _roots[k * stride];
                    float wi = _roots[(k * stride) + 1];
                    int i = 2 * (start + k);
                    int j = i + (2 * span);
                    float tr = (wr * data[j]) - (wi * data[j + 1]);
                    float ti = (wr * data[j + 1]) + (wi * data[j]);
                    data[j] = data[i] - tr;
                    data[j + 1] = data[i + 1] - ti;
                    data[i] += tr;
                    data[i + 1] += ti;
                }
            }
        }
    }

    private static uint ReverseBits(uint value, int bits)
    {
        uint reversed = 0;
        for (int i = 0; i < bits; i++)
        {
            reversed = (reversed << 1) | ((value >> i) & 1);
        }

        return reversed;
    }
}
