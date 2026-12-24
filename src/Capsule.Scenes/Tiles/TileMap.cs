using System.Numerics;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tiles;

/// <summary>A tile grid anchored at the world origin, with cell (0, 0) at the top-left.</summary>
/// <remarks>
/// Writing <see cref="Entity.Position"/>, <see cref="Entity.Rotation"/> or <see cref="Entity.Scale"/>
/// throws, and the map takes no <see cref="Entity.Parent"/>. Its own children's local values are world
/// values. Every tile draws in the map's own <see cref="Entity.ZIndex"/> band and follows its
/// <see cref="Entity.ScrollFactor"/> and <see cref="Entity.ScrollOffset"/>, which moves the drawn map where its
/// position cannot. A map whose set has no texture draws nothing and adds no draw
/// work. The map collides only through a <see cref="TileMapCollider2D"/> added to it.
/// <para>
/// A scene document places one by the type key <c>tile-map</c>, whose <c>tiles</c> names a <c>.tilemap.json</c>. The
/// map is built before a subclass constructor body runs. Every map placed from one file reads the same cells, and an
/// edit copies only the blocks of 16 by 16 tiles it changes. An entry with no <c>name</c> takes its file's, as
/// <c>terrain</c> for <c>scenes/hall/terrain.tilemap.json</c>.
/// </para>
/// </remarks>
[TypeKey(Key)]
public class TileMap : Entity
{
    // The type key every logic assembly registers the engine's map under.
    internal const string Key = "tile-map";

    // The slot and TileTransform of every painted cell, which drawing, reading and the collider all use. They are
    // the map file's own until the first edit, and then the map's copy, which copies a block as it writes it.
    private CellBlocks _cells;

    // Whether _cells is still the file's, which every other map placed from it reads.
    private bool _sharesCells;

    /// <summary>The tiles the map paints with.</summary>
    public TileSet TileSet { get; }

    /// <inheritdoc cref="TileSet.TileSize"/>
    public int TileSize => TileSet.TileSize;

    /// <summary>The tile map file a scene document's entry names, or null for a map built in code.</summary>
    [Authorable(Required = true)]
    protected TileMapFile? Tiles { get; set; }

    /// <summary>
    /// Whether the map is built with a <see cref="TileMapCollider2D"/>, false by default. The tile set must then
    /// name a layer, the map's scroll factor stay one and its scroll offset zero.
    /// </summary>
    /// <remarks>Code finds the collider as the map's component, through <c>TryGet</c>.</remarks>
    [Authorable]
    protected bool Collider { get; set; }

    // The map's collider, set while one is attached.
    internal TileMapCollider2D? AttachedCollider { get; set; }

    /// <summary>An empty map of <paramref name="width"/> by <paramref name="height"/> tiles.</summary>
    /// <param name="tileSet">The tiles it paints with.</param>
    /// <param name="width">The map's width in tiles.</param>
    /// <param name="height">The map's height in tiles.</param>
    public TileMap(TileSet tileSet, int width, int height)
        : base(Vector2.Zero)
    {
        ArgumentNullException.ThrowIfNull(tileSet);

        Anchored = true;
        TileSet = tileSet;
        _cells = new CellBlocks(width, height);
        AddRenderer();
    }

    /// <summary>A map built from the file a scene document's entry names.</summary>
    /// <param name="spawn">The placement, which leaves the map at the world origin, unturned and unscaled.</param>
    /// <exception cref="ArgumentException">The placement moves, turns or scales the map, or names no tiles.</exception>
    public TileMap(EntitySpawn spawn)
        : base(spawn)
    {
        if (spawn.Position != Vector2.Zero || spawn.Rotation != 0f || spawn.Scale != Vector2.One)
        {
            throw new ArgumentException(
                "A tile map is anchored at the world origin, unturned and unscaled. Drop its x, y, rotation and scale, and turn single tiles in the tile map file.",
                nameof(spawn));
        }

        if (Tiles is not { } file)
        {
            throw new ArgumentException("A spawn built in code names no tiles. Build the map with its tile set and size, and paint it.", nameof(spawn));
        }

        if (spawn.Name is null)
        {
            string path = spawn.Members.String(TileFiles.Member);
            Name = path[(path.LastIndexOf('/') + 1)..^TileMapFile.Extension.Length];
        }

        Anchored = true;
        TileSet = file.TileSet;
        _cells = file.Cells;
        _sharesCells = true;
        AddRenderer();
        if (Collider)
        {
            Add(new TileMapCollider2D());
        }
    }

