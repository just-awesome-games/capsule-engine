using System.Buffers.Binary;
using System.Numerics;

namespace Capsule.Audio;

// Reads one Vorbis packet's bits, least significant first as the format packs them (spec section 2).
// A read that runs past the packet's last bit sets Ended, the format's end-of-packet condition, and its
// value means nothing. The decoder checks Ended and answers as the spec says for wherever it falls.
//
// A peek loads eight bytes at once. The array must hold Slack bytes past the packet's end for it. Every
// packet OggPackets unpacks has at least 27, because unpacking took a page header of that length out
// from behind it.
internal ref struct VorbisBits
{
    // The bytes a peek at the packet's last bit reads past its end.
    internal const int Slack = sizeof(ulong) - 1;

    private readonly byte[] _data;
    private readonly long _end;
    private long _position;

    internal VorbisBits(byte[] data, int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, data.Length - Slack);

        _data = data;
        _end = (long)end << 3;
        _position = (long)start << 3;
    }

    // Whether a read ran past the packet's last bit.
    internal readonly bool Ended => _position > _end;

    // The bits from the current position on, at least 57 of them, without consuming any. Zero once the
    // packet is spent.
    internal readonly ulong Peek() =>
        _position < _end ? BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan((int)(_position >> 3))) >> (int)(_position & 7) : 0;

    // The next count bits as an unsigned number, for a count of 0 to 32.
    internal uint Read(int count)
    {
        uint value = (uint)(Peek() & ((1UL << count) - 1));
        _position += count;

        return value;
    }

    internal bool ReadFlag() => Read(1) != 0;

    // The bits left before the packet's end.
    internal readonly long Remaining => Math.Max(0, _end - _position);

    internal void Skip(int count) => _position += count;

    // Spends the packet, as bits that begin no codeword do.
    internal void End() => _position = _end + 1;

    // The bits an unsigned value of up to value needs: ilog in spec section 9.2.1.
    internal static int Log(int value) => 32 - BitOperations.LeadingZeroCount((uint)value);
}
