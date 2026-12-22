using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Capsule.Physics;

// A grid's cells, each a value and a variant, kept in square blocks of BlockSize cells a side. Every cell
// outside a block holds value 0 with variant 0. A block emptied by writes stays allocated for the next paint and
// reads as absent, and a written block holds its variants once one of them is nonzero. A loaded block keeps what
// its file gave it, empty cells and zero variants included.
// A copy made by Share reads its source's blocks until it writes one, and the source is never written.
internal sealed class CellBlocks
{
    internal const int BlockShift = 4;
    internal const int BlockSize = 1 << BlockShift;
    internal const int BlockArea = BlockSize * BlockSize;

    // The largest value a cell holds.
    internal const int MaxValue = ushort.MaxValue;

    private const int Mask = BlockSize - 1;

    // Row-major, BlocksWide per row, null where no block was ever written.
    private readonly Block?[] _blocks;

    // The storage this one was shared from, whose blocks it reads until it writes them, or null.
    private readonly CellBlocks? _source;

    // The count of writes made when each block was last written. A copy carries on its source's count,
    // and the source is never written again. A block's stamp only grows.
    private readonly int[] _stamps;
    private int _writes;

    // Cells across.
    internal int Width { get; }

    // Cells down.
    internal int Height { get; }

    internal int BlocksWide { get; }

    internal int BlocksHigh { get; }

    internal CellBlocks(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        Width = width;
        Height = height;
        BlocksWide = ((width - 1) >> BlockShift) + 1;
        BlocksHigh = ((height - 1) >> BlockShift) + 1;
        _blocks = new Block?[BlocksWide * BlocksHigh];
        _stamps = new int[_blocks.Length];
    }

    private CellBlocks(CellBlocks source)
    {
        Width = source.Width;
        Height = source.Height;
        BlocksWide = source.BlocksWide;
        BlocksHigh = source.BlocksHigh;
        _blocks = [.. source._blocks];
        _stamps = [.. source._stamps];
        _writes = source._writes;
        _source = source;
    }

    // How many blocks are allocated, emptied ones included.
    internal int AllocatedBlocks
    {
        get
        {
            int count = 0;
            foreach (Block? block in _blocks)
            {
                count += block is null ? 0 : 1;
            }

            return count;
        }
    }

    // The cell's position within its block.
    internal static int CellOf(int x, int y) => ((y & Mask) << BlockShift) | (x & Mask);

    // A copy that reads these cells until it writes one. This storage is never written through it.
    internal CellBlocks Share() => new(this);

    // Every painted block after its place, which Load reads back. A value is little-endian, as every platform the engine
    // runs on holds it.
    internal void Save(BinaryWriter writer)
    {
        writer.Write(Width);
        writer.Write(Height);
        writer.Write(_blocks.Count(static block => block is { Empty: false }));
        for (int index = 0; index < _blocks.Length; index++)
        {
            if (_blocks[index] is { Empty: false } block)
            {
                writer.Write(index);
                block.Save(writer);
            }
        }
    }