    /// <summary>The map's width in tiles.</summary>
    public int Width => _cells.Width;

    /// <summary>The map's height in tiles.</summary>
    public int Height => _cells.Height;

    /// <summary>How many world units the map spans, measured from the world origin.</summary>
    public Vector2 Size => new(Width * TileSize, Height * TileSize);

    // The cells a collision grid reads in place.
    internal CellBlocks Cells => _cells;

    /// <summary>
    /// Returns the tile at a tile coordinate, or null for an empty cell. Every cell painted with one tile returns the
    /// same instance.
    /// </summary>
    /// <example>
    /// <code>
    /// if (map.TileAt(x, y) is Ice ice) { ... }
    /// bool open = map.TileAt(x, y) is null;
    /// </code>
    /// </example>
    public TileType? TileAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        return TileSet.Slots[_cells.ValueAt(x, y)];
    }

    /// <summary>
    /// Returns the tile of the cell a world position falls in, or null where that cell is empty or lies outside
    /// the map.
    /// </summary>
    /// <example>
    /// <code>
    /// bool onIce = map.TileAt(Position + new Vector2(0f, 1f)) is Ice;
    /// </code>
    /// </example>
    public TileType? TileAt(Vector2 position)
    {
        (int x, int y) = CellAt(position);

        return (uint)x < (uint)Width && (uint)y < (uint)Height ? TileSet.Slots[_cells.ValueAt(x, y)] : null;
    }

    /// <summary>Returns how the tile at a tile coordinate is mirrored or turned.</summary>
    public TileTransform TransformAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        return (TileTransform)_cells.VariantAt(x, y);
    }

    // The surface velocity of the tile a cell holds now, turned the way the cell faces, and zero for an empty cell.
    internal Vector2 SurfaceVelocityAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        // A direction maps as a point in a tile of size 0, where each flip negates its axis.
        return TileSet.Slots[_cells.ValueAt(x, y)] is { } tile
            ? TileTransforms.Apply(tile.SurfaceVelocity, 0f, (TileTransform)_cells.VariantAt(x, y))
            : Vector2.Zero;
    }

    /// <summary>
    /// Returns the tile coordinate of the cell a world position falls in. The cell may lie outside the
    /// map, where <see cref="TileAt(int, int)"/> throws.
    /// </summary>
    /// <example>
    /// <code>
    /// var (x, y) = map.CellAt(Position);
    /// TileTransform facing = map.TransformAt(x, y);
    /// </code>
    /// </example>
    public (int X, int Y) CellAt(Vector2 position)
    {
        Guard.Finite(position, nameof(position));

        return (CollisionGrid2D.FloorDiv(position.X, TileSize), CollisionGrid2D.FloorDiv(position.Y, TileSize));
    }

    /// <summary>
    /// Returns the world position of the centre of the cell at a tile coordinate, which may lie outside
    /// the map.
    /// </summary>
    /// <example>
    /// <code>
    /// var (x, y) = map.CellAt(Position);
    /// Vector2 topCentre = map.CellCenter(x, y) - new Vector2(0f, map.TileSize / 2f);
    /// </code>
    /// </example>
    public Vector2 CellCenter(int x, int y)
    {
        float half = TileSize / 2f;

        return new Vector2((x * (float)TileSize) + half, (y * (float)TileSize) + half);
    }

    /// <summary>Returns the cells of a world rectangle whose edges lie on the map's cell boundaries.</summary>
    public TileRegion Region(Rect bounds)
    {
        int left = AlignedCell(bounds.Left, Width);
        int top = AlignedCell(bounds.Top, Height);
        int right = AlignedCell(bounds.Right, Width);
        int bottom = AlignedCell(bounds.Bottom, Height);
        if (right < left || bottom < top)
        {
            throw new ArgumentException("The bounds have reversed edges. Give a rectangle with a nonnegative size.", nameof(bounds));
        }

        return new TileRegion(left, top, right - left, bottom - top);
    }

    /// <summary>Returns the rectangle a region covers in world units.</summary>
    public Rect BoundsOf(TileRegion region)
    {
        RequireOnGrid(region, nameof(region));

        return Rect.FromEdges(region.X * (float)TileSize, region.Y * (float)TileSize,
            region.Right * (float)TileSize, region.Bottom * (float)TileSize);
    }

    /// <summary>Paints every cell of the region with one tile and transform.</summary>
    /// <remarks>Each edit has the same collision and neighbour-rule effects as <see cref="SetTile"/>.</remarks>
    public void SetTiles(TileRegion region, TileKey tile, TileTransform transform = TileTransform.None)
    {
        RequireOnGrid(region, nameof(region));
        Paint(region, PaintIndex(tile, transform), transform);
    }

    /// <summary>Clears every cell of the region.</summary>
    public void ClearTiles(TileRegion region)
    {
        RequireOnGrid(region, nameof(region));
        Paint(region, 0, TileTransform.None);
    }

    /// <summary>Copies a region's tiles and transforms to the destination starting at <paramref name="x"/> and <paramref name="y"/>.</summary>
    /// <remarks>Both maps must paint with one tile set, or with sets read from one file, unless the region is empty. Rule tiles use the destination's neighbours. Regions in the same map may overlap.</remarks>
    public void CopyTiles(TileMap source, TileRegion region, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.RequireOnGrid(region, nameof(region));
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, Width - region.Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, Height - region.Height);

        if (region.Width == 0 || region.Height == 0 || (source == this && x == region.X && y == region.Y))
        {
            return;
        }

        // Two documents each read a set of their own from one file, and only a tile's name holds in both. Every cell is
        // checked before the first is written.
        bool sameSet = source.TileSet == TileSet;
        if (!sameSet)
        {
            bool sameFile = TileSet.Key is { } key && key == source.TileSet.Key;
            foreach ((int sx, int sy) in region)
            {
                if (source.TileAt(sx, sy) is not { } held)
                {
                    continue;
                }

                if (sameFile)
                {
                    PaintIndex(held.Name, source.TransformAt(sx, sy));
                }
                else
                {
                    throw new ArgumentException(
                        $"The source paints \"{held.Name}\" from {Describe(source.TileSet)}, and this map paints from {Describe(TileSet)}. Copy between maps of one tile set.",
                        nameof(source));
                }
            }
        }

        // Traverse away from the destination to preserve source data when the two ranges overlap.
        bool bottomFirst = source == this && y > region.Y;
        bool rightFirst = source == this && y == region.Y && x > region.X;
        for (int row = 0; row < region.Height; row++)
        {
            int dy = bottomFirst ? region.Height - 1 - row : row;
            for (int column = 0; column < region.Width; column++)
            {
                int dx = rightFirst ? region.Width - 1 - column : column;
                int sx = region.X + dx;
                int sy = region.Y + dy;
                int tile = sameSet ? source._cells.ValueAt(sx, sy)
                    : source.TileAt(sx, sy) is { } held ? TileSet.IndexOf(held.Name)
                    : 0;
                Paint(x + dx, y + dy, tile, (TileTransform)source._cells.VariantAt(sx, sy));
            }
        }
    }

    /// <summary>Clears the cell at a tile coordinate.</summary>
    public void RemoveTile(int x, int y)
    {
        _cells.RequireOnGrid(x, y);
        Paint(x, y, 0, TileTransform.None);
    }

    /// <summary>
    /// Changes the tile at a tile coordinate to a tile of the map's set, facing the way
    /// <paramref name="transform"/> says. This sets what the cell draws and collides as.
    /// </summary>
    /// <remarks>
    /// A tile type with <see cref="TileType.Rules"/> picks the cell's look from its neighbours, and a paint that
    /// changes a cell's <see cref="TileType.Terrain"/> repicks the looks of the rule tiles around it.
    /// </remarks>
    /// <param name="x">The tile column.</param>
    /// <param name="y">The tile row.</param>
    /// <param name="tile">A <c>CapsuleAssets</c> member, a tile's name, or its number for a cell of the sheet.</param>
    /// <param name="transform">
    /// How the tile is mirrored or turned. The default paints it as authored, whichever way the cell
    /// faced before.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The map's set has no such tile, or it is a rule tile painted with a transform.
    /// </exception>
    /// <example>
    /// <code>
    /// map.SetTile(x, y, CapsuleAssets.Tilesets.GroundTileSet.Slope, TileTransform.FlipX);
    /// </code>
    /// </example>
    public void SetTile(int x, int y, TileKey tile, TileTransform transform = TileTransform.None)
    {
        _cells.RequireOnGrid(x, y);
        Paint(x, y, PaintIndex(tile, transform), transform);
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        if (TileSet.Texture is { } texture && texture != default)
        {
            assets.Add(texture);
        }
    }

    private int AlignedCell(float edge, int limit)
    {
        double cell = (double)edge / TileSize;
        if (!double.IsFinite(cell) || cell < 0d || cell > limit || cell != Math.Truncate(cell))
        {
            throw new ArgumentException("The bounds must lie on cell edges within the map. Align the rectangle to the grid.", "bounds");
        }

        return (int)cell;
    }

    private void RequireOnGrid(TileRegion region, string parameterName)
    {
        if (region.X < 0 || region.Y < 0 || region.Right > Width || region.Bottom > Height)
        {
            throw new ArgumentOutOfRangeException(parameterName, region, "The region must fit within the map. Check its position and size.");
        }
    }

    // The index of tile in the map's set, which may paint with transform. A set built in code has no key, and takes
    // any set's tile by its name.
    private int PaintIndex(TileKey tile, TileTransform transform)
    {
        if (!TileTransforms.IsDefined(transform))
        {
            throw new ArgumentOutOfRangeException(
                nameof(transform),
                transform,
                $"transform is {(byte)transform}. Use a TileTransform in 0..{TileTransforms.Count - 1}.");
        }

        if (tile.TileSet is { } named && TileSet.Key is { } key && !string.Equals(key, named, StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{tile}\" is a tile of \"{named}\", and this map paints from \"{key}\". Name a tile of its own set.", nameof(tile));
        }

        int index = TileSet.IndexOf(tile.Name);
        if (index < 0)
        {
            string[] names = [.. TileSet.TileTypes[(TileSet.Columns * TileSet.Rows)..].ToArray().Select(static tileType => tileType.Name)];
            string cells = TileSet.Texture is null ? "no numbered tile" : $"the cells 0 to {(TileSet.Columns * TileSet.Rows) - 1}";
            throw new ArgumentException($"{Describe(TileSet)} has no tile \"{tile}\". It has {cells} and {(names.Length == 0 ? "no named tile" : string.Join(", ", names))}.", nameof(tile));
        }

        if (TileSet.Slots[index]!.Rules is not null && transform != TileTransform.None)
        {
            throw new ArgumentException($"\"{tile}\" is a rule tile, which picks its own look. Paint it without a transform.", nameof(transform));
        }

        return index;
    }

    private static string Describe(TileSet set) => set.Key is { } key ? $"\"{key}\"" : "a tile set built in code";

    private void Paint(TileRegion region, int tile, TileTransform transform)
    {
        foreach ((int x, int y) in region)
        {
            Paint(x, y, tile, transform);
        }
    }

    // Paints a cell with the tile at a slot of the set, where slot 0 clears it.
    private void Paint(int x, int y, int tile, TileTransform transform)
    {
        if (TileSet.Rules is not { } rules)
        {
            if (Write(x, y, tile, (int)transform))
            {
                AttachedCollider?.Refresh(x, y);
            }

            return;
        }

        int before = _cells.ValueAt(x, y);
        int value = rules.Pick(_cells, x, y, tile);
        if (!Write(x, y, value, (int)transform))
        {
            return;
        }

        AttachedCollider?.Refresh(x, y);
        if (rules.TerrainOf(value) == rules.TerrainOf(before))
        {
            return;
        }

        // Every look of a tile collides as the tile does. A repicked neighbour leaves the collider as it was.
        for (int side = 0; side < 8; side++)
        {
            (int nx, int ny) = TileRules.Beside(x, y, side);
            if ((uint)nx >= (uint)Width || (uint)ny >= (uint)Height)
            {
                continue;
            }

            int held = _cells.ValueAt(nx, ny);
            if (rules.Reads(held, side))
            {
                Write(nx, ny, rules.Pick(_cells, nx, ny, held), 0);
            }
        }
    }

    // A map of a set with animated tiles draws from its own copy of the table. Two maps may share a set and step apart.
    // A set with no texture draws nothing, and its map adds no renderer.
    private void AddRenderer()
    {
        if (TileSet.Texture is null)
        {
            return;
        }

        ReadOnlyMemory<Sprite?> sprites = TileSet.Sprites;
        TileAnimator? animator = null;
        if (!TileSet.Animations.IsEmpty)
        {
            Sprite?[] own = sprites.ToArray();
            sprites = own;
            animator = new TileAnimator(TileSet.Animations, own);
            Add(animator);
        }

        Add(new VisibleTiles(this, TileSet, sprites, animator));
    }

    // Writes a cell unless it already holds value and variant, and says whether it wrote. The map edits its own copy
    // of the cells, never the file's, and the collider's grid reads the copy from then on.
    private bool Write(int x, int y, int value, int variant)
    {
        if (_cells.ValueAt(x, y) == value && _cells.VariantAt(x, y) == variant)
        {
            return false;
        }

        if (_sharesCells)
        {
            _sharesCells = false;
            _cells = _cells.Share();
            AttachedCollider?.Rebind(_cells);
        }

        _cells.Set(x, y, value, variant);

        return true;
    }

    // Steps each animated tile's clip and writes its current frame into the map's table. It steps with
    // the map, and a held map holds its frames. Each tile counts down the steps its frame has left. A step
    // reads a tile's clip only when its frame ends.
    private sealed class TileAnimator : Component
    {
        private readonly ReadOnlyMemory<TileSet.Animation> _animations;
        private readonly Sprite?[] _sprites;
        private readonly int[] _frames;
        private readonly int[] _stepsLeft;

        // How many steps have shown some tile another frame.
        internal int Frames { get; private set; }

        internal TileAnimator(ReadOnlyMemory<TileSet.Animation> animations, Sprite?[] sprites)
        {
            _animations = animations;
            _sprites = sprites;
            _frames = new int[animations.Length];
            _stepsLeft = new int[animations.Length];
            ReadOnlySpan<TileSet.Animation> entries = animations.Span;
            for (int i = 0; i < entries.Length; i++)
            {
                _stepsLeft[i] = entries[i].Clip.FrameTicks[0];
            }
        }

        protected internal override void OnStep(in StepContext context)
        {
            ReadOnlySpan<TileSet.Animation> entries = _animations.Span;
            int[] stepsLeft = _stepsLeft;
            bool changed = false;
            for (int i = 0; i < stepsLeft.Length; i++)
            {
                if (--stepsLeft[i] > 0)
                {
                    continue;
                }

                SpriteClip clip = entries[i].Clip;
                ReadOnlySpan<int> ticks = clip.FrameTicks;
                int next = _frames[i] + 1 == ticks.Length ? 0 : _frames[i] + 1;
                _frames[i] = next;
                stepsLeft[i] = ticks[next];
                Sprite frame = clip.Frames[next];
                ref Sprite? shown = ref _sprites[entries[i].Tile];
                if (shown != frame)
                {
                    shown = frame;
                    changed = true;
                }
            }

            Frames += changed ? 1 : 0;
        }
    }

    // The sprite table is indexed by slot. The map's cells are read on each draw, since an edit replaces them.
    private sealed class VisibleTiles(TileMap map, TileSet set, ReadOnlyMemory<Sprite?> sprites, TileAnimator? animator)
        : Renderer, ITileSource
    {
        // How many cell blocks run along one side of a chunk.
        private const int BlocksPerChunk = 1 << (TileRun.ChunkShift - CellBlocks.BlockShift);

        // Whether each slot animates, or null for a map with no animated tile.
        private readonly bool[]? _animates = Animates(set);

        // The tint and flash the map was last drawn under.
        private (ColorRgba Tint, ColorRgba Flash) _style = (ColorRgba.White, default);

        TextureHandle ITileSource.Texture => set.Texture!.Value;

        // Draws only the cells the camera's swept bounds reach, row by row, and skips each stretch of a row whose
        // block holds nothing. Every cell drawn meets the bounds the view culls against, and the view's own test
        // is skipped. A row is written straight into the view's list, which is sized for it once. A view that
        // retains tiles takes the chunks those cells lie in instead, while the map's tint and flash hold from its
        // last draw. A changing style writes the cells, as a chunk styled one way serves no other.
        protected internal override void Draw(FrameView view)
        {
            ArgumentNullException.ThrowIfNull(view);

            (ColorRgba, ColorRgba) style = view.Style;
            bool steady = style == _style;
            _style = style;
            (int minX, int minY, int maxX, int maxY) = VisibleBounds(view.Camera);
            if (minX >= maxX)
            {
                return;
            }

            if (view.RetainsDrawState && steady)
            {
                DrawChunks(view, minX, minY, maxX, maxY);
                return;
            }

            CellBlocks cells = map._cells;
            ReadOnlySpan<Sprite?> table = sprites.Span;
            for (int y = minY; y < maxY; y++)
            {
                Span<SpriteIntent> row = view.Reserve(maxX - minX);
                view.Keep(maxX - minX, WriteRow(cells, table, y, minX, maxX, row));
            }
        }

        int ITileSource.Write(int minX, int minY, int maxX, int maxY, Span<SpriteIntent> written, out bool animated)
        {
            CellBlocks cells = map._cells;
            ReadOnlySpan<Sprite?> table = sprites.Span;
            int count = 0;
            animated = false;
            maxX = Math.Min(maxX, cells.Width);
            maxY = Math.Min(maxY, cells.Height);
            for (int y = minY; y < maxY; y++)
            {
                count += WriteRow(cells, table, y, minX, maxX, written[count..]);
                for (int x = minX; _animates is not null && x < maxX; x++)
                {
                    animated |= _animates[cells.ValueAt(x, y)];
                }
            }

            return count;
        }

        private static bool[]? Animates(TileSet set)
        {
            if (set.Animations.IsEmpty)
            {
                return null;
            }

            bool[] animates = new bool[set.Slots.Length];
            foreach (TileSet.Animation animation in set.Animations.Span)
            {
                animates[animation.Tile] = true;
            }

            return animates;
        }

        // Names each chunk the bounds reach that holds a block, with the stamps of its blocks and of the map's frames.
        private void DrawChunks(FrameView view, int minX, int minY, int maxX, int maxY)
        {
            CellBlocks cells = map._cells;
            int frames = animator?.Frames ?? 0;
            float span = TileRun.ChunkSize * (float)set.TileSize;
            for (int y = minY >> TileRun.ChunkShift; y <= (maxY - 1) >> TileRun.ChunkShift; y++)
            {
                int by = y * BlocksPerChunk;
                int byEnd = Math.Min(cells.BlocksHigh, by + BlocksPerChunk);
                for (int x = minX >> TileRun.ChunkShift; x <= (maxX - 1) >> TileRun.ChunkShift; x++)
                {
                    int bx = x * BlocksPerChunk;
                    int bxEnd = Math.Min(cells.BlocksWide, bx + BlocksPerChunk);
                    if (Holds(cells, bx, by, bxEnd, byEnd))
                    {
                        int left = x << TileRun.ChunkShift;
                        int top = y << TileRun.ChunkShift;
                        TileRun run = new(
                            this,
                            x,
                            y,
                            cells.StampOf(bx, by, bxEnd, byEnd),
                            frames,
                            Math.Max(minX, left),
                            Math.Max(minY, top),
                            Math.Min(maxX, left + TileRun.ChunkSize),
                            Math.Min(maxY, top + TileRun.ChunkSize));
                        view.AddTiles(in run, Rect.FromEdges(x * span, y * span, (x + 1) * span, (y + 1) * span));
                    }
                }
            }
        }

        private static bool Holds(CellBlocks cells, int bx, int by, int bxEnd, int byEnd)
        {
            for (int row = by; row < byEnd; row++)
            {
                for (int column = bx; column < bxEnd; column++)
                {
                    if (cells.BlockAt(column, row) is not null)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // Writes the sprite of each drawn cell of row y from minX up to maxX to the front of row, skipping each block
        // that holds nothing, and returns how many it wrote.
        private int WriteRow(CellBlocks cells, ReadOnlySpan<Sprite?> table, int y, int minX, int maxX, Span<SpriteIntent> row)
        {
            Vector2 size = new(set.TileSize, set.TileSize);
            int written = 0;
            for (int bx = minX >> CellBlocks.BlockShift; bx <= (maxX - 1) >> CellBlocks.BlockShift; bx++)
            {
                if (cells.BlockAt(bx, y >> CellBlocks.BlockShift) is not { } block)
                {
                    continue;
                }

                int end = Math.Min(maxX, (bx + 1) << CellBlocks.BlockShift);
                for (int x = Math.Max(minX, bx << CellBlocks.BlockShift); x < end; x++)
                {
                    int cell = CellBlocks.CellOf(x, y);
                    if (table[block.Values[cell]] is not { } sprite)
                    {
                        continue;
                    }

                    // Terrain never moves, and its frames pivot on their centre. The cell's centre serves
                    // as both ends of the interpolation, and a mirror or turn stays inside the cell.
                    Vector2 centre = map.CellCenter(x, y);
                    ref readonly TileTransforms.Pose pose = ref TileTransforms.PoseOf((TileTransform)block.VariantAt(cell));
                    row[written++] = new SpriteIntent(
                        sprite,
                        centre,
                        centre,
                        pose.Rotation,
                        pose.Rotation,
                        size,
                        pose.FlipX,
                        pose.FlipY,
                        ColorRgba.White);
                }
            }

            return written;
        }

        // Uses the camera's swept bounds instead of its settled region, because the renderer interpolates
        // the camera and a tile the camera only reaches mid-step must still be drawn this frame.
        private (int MinX, int MinY, int MaxX, int MaxY) VisibleBounds(CameraView camera)
        {
            Rect swept = camera.SweptBounds;

            if (!(camera.Size.X > 0f) || !(camera.Size.Y > 0f) || swept.IsEmpty)
            {
                return default;
            }

            return (
                (int)MathF.Floor(ToTiles(swept.Left, map.Width)),
                (int)MathF.Floor(ToTiles(swept.Top, map.Height)),
                (int)MathF.Ceiling(ToTiles(swept.Right, map.Width)),
                (int)MathF.Ceiling(ToTiles(swept.Bottom, map.Height)));
        }

        // A world coordinate in tiles, clamped to the map's extent on that axis.
        private float ToTiles(float boundary, int limit) => Math.Clamp(boundary / set.TileSize, 0f, limit);
    }
}
