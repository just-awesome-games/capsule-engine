namespace Capsule.Audio;

// One play's reading of a VorbisClip (spec 4.3): packets decoded in order into interleaved samples, with
// a sample-exact seek. Every buffer is sized from the clip when the decoder is built, and a decoder
// allocates nothing after. Disposing it returns it to the clip for the next play.
//
// A packet's block overlaps the one before it. Its output is the stretch from the middle of the previous
// block to the middle of its own: the previous block's windowed right half added to its own left half.
// A seek decodes the packet before the target's as a primer and discards up to the target.
internal sealed class VorbisDecoder : IPcmSource
{
    private readonly VorbisClip _clip;

    // Per channel: the packet's spectrum, then its windowed block. The previous block's windowed right
    // half. The finished samples of the last packet decoded.
    private readonly float[][] _block;
    private readonly float[][] _previous;
    private readonly float[][] _pcm;

    private readonly float[] _scratch;
    private readonly int[] _floorValues;
    private readonly bool[] _drawn;
    private readonly bool[] _floorUsed;
    private readonly bool[] _decodeResidue;
    private readonly int[] _classes;

    // The channels of one submap, and whether the packet codes each.
    private readonly int[] _submapChannels;
    private readonly bool[] _submapDecode;

    // The next packet to decode, and the block size of the one before it, or 0 after a seek.
    private int _next;
    private int _previousSize;

    // The timeline frame reading starts from, which the decoded samples before it are discarded up to.
    private long _from;

    // The unread run of _pcm.
    private int _pcmStart;
    private int _pcmEnd;

    // Whether the decoder is back in its clip's pool. A second Dispose then does nothing, where it would
    // pool the decoder twice and hand it to two plays at once. A read or seek then throws, where it would
    // take samples from whichever play has the decoder now.
    private bool _pooled;

    internal VorbisDecoder(VorbisClip clip)
    {
        _clip = clip;
        int channels = clip.Channels;
        int half = clip.LongBlock / 2;

        _block = Planes(channels, clip.LongBlock);
        _previous = Planes(channels, half);
        _pcm = Planes(channels, half);
        _scratch = new float[half];
        _floorValues = new int[channels * VorbisFloor.MaxPoints];
        _drawn = new bool[VorbisFloor.MaxPoints];
        _floorUsed = new bool[channels];
        _decodeResidue = new bool[channels];
        _submapChannels = new int[channels];
        _submapDecode = new bool[channels];

        int classes = 0;
        foreach (VorbisResidue residue in clip.Residues)
        {
            classes = Math.Max(classes, residue.ScratchLength(half, channels, clip.Books));
        }

        _classes = new int[classes];

        // The transforms and window slopes of both block sizes, shared by every clip that uses them.
        Imdct.Of(clip.ShortBlock);
        Imdct.Of(clip.LongBlock);
    }

    public int Channels => _clip.Channels;

    public int SampleRate => _clip.SampleRate;

    // Moves to frame, clamped to the clip, which the next read starts at.
    public void SeekTo(long frame)
    {
        ObjectDisposedException.ThrowIf(_pooled, this);
        _from = _clip.StartFrame + Math.Clamp(frame, 0, _clip.Frames);
        _previousSize = 0;
        _pcmStart = 0;
        _pcmEnd = 0;

        // The first packet whose samples end past the target holds it. The one before it primes the
        // overlap and yields nothing.
        if (_from >= _clip.EndFrame)
        {
            _next = _clip.PacketCount;

            return;
        }

        int found = _clip.Ends.AsSpan(0, _clip.PacketCount).BinarySearch(_from);
        int holder = found >= 0 ? found + 1 : ~found;
        _next = Math.Max(holder - 1, 0);
    }

    public int Read(Span<float> target)
    {
        ObjectDisposedException.ThrowIf(_pooled, this);
        int channels = Channels;
        int frames = target.Length / channels;
        int written = 0;
        while (written < frames && Fill())
        {
            int run = Math.Min(frames - written, _pcmEnd - _pcmStart);
            Span<float> output = target.Slice(written * channels, run * channels);
            if (channels == 1)
            {
                _pcm[0].AsSpan(_pcmStart, run).CopyTo(output);
            }
            else
            {
                ReadOnlySpan<float> left = _pcm[0].AsSpan(_pcmStart, run);
                ReadOnlySpan<float> right = _pcm[1].AsSpan(_pcmStart, run);
                for (int i = 0; i < run; i++)
                {
                    output[2 * i] = left[i];
                    output[(2 * i) + 1] = right[i];
                }
            }

            _pcmStart += run;
            written += run;
        }

        return written * channels;
    }

