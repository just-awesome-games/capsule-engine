namespace Capsule.Tiles;

/// <summary>A rectangle of tile coordinates, enumerated across each row from top to bottom.</summary>
public readonly record struct TileRegion
{
    /// <summary>The column of the first cell.</summary>
    public int X { get; }

    /// <summary>The row of the first cell.</summary>
    public int Y { get; }

    /// <summary>The number of columns.</summary>
    public int Width { get; }

    /// <summary>The number of rows.</summary>
    public int Height { get; }

    /// <summary>A rectangle starting at <paramref name="x"/> and <paramref name="y"/> with a nonnegative size.</summary>
    public TileRegion(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if ((long)x + width > int.MaxValue || (long)y + height > int.MaxValue)
        {
            throw new ArgumentException("The region's exclusive end must fit in a tile coordinate. Reduce its size.");
        }

        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>The first column past the region.</summary>
    public int Right => X + Width;

    /// <summary>The first row past the region.</summary>
    public int Bottom => Y + Height;

    /// <summary>The one-row region at a zero-based index within this region.</summary>
    public TileRegion Row(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Height);

        return new TileRegion(X, Y + index, Width, 1);
    }

    /// <summary>The one-column region at a zero-based index within this region.</summary>
    public TileRegion Column(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Width);

        return new TileRegion(X + index, Y, 1, Height);
    }

    /// <summary>Walks the region's cells without allocating.</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>A walk over a region's cells.</summary>
    public struct Enumerator
    {
        private readonly TileRegion _region;
        private int _x;
        private int _y;

        /// <summary>The current cell's column and row.</summary>
        public (int X, int Y) Current { get; private set; }

        internal Enumerator(TileRegion region)
        {
            _region = region;
            _x = region.X;
            _y = region.Y;
        }

        /// <summary>Advances to the next cell and returns whether there is one.</summary>
        public bool MoveNext()
        {
            if (_region.Width == 0 || _y == _region.Bottom)
            {
                return false;
            }

            Current = (_x, _y);
            if (++_x == _region.Right)
            {
                _x = _region.X;
                _y++;
            }

            return true;
        }
    }
}
