namespace Capsule.Audio;

// A floor 1 curve (spec section 7): the spectral envelope a packet carries as a few points, drawn as
// lines between them, which scales the residue. Floor 0 is refused when the setup is read, since no
// encoder has written it since libvorbis 1.0.
internal sealed class VorbisFloor
{
    // The most points a floor 1 holds: 2 fixed ones and 63 more across its partitions.
    internal const int MaxPoints = 65;

    // A point's y range for each multiplier (spec 7.2.3), which scales it into the 256-step dB table.
    private static readonly int[] Ranges = [256, 128, 86, 64];

    // The amplitude each 0 to 255 curve value stands for (spec 10.1), from -140 dB to 0 dB.
    private static readonly float[] InverseDb =
    [
        1.0649863e-07f, 1.1341951e-07f, 1.2079015e-07f, 1.2863978e-07f, 1.3699951e-07f, 1.4590251e-07f, 1.5538408e-07f, 1.6548181e-07f,
        1.7623575e-07f, 1.8768855e-07f, 1.9988561e-07f, 2.1287530e-07f, 2.2670913e-07f, 2.4144197e-07f, 2.5713223e-07f, 2.7384213e-07f,
        2.9163793e-07f, 3.1059021e-07f, 3.3077411e-07f, 3.5226968e-07f, 3.7516214e-07f, 3.9954229e-07f, 4.2550680e-07f, 4.5315863e-07f,
        4.8260743e-07f, 5.1396998e-07f, 5.4737065e-07f, 5.8294187e-07f, 6.2082472e-07f, 6.6116941e-07f, 7.0413592e-07f, 7.4989464e-07f,
        7.9862701e-07f, 8.5052630e-07f, 9.0579828e-07f, 9.6466216e-07f, 1.0273513e-06f, 1.0941144e-06f, 1.1652161e-06f, 1.2409384e-06f,
        1.3215816e-06f, 1.4074654e-06f, 1.4989305e-06f, 1.5963394e-06f, 1.7000785e-06f, 1.8105592e-06f, 1.9282195e-06f, 2.0535261e-06f,
        2.1869758e-06f, 2.3290978e-06f, 2.4804557e-06f, 2.6416497e-06f, 2.8133190e-06f, 2.9961443e-06f, 3.1908506e-06f, 3.3982101e-06f,
        3.6190449e-06f, 3.8542308e-06f, 4.1047004e-06f, 4.3714470e-06f, 4.6555282e-06f, 4.9580707e-06f, 5.2802740e-06f, 5.6234160e-06f,
        5.9888572e-06f, 6.3780469e-06f, 6.7925283e-06f, 7.2339451e-06f, 7.7040476e-06f, 8.2047000e-06f, 8.7378876e-06f, 9.3057248e-06f,
        9.9104632e-06f, 1.0554501e-05f, 1.1240392e-05f, 1.1970856e-05f, 1.2748789e-05f, 1.3577278e-05f, 1.4459606e-05f, 1.5399272e-05f,
        1.6400004e-05f, 1.7465768e-05f, 1.8600792e-05f, 1.9809576e-05f, 2.1096914e-05f, 2.2467911e-05f, 2.3928002e-05f, 2.5482978e-05f,
        2.7139006e-05f, 2.8902651e-05f, 3.0780908e-05f, 3.2781225e-05f, 3.4911534e-05f, 3.7180282e-05f, 3.9596466e-05f, 4.2169667e-05f,
        4.4910090e-05f, 4.7828601e-05f, 5.0936773e-05f, 5.4246931e-05f, 5.7772202e-05f, 6.1526565e-05f, 6.5524908e-05f, 6.9783085e-05f,
        7.4317983e-05f, 7.9147585e-05f, 8.4291040e-05f, 8.9768747e-05f, 9.5602426e-05f, 0.00010181521f, 0.00010843174f, 0.00011547824f,
        0.00012298267f, 0.00013097477f, 0.00013948625f, 0.00014855085f, 0.00015820453f, 0.00016848555f, 0.00017943469f, 0.00019109536f,
        0.00020351382f, 0.00021673929f, 0.00023082423f, 0.00024582449f, 0.00026179955f, 0.00027881276f, 0.00029693158f, 0.00031622787f,
        0.00033677814f, 0.00035866388f, 0.00038197188f, 0.00040679456f, 0.00043323036f, 0.00046138411f, 0.00049136745f, 0.00052329927f,
        0.00055730621f, 0.00059352311f, 0.00063209358f, 0.00067317058f, 0.00071691700f, 0.00076350630f, 0.00081312324f, 0.00086596457f,
        0.00092223983f, 0.00098217216f, 0.0010459992f, 0.0011139742f, 0.0011863665f, 0.0012634633f, 0.0013455702f, 0.0014330129f,
        0.0015261382f, 0.0016253153f, 0.0017309374f, 0.0018434235f, 0.0019632195f, 0.0020908006f, 0.0022266726f, 0.0023713743f,
        0.0025254795f, 0.0026895994f, 0.0028643847f, 0.0030505286f, 0.0032487691f, 0.0034598925f, 0.0036847358f, 0.0039241906f,
        0.0041792066f, 0.0044507950f, 0.0047400328f, 0.0050480668f, 0.0053761186f, 0.0057254891f, 0.0060975636f, 0.0064938176f,
        0.0069158225f, 0.0073652516f, 0.0078438871f, 0.0083536271f, 0.0088964928f, 0.009474637f, 0.010090352f, 0.010746080f,
        0.011444421f, 0.012188144f, 0.012980198f, 0.013823725f, 0.014722068f, 0.015678791f, 0.016697687f, 0.017782797f,
        0.018938423f, 0.020169149f, 0.021479854f, 0.022875735f, 0.024362330f, 0.025945531f, 0.027631618f, 0.029427276f,
        0.031339626f, 0.033376252f, 0.035545228f, 0.037855157f, 0.040315199f, 0.042935108f, 0.045725273f, 0.048696758f,
        0.051861348f, 0.055231591f, 0.058820850f, 0.062643361f, 0.066714279f, 0.071049749f, 0.075666962f, 0.080584227f,
        0.085821044f, 0.091398179f, 0.097337747f, 0.10366330f, 0.11039993f, 0.11757434f, 0.12521498f, 0.13335215f,
        0.14201813f, 0.15124727f, 0.16107617f, 0.17154380f, 0.18269168f, 0.19456402f, 0.20720788f, 0.22067342f,
        0.23501402f, 0.25028656f, 0.26655159f, 0.28387361f, 0.30232132f, 0.32196786f, 0.34289114f, 0.36517414f,
        0.38890521f, 0.41417847f, 0.44109412f, 0.46975890f, 0.50028648f, 0.53279791f, 0.56742212f, 0.60429640f,
        0.64356699f, 0.68538959f, 0.72993007f, 0.77736504f, 0.82788260f, 0.88168307f, 0.9389798f, 1.0f,
    ];