    internal static CellBlocks Load(BinaryReader reader)
    {
        CellBlocks cells = new(reader.ReadInt32(), reader.ReadInt32());
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            int index = reader.ReadInt32();
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)cells._blocks.Length, nameof(index));
            cells._blocks[index] = Block.Load(reader);
        }

        return cells;
    }

    // The block holding the cells of block column bx and block row by, or null where they hold nothing.
    internal Block? BlockAt(int bx, int by) => _blocks[(by * BlocksWide) + bx] is { Empty: false } block ? block : null;

    // The latest stamp of the blocks from block column bx and block row by up to bxEnd and byEnd. It grows with every
    // write to any of them, and stays put while none is written.
    internal int StampOf(int bx, int by, int bxEnd, int byEnd)
    {
        int stamp = 0;
        for (int row = by; row < byEnd; row++)
        {
            foreach (int written in _stamps.AsSpan((row * BlocksWide) + bx, bxEnd - bx))
            {
                stamp = Math.Max(stamp, written);
            }
        }

        return stamp;
    }

    // The caller checks the cell lies on the grid.
    internal int ValueAt(int x, int y) => _blocks[BlockIndex(x, y)] is { } block ? block.Values[CellOf(x, y)] : 0;

    internal int VariantAt(int x, int y) => _blocks[BlockIndex(x, y)] is { } block ? block.VariantAt(CellOf(x, y)) : 0;

    // The cell's value * stride + its variant, read with one block lookup.
    internal int KeyAt(int x, int y, int stride)
    {
        if (_blocks[BlockIndex(x, y)] is not { } block)
        {
            return 0;
        }

        int cell = CellOf(x, y);

        return (block.Values[cell] * stride) + block.VariantAt(cell);
    }

    // Writes the key KeyAt reads for each cell of row y, from x = 0 on, into keys, which spans the row.
    internal void KeysInRow(int y, int stride, Span<int> keys)
    {
        int blockRow = (y >> BlockShift) * BlocksWide;
        int first = (y & Mask) << BlockShift;
        for (int bx = 0; bx < BlocksWide; bx++)
        {
            int x = bx << BlockShift;
            Span<int> part = keys.Slice(x, Math.Min(BlockSize, Width - x));
            if (_blocks[blockRow + bx] is not { } block)
            {
                part.Clear();
                continue;
            }

            ReadOnlySpan<ushort> values = block.Values;
            for (int index = 0; index < part.Length; index++)
            {
                part[index] = (values[first + index] * stride) + block.VariantAt(first + index);
            }
        }
    }

    // Finds the first cell, block by block, whose value is values or more or whose variant is variants or more.
    internal bool TryFindBeyond(int values, int variants, out int x, out int y)
    {
        for (int index = 0; index < _blocks.Length; index++)
        {
            if (_blocks[index] is not { } block)
            {
                continue;
            }

            for (int cell = 0; cell < BlockArea; cell++)
            {
                if (block.Values[cell] >= values || block.VariantAt(cell) >= variants)
                {
                    x = ((index % BlocksWide) << BlockShift) + (cell & Mask);
                    y = ((index / BlocksWide) << BlockShift) + (cell >> BlockShift);
                    return true;
                }
            }
        }

        (x, y) = (0, 0);
        return false;
    }

    internal void RequireOnGrid(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
    }

    // Writes a cell the caller checked lies on the grid, with a value in 0..MaxValue. A block is allocated on
    // its first nonzero cell and kept when its last one clears.
    internal void Set(int x, int y, int value, int variant)
    {
        int index = BlockIndex(x, y);
        Block? block = _blocks[index];
        if (block is null)
        {
            if (value == 0 && variant == 0)
            {
                return;
            }

            block = _blocks[index] = new Block();
        }
        else if (_source is not null && ReferenceEquals(block, _source._blocks[index]))
        {
            block = _blocks[index] = block.Clone();
        }

        block.Write(CellOf(x, y), (ushort)value, (byte)variant);
        _stamps[index] = ++_writes;
    }

    private int BlockIndex(int x, int y) => ((y >> BlockShift) * BlocksWide) + (x >> BlockShift);

    // One block's cells, row-major within the block.
    internal sealed class Block
    {
        internal Cells Values;

        // Allocated with the first nonzero variant.
        private byte[]? _variants;

        // How many cells hold a nonzero value or variant.
        private int _painted;

        // Whether every cell holds value 0 with variant 0.
        internal bool Empty => _painted == 0;

        // Whether the block has allocated its variants.
        internal bool HoldsVariants => _variants is not null;

        internal int VariantAt(int cell) => _variants is { } variants ? variants[cell] : 0;

        internal Block Clone() => new() { Values = Values, _variants = _variants is { } variants ? [.. variants] : null, _painted = _painted };

        // The block's values, then whether any cell has a variant and those variants.
        internal void Save(BinaryWriter writer)
        {
            writer.Write(MemoryMarshal.AsBytes<ushort>(Values));
            writer.Write(_variants is not null);
            writer.Write(_variants ?? []);
        }

        internal static Block Load(BinaryReader reader)
        {
            Block block = new();
            reader.ReadExactly(MemoryMarshal.AsBytes((Span<ushort>)block.Values));
            if (reader.ReadBoolean())
            {
                block._variants = new byte[BlockArea];
                reader.ReadExactly(block._variants);
            }

            for (int cell = 0; cell < BlockArea; cell++)
            {
                block._painted += block.Values[cell] != 0 || block.VariantAt(cell) != 0 ? 1 : 0;
            }

            return block;
        }

        internal void Write(int cell, ushort value, byte variant)
        {
            bool was = Values[cell] != 0 || VariantAt(cell) != 0;
            Values[cell] = value;
            if (variant != 0 || _variants is not null)
            {
                _variants ??= new byte[BlockArea];
                _variants[cell] = variant;
            }

            _painted += (value != 0 || variant != 0 ? 1 : 0) - (was ? 1 : 0);
        }
    }

    [InlineArray(BlockArea)]
    internal struct Cells
    {
        private ushort _element;
    }
}