    // As Read, at 16 bits. A sample past full scale saturates.
    internal int Read(Span<short> target)
    {
        ObjectDisposedException.ThrowIf(_pooled, this);
        int channels = Channels;
        int frames = target.Length / channels;
        int written = 0;
        while (written < frames && Fill())
        {
            int run = Math.Min(frames - written, _pcmEnd - _pcmStart);
            for (int channel = 0; channel < channels; channel++)
            {
                ReadOnlySpan<float> samples = _pcm[channel].AsSpan(_pcmStart, run);
                int at = (written * channels) + channel;
                for (int i = 0; i < run; i++, at += channels)
                {
                    target[at] = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
                }
            }

            _pcmStart += run;
            written += run;
        }

        return written * channels;
    }

    public void Dispose()
    {
        if (_pooled)
        {
            return;
        }

        _pooled = true;
        _clip.Return(this);
    }

    // Readies the decoder for a new play from the clip's first frame.
    internal void Start()
    {
        _pooled = false;
        SeekTo(0);
    }

    private static float[][] Planes(int channels, int length)
    {
        float[][] planes = new float[channels][];
        for (int i = 0; i < channels; i++)
        {
            planes[i] = new float[length];
        }

        return planes;
    }

    // Decodes packets until some samples are unread. False at the clip's end.
    private bool Fill()
    {
        while (_pcmStart == _pcmEnd)
        {
            if (_next >= _clip.PacketCount || (_next > 0 && _clip.Ends[_next - 1] >= _clip.EndFrame))
            {
                return false;
            }

            Decode(_next++);
        }

        return true;
    }

    private void Decode(int packet)
    {
        VorbisClip clip = _clip;
        int start = clip.Starts[packet];
        VorbisBits bits = new(clip.Data, start, start + clip.Lengths[packet]);
        bits.Skip(1);

        VorbisMode mode = clip.Modes[bits.Read(clip.ModeBits)];
        int size = mode.Long ? clip.LongBlock : clip.ShortBlock;
        int half = size / 2;

        // A long block's window narrows to a short block's slope beside a short neighbour.
        bool previousLong = true;
        bool nextLong = true;
        if (mode.Long)
        {
            previousLong = bits.ReadFlag();
            nextLong = bits.ReadFlag();
        }

        VorbisMapping mapping = clip.Mappings[mode.Mapping];
        int channels = clip.Channels;

        for (int channel = 0; channel < channels; channel++)
        {
            VorbisFloor floor = clip.Floors[mapping.SubmapFloor[mapping.SubmapOf[channel]]];
            _floorUsed[channel] = floor.Decode(ref bits, clip.Books, _floorValues.AsSpan(channel * VorbisFloor.MaxPoints, VorbisFloor.MaxPoints));
            _decodeResidue[channel] = _floorUsed[channel];
            _block[channel].AsSpan(0, half).Clear();
        }

        // A coupled pair is coded together when either channel's floor is in use.
        for (int i = 0; i < mapping.Magnitude.Length; i++)
        {
            if (_decodeResidue[mapping.Magnitude[i]] || _decodeResidue[mapping.Angle[i]])
            {
                _decodeResidue[mapping.Magnitude[i]] = true;
                _decodeResidue[mapping.Angle[i]] = true;
            }
        }

        for (int submap = 0; submap < mapping.SubmapFloor.Length; submap++)
        {
            int count = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                if (mapping.SubmapOf[channel] == submap)
                {
                    _submapChannels[count] = channel;
                    _submapDecode[count++] = _decodeResidue[channel];
                }
            }

            VorbisResidue residue = clip.Residues[mapping.SubmapResidue[submap]];
            residue.Decode(ref bits, clip.Books, _block, _submapChannels.AsSpan(0, count), _submapDecode.AsSpan(0, count), half, _classes);
        }