    private readonly byte[] _partitionClass;
    private readonly byte[] _classDimensions;
    private readonly byte[] _classBits;
    private readonly short[] _classBook;

    // Per class, 1 << _classBits[class] books for its subclasses, -1 where a subclass reads no value.
    private readonly short[][] _subclassBooks;

    private readonly int _multiplier;
    private readonly int _range;

    // Each point's x, the points in ascending x, and for each point past the first two the earlier
    // points just below and just above it in x.
    private readonly int[] _x;
    private readonly byte[] _sorted;
    private readonly byte[] _low;
    private readonly byte[] _high;

    private VorbisFloor(byte[] partitionClass, byte[] classDimensions, byte[] classBits, short[] classBook, short[][] subclassBooks, int multiplier, int[] x)
    {
        _partitionClass = partitionClass;
        _classDimensions = classDimensions;
        _classBits = classBits;
        _classBook = classBook;
        _subclassBooks = subclassBooks;
        _multiplier = multiplier;
        _range = Ranges[multiplier - 1];
        _x = x;

        _sorted = new byte[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            _sorted[i] = (byte)i;
        }

        Array.Sort(x.ToArray(), _sorted);

        _low = new byte[x.Length];
        _high = new byte[x.Length];
        for (int i = 2; i < x.Length; i++)
        {
            int low = 0;
            int high = 1;
            for (int j = 0; j < i; j++)
            {
                if (x[j] < x[i] && x[j] > x[low])
                {
                    low = j;
                }

                if (x[j] > x[i] && x[j] < x[high])
                {
                    high = j;
                }
            }

            _low[i] = (byte)low;
            _high[i] = (byte)high;
        }
    }

    // Reads a floor 1 (spec 7.2.2). Throws InvalidDataException for a malformed one.
    internal static VorbisFloor Read(ref VorbisBits bits, int books)
    {
        byte[] partitionClass = new byte[bits.Read(5)];
        int classes = 0;
        for (int i = 0; i < partitionClass.Length; i++)
        {
            partitionClass[i] = (byte)bits.Read(4);
            classes = Math.Max(classes, partitionClass[i] + 1);
        }

        byte[] classDimensions = new byte[classes];
        byte[] classBits = new byte[classes];
        short[] classBook = new short[classes];
        short[][] subclassBooks = new short[classes][];
        for (int i = 0; i < classes; i++)
        {
            classDimensions[i] = (byte)(bits.Read(3) + 1);
            classBits[i] = (byte)bits.Read(2);
            classBook[i] = classBits[i] > 0 ? Book((int)bits.Read(8), books) : (short)-1;

            subclassBooks[i] = new short[1 << classBits[i]];
            for (int j = 0; j < subclassBooks[i].Length; j++)
            {
                subclassBooks[i][j] = Book((int)bits.Read(8) - 1, books);
            }
        }

        int multiplier = (int)bits.Read(2) + 1;
        int rangeBits = (int)bits.Read(4);

        List<int> x = [0, 1 << rangeBits];
        foreach (byte partition in partitionClass)
        {
            for (int j = 0; j < classDimensions[partition]; j++)
            {
                x.Add((int)bits.Read(rangeBits));
            }
        }

        // Two points at one x would draw a line of no width.
        if (x.Count > MaxPoints || x.Distinct().Count() != x.Count)
        {
            throw VorbisClip.Malformed(x.Count > MaxPoints ? $"a floor of {x.Count} points" : "a floor with two points at one position");
        }

        return new VorbisFloor(partitionClass, classDimensions, classBits, classBook, subclassBooks, multiplier, [.. x]);
    }

