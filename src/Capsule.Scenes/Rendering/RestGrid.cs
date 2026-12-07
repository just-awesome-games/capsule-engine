using System.Numerics;

namespace Capsule.Rendering;

// The renderers at rest, filed by where they reach. A frame reads only the cells its view touches and passes
// the rest by without visiting them.
//
// Each scroll factor the scene rests under is a layer of square cells. A renderer is filed in the cell holding
// the centre of its reach. A reach no larger than a cell then lies within half a cell of that cell. A larger
// reach, or an empty one, is filed under its layer's large cell, which every look reads.
//
// The cells hash into a table of buckets, and each bucket chains its entries through one shared array. Two
// cells sharing a bucket cost a look a few extra tests but never a wrong answer, because every entry is tested
// against the view exactly. The arrays grow only when more renderers are filed than ever before.
internal sealed class RestGrid
{
    private const int None = -1;

    // Marks the large cell, which no position reaches.
    private const int Large = int.MinValue;

    private Entry[] _entries = [];
    private int[] _buckets = [];

    // Entries past this were never used. Below it, a freed entry heads a chain of free ones.
    private int _used;
    private int _free = None;

    // Set by the first renderer filed after the grid empties, from the region it was culled against.
    private float _cellSize;

    // How many renderers are filed, and how many submissions they stand for.
    internal int Count { get; private set; }

    internal int Offers { get; private set; }

    // Every entry ever used. A free one holds no renderer.
    internal ReadOnlySpan<Entry> Entries => _entries.AsSpan(0, _used);

    // Grows the arrays to hold this many renderers.
    internal void Reserve(int renderers)
    {
        if (renderers > _entries.Length)
        {
            Grow((int)BitOperations.RoundUpToPowerOf2((uint)renderers));
        }
    }

    // Files a renderer at rest under a layer, with the reach of its offers and how many it made. regionSize is
    // the size of the region it was culled against.
    internal void File(Renderer renderer, in Rect reach, int layer, int offers, Vector2 regionSize)
    {
        // A cell is a unit wide at least. A region of zero size would otherwise give cells of zero, file every reach
        // under the large cell and divide by zero on every look.
        if (Count == 0)
        {
            _cellSize = MathF.Max(Math.Max(regionSize.X, regionSize.Y) / 2f, 1f);
        }

        if (_free == None && _used == _entries.Length)
        {
            Grow(Math.Max(16, _entries.Length * 2));
        }

        int slot;
        if (_free != None)
        {
            slot = _free;
            _free = _entries[slot].Next;
        }
        else
        {
            slot = _used++;
        }

        _entries[slot] = new Entry { Reach = reach, Renderer = renderer, Layer = layer, Offers = offers };
        Link(slot);

        renderer.FileAt(slot);
        Count++;
        Offers += offers;
    }

    // Takes a filed renderer out of the grid.
    internal void Take(Renderer renderer) => Take(renderer.RestSlot);