        for (int i = mapping.Magnitude.Length - 1; i >= 0; i--)
        {
            Uncouple(_block[mapping.Magnitude[i]].AsSpan(0, half), _block[mapping.Angle[i]].AsSpan(0, half));
        }

        Imdct transform = Imdct.Of(size);
        for (int channel = 0; channel < channels; channel++)
        {
            Span<float> block = _block[channel].AsSpan(0, size);
            if (_floorUsed[channel])
            {
                VorbisFloor floor = clip.Floors[mapping.SubmapFloor[mapping.SubmapOf[channel]]];
                floor.Apply(_floorValues.AsSpan(channel * VorbisFloor.MaxPoints, VorbisFloor.MaxPoints), _drawn, block[..half]);
                transform.Inverse(block, _scratch);
                Window(block, size, previousLong, nextLong);
            }
            else
            {
                block.Clear();
            }
        }

        Overlap(size, packet);
    }

    // Inverse channel coupling (spec 4.3.5): a magnitude and angle back into the two channels' lines.
    private static void Uncouple(Span<float> magnitude, Span<float> angle)
    {
        for (int i = 0; i < magnitude.Length; i++)
        {
            float m = magnitude[i];
            float a = angle[i];
            if (m > 0)
            {
                (magnitude[i], angle[i]) = a > 0 ? (m, m - a) : (m + a, m);
            }
            else
            {
                (magnitude[i], angle[i]) = a > 0 ? (m, m + a) : (m - a, m);
            }
        }
    }

    // Shapes a block with the Vorbis window (spec 4.3.1): zero outside its slopes, rising over the left,
    // one between, falling over the right.
    private void Window(Span<float> block, int size, bool previousLong, bool nextLong)
    {
        int shortQuarter = _clip.ShortBlock / 4;
        bool narrowLeft = size == _clip.LongBlock && !previousLong;
        bool narrowRight = size == _clip.LongBlock && !nextLong;

        int leftStart = narrowLeft ? (size / 4) - shortQuarter : 0;
        int leftLength = narrowLeft ? _clip.ShortBlock / 2 : size / 2;
        int rightStart = narrowRight ? (size * 3 / 4) - shortQuarter : size / 2;
        int rightLength = narrowRight ? _clip.ShortBlock / 2 : size / 2;

        ReadOnlySpan<float> rising = Imdct.Of(leftLength * 2).Slope;
        ReadOnlySpan<float> falling = Imdct.Of(rightLength * 2).Slope;

        block[..leftStart].Clear();
        Span<float> left = block.Slice(leftStart, leftLength);
        for (int i = 0; i < left.Length; i++)
        {
            left[i] *= rising[i];
        }

        Span<float> right = block.Slice(rightStart, rightLength);
        for (int i = 0; i < right.Length; i++)
        {
            right[i] *= falling[right.Length - 1 - i];
        }

        block[(rightStart + rightLength)..].Clear();
    }

    // Adds the previous block's right half to this block's left half into _pcm, keeps this block's right
    // half for the next packet, and marks the stretch of _pcm the timeline and the read position allow.
    private void Overlap(int size, int packet)
    {
        int previousSize = _previousSize;
        _previousSize = size;
        _pcmStart = 0;
        _pcmEnd = 0;

        int half = size / 2;
        int length = (previousSize / 4) + (size / 4);

        // This block's sample i lands at output i - shift, its first quarter's difference from the
        // previous block's.
        int shift = (size / 4) - (previousSize / 4);
        for (int channel = 0; channel < Channels; channel++)
        {
            float[] block = _block[channel];
            if (previousSize > 0)
            {
                Span<float> output = _pcm[channel].AsSpan(0, length);
                int carried = Math.Min(length, previousSize / 2);
                _previous[channel].AsSpan(0, carried).CopyTo(output);
                output[carried..].Clear();
                for (int i = Math.Max(0, -shift); i < length; i++)
                {
                    output[i] += block[i + shift];
                }
            }

            block.AsSpan(half, half).CopyTo(_previous[channel]);
        }

        if (previousSize == 0)
        {
            return;
        }

        long first = _clip.Ends[packet] - length;
        _pcmStart = (int)Math.Clamp(_from - first, 0, length);
        _pcmEnd = (int)Math.Clamp(_clip.EndFrame - first, _pcmStart, length);
    }
}