    // Reads one packet's curve values into y (spec 7.2.3). False for a floor the packet leaves unused,
    // which an end of packet inside it also means.
    internal bool Decode(ref VorbisBits bits, VorbisCodebook[] books, Span<int> y)
    {
        if (!bits.ReadFlag())
        {
            return false;
        }

        int yBits = VorbisBits.Log(_range - 1);
        y[0] = (int)bits.Read(yBits);
        y[1] = (int)bits.Read(yBits);

        int at = 2;
        foreach (byte partition in _partitionClass)
        {
            int classBits = _classBits[partition];
            int subclass = 0;
            if (classBits > 0)
            {
                subclass = books[_classBook[partition]].DecodeEntry(ref bits);
                if (subclass < 0)
                {
                    return false;
                }
            }

            short[] subclassBooks = _subclassBooks[partition];
            for (int j = 0; j < _classDimensions[partition]; j++)
            {
                int book = subclassBooks[subclass & ((1 << classBits) - 1)];
                subclass >>= classBits;

                int value = book < 0 ? 0 : books[book].DecodeEntry(ref bits);
                if (value < 0)
                {
                    return false;
                }

                y[at++] = value;
            }
        }

        return !bits.Ended;
    }

    // Multiplies a decoded curve into spectrum (spec 7.2.4). The values in y become the curve's points,
    // each predicted from its neighbours and offset by its value. Lines join the points a value moved
    // or that neighbour one, in ascending x, and the last one's level runs to the spectrum's end.
    internal void Apply(Span<int> y, Span<bool> drawn, Span<float> spectrum)
    {
        drawn[0] = true;
        drawn[1] = true;
        for (int i = 2; i < _x.Length; i++)
        {
            int low = _low[i];
            int high = _high[i];
            int predicted = Predict(_x[low], y[low], _x[high], y[high], _x[i]);
            int value = y[i];
            int highRoom = _range - predicted;
            int lowRoom = predicted;
            int room = Math.Min(highRoom, lowRoom) * 2;

            drawn[i] = value != 0;
            if (value == 0)
            {
                y[i] = predicted;

                continue;
            }

            drawn[low] = true;
            drawn[high] = true;
            y[i] = value >= room
                ? highRoom > lowRoom ? value - lowRoom + predicted : predicted - value + highRoom - 1
                : (value & 1) != 0 ? predicted - ((value + 1) >> 1) : predicted + (value >> 1);
        }

        int lx = 0;
        int ly = Level(y[0]);
        for (int i = 1; i < _sorted.Length; i++)
        {
            int point = _sorted[i];
            if (drawn[point])
            {
                int hx = _x[point];
                int hy = Level(y[point]);
                Line(lx, ly, hx, hy, spectrum);
                lx = hx;
                ly = hy;
            }
        }

        float last = InverseDb[ly];
        for (int i = lx; i < spectrum.Length; i++)
        {
            spectrum[i] *= last;
        }
    }

    // render_point in spec 9.2.6: the y the line from (x0, y0) to (x1, y1) passes at x.
    private static int Predict(int x0, int y0, int x1, int y1, int x)
    {
        int dy = y1 - y0;
        int offset = Math.Abs(dy) * (x - x0) / (x1 - x0);

        return dy < 0 ? y0 - offset : y0 + offset;
    }

    // render_line in spec 9.2.7, from x0 up to but not including x1, scaling instead of storing.
    private static void Line(int x0, int y0, int x1, int y1, Span<float> spectrum)
    {
        int dy = y1 - y0;
        int adx = x1 - x0;
        int step = dy / adx;
        int stepAway = dy < 0 ? step - 1 : step + 1;
        int remainder = Math.Abs(dy) - (Math.Abs(step) * adx);
        int end = Math.Min(x1, spectrum.Length);

        int y = y0;
        int error = 0;
        if (x0 < end)
        {
            spectrum[x0] *= InverseDb[y];
        }

        for (int x = x0 + 1; x < end; x++)
        {
            error += remainder;
            if (error >= adx)
            {
                error -= adx;
                y += stepAway;
            }
            else
            {
                y += step;
            }

            spectrum[x] *= InverseDb[y];
        }
    }

    // A point's index into the dB table. A malformed packet can push a point out of range, and the
    // line between two in-range ends stays in range.
    private int Level(int y) => Math.Clamp(y * _multiplier, 0, 255);

    private static short Book(int book, int books) =>
        book < books ? (short)book : throw VorbisClip.Malformed($"a floor naming codebook {book} of {books}");
}