    // Takes out every renderer under a layer whose reach the region reaches.
    internal void TakeReached(int layer, in Rect region, List<Renderer> into)
    {
        if (Count == 0)
        {
            return;
        }

        TakeReached(new Cell(layer, Large, Large), in region, into);

        // A reach filed in a cell lies within half a cell of it. The cells to read are those the region touches
        // once widened by half a cell.
        float half = _cellSize / 2f;
        int left = CellOf(region.Left - half);
        int right = CellOf(region.Right + half);
        int top = CellOf(region.Top - half);
        int bottom = CellOf(region.Bottom + half);

        // A region spanning more cells than there are entries, as a camera zoomed far out frames, reads the entries instead.
        if (((long)right - left + 1) * ((long)bottom - top + 1) > _used)
        {
            for (int slot = 0; slot < _used; slot++)
            {
                ref Entry entry = ref _entries[slot];
                if (entry.Renderer is not null && entry.Layer == layer && entry.Reach.Intersects(in region))
                {
                    into.Add(entry.Renderer);
                    Take(slot);
                }
            }

            return;
        }

        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                TakeReached(new Cell(layer, x, y), in region, into);
            }
        }
    }

    // Takes out every renderer under a layer.
    internal void TakeLayer(int layer, List<Renderer> into)
    {
        for (int slot = 0; slot < _used && Count > 0; slot++)
        {
            ref Entry entry = ref _entries[slot];
            if (entry.Renderer is not null && entry.Layer == layer)
            {
                into.Add(entry.Renderer);
                Take(slot);
            }
        }
    }

    // Takes out every renderer filed.
    internal void TakeAll(List<Renderer> into)
    {
        for (int slot = 0; slot < _used; slot++)
        {
            if (_entries[slot].Renderer is { } renderer)
            {
                into.Add(renderer);
                Take(slot);
            }
        }

        _used = 0;
        _free = None;
    }

    // The cell a reach is filed in.
    private Cell CellOf(in Rect reach, int layer)
    {
        Vector2 size = reach.Size;

        return reach.IsEmpty || size.X > _cellSize || size.Y > _cellSize
            ? new Cell(layer, Large, Large)
            : new Cell(layer, CellOf(reach.Center.X), CellOf(reach.Center.Y));
    }

    private int CellOf(float coordinate) => (int)Math.Clamp(MathF.Floor(coordinate / _cellSize), int.MinValue / 2, int.MaxValue / 2);

    private int BucketOf(Cell cell) =>
        (int)(((uint)cell.X * 73856093u) ^ ((uint)cell.Y * 19349663u) ^ ((uint)cell.Layer * 83492791u)) & (_buckets.Length - 1);

    // Reads one bucket and takes out each entry of the cell's layer whose reach the region reaches. An entry
    // there from another cell of the layer that the region reaches is taken too, which is as correct.
    private void TakeReached(Cell cell, in Rect region, List<Renderer> into)
    {
        int slot = _buckets[BucketOf(cell)];
        while (slot != None)
        {
            ref Entry entry = ref _entries[slot];
            int next = entry.Next;
            if (entry.Layer == cell.Layer && entry.Reach.Intersects(in region))
            {
                into.Add(entry.Renderer!);
                Take(slot);
            }

            slot = next;
        }
    }

    private void Take(int slot)
    {
        ref Entry entry = ref _entries[slot];
        Unlink(slot);
        entry.Renderer!.FileAt(None);
        Count--;
        Offers -= entry.Offers;

        entry = new Entry { Next = _free };
        _free = slot;
    }

    // Puts an entry at the head of its bucket's chain.
    private void Link(int slot)
    {
        ref Entry entry = ref _entries[slot];
        ref int head = ref _buckets[BucketOf(CellOf(in entry.Reach, entry.Layer))];
        entry.Previous = None;
        entry.Next = head;
        if (head != None)
        {
            _entries[head].Previous = slot;
        }

        head = slot;
    }

    private void Unlink(int slot)
    {
        ref Entry entry = ref _entries[slot];
        if (entry.Previous != None)
        {
            _entries[entry.Previous].Next = entry.Next;
        }
        else
        {
            _buckets[BucketOf(CellOf(in entry.Reach, entry.Layer))] = entry.Next;
        }

        if (entry.Next != None)
        {
            _entries[entry.Next].Previous = entry.Previous;
        }
    }

    // A bucket for each entry keeps the chains short. Growing the table moves every entry to its new bucket.
    private void Grow(int capacity)
    {
        Array.Resize(ref _entries, capacity);
        _buckets = new int[capacity];
        Array.Fill(_buckets, None);
        for (int slot = 0; slot < _used; slot++)
        {
            if (_entries[slot].Renderer is not null)
            {
                Link(slot);
            }
        }
    }

    private readonly record struct Cell(int Layer, int X, int Y);

    // A filed renderer with the reach and count of its offers. A free entry holds no renderer, and its Next
    // names the next free one.
    internal struct Entry
    {
        internal Rect Reach;
        internal Renderer? Renderer;
        internal int Layer;
        internal int Offers;
        internal int Next;
        internal int Previous;
    }
}
