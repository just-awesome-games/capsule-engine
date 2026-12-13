using System.Diagnostics.CodeAnalysis;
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
/// position cannot. A map whose grid has no texture draws nothing and adds no draw
/// work. The map collides only through a <see cref="TileMapCollider2D"/> added to it.
/// <para>
/// The map shares its grid's cells, and an edit copies only the blocks of 16 by 16 tiles it changes. The
/// <see cref="TileGrid"/> is never written, and every scene composed from one document holds the grid its first
/// composition built.
/// </para>
/// <para>
/// A scene document places one by the type key <c>tile-map</c>. The map is built from its authorable
/// members before a subclass constructor body runs.
/// </para>
/// </remarks>
[TypeKey(Key)]
public class TileMap : Entity
{
    // The type key every logic assembly registers the engine's map under.
    internal const string Key = "tile-map";

    private TileGrid _grid;

    // The palette index and TileTransform of every painted cell, which drawing, reading and the collider all
    // use. They are the grid's own until the first edit, and then the map's copy, which copies a block as it writes it.
    private CellBlocks _cells;

    // Null for a map whose grid has no texture.
    private VisibleTiles? _tiles;

    /// <summary>The edge length of one tile in world units, which also equals its edge in atlas pixels.</summary>
    [Authorable(Required = true)]
    public int TileSize { get; protected set; }

    /// <summary>Grid width in tiles.</summary>
    [Authorable(Required = true)]
    public int Width { get; protected set; }

    /// <summary>Grid height in tiles.</summary>
    [Authorable(Required = true)]
    public int Height { get; protected set; }

    /// <summary>The texture every drawn tile is cut from, or null for a map that draws nothing.</summary>
    [Authorable]
    protected TextureHandle? Texture { get; set; }

    /// <summary>
    /// How many cells wide <see cref="Texture"/> is, and 0 without one. Cell numbers run across a row of this
    /// many and then wrap to the next row.
    /// </summary>
    [Authorable]
    protected int Columns { get; set; }

    /// <summary>
    /// The palette every tile indexes. Index 0 is a plain <see cref="TileType"/> named
    /// <see cref="TileGrid.EmptyTileName"/>, and names are unique.
    /// </summary>
    /// <remarks>
    /// Each entry composes a <see cref="TileType"/>, or the subclass its <c>type</c> names, and
    /// <see cref="TileAt(int, int)"/> and <c>TileContact2D.Type</c> return that instance. The palette is read once
    /// per document, and every scene composed from that document holds the same instances.
    /// </remarks>
    [Authorable(Required = true)]
    protected ReadOnlyMemory<TileType> TileTypes { get; set; }

    /// <summary>
    /// Every tile's palette index, <see cref="Width"/> * <see cref="Height"/> of them, row by row from the top-left.
    /// The build ships them compiled into blocks, and a map composed from a built document finds this member empty.
    /// </summary>
    [Authorable]
    protected ReadOnlyMemory<int> Tiles { get; set; }

    /// <summary>
    /// How each tile in <see cref="Tiles"/> is mirrored or turned, as its <see cref="TileTransform"/> value, or
    /// null for every tile as authored. 1 mirrors it left to right, 2 top to bottom, 4 swaps its axes before
    /// either, and the sum combines them.
    /// </summary>
    [Authorable]
    protected ReadOnlyMemory<int>? Transforms { get; set; }

    /// <summary>
    /// Whether the map is built with a <see cref="TileMapCollider2D"/>, false by default. The palette must then
    /// name a layer, the map's scroll factor stay one and its scroll offset zero.
    /// </summary>
    /// <remarks>Code finds the collider as the map's component, through <c>TryGet</c>.</remarks>
    [Authorable]
    protected bool Collider { get; set; }

    // The map's collider, set while one is attached.
    internal TileMapCollider2D? AttachedCollider { get; set; }

    /// <param name="grid">The grid to hold and draw. Its palette decides what each tile looks like.</param>
    public TileMap(TileGrid grid)
        : base(Vector2.Zero)
    {
        ArgumentNullException.ThrowIfNull(grid);

        Anchored = true;
        Build(grid);
    }

    /// <summary>A map built from the members a scene document authors.</summary>
    /// <param name="spawn">The placement, which leaves the map at the world origin, unturned and unscaled.</param>
    /// <exception cref="ArgumentException">The placement moves, turns or scales the map, or its members describe no valid grid.</exception>
    public TileMap(EntitySpawn spawn)
        : base(spawn)
    {
        if (spawn.Position != Vector2.Zero || spawn.Rotation != 0f || spawn.Scale != Vector2.One)
        {
            throw new ArgumentException(
                "A tile map is anchored at the world origin, unturned and unscaled. Drop its x, y, rotation and scale, and turn single tiles with transforms.",
                nameof(spawn));
        }

        Anchored = true;

        // The document's first composition builds the grid, and every later one holds that grid. Each one reads
        // the key of the compiled blocks, which only the first decodes.
        bool compiled = spawn.Members.Has(CompiledTiles.Key);
        Build(spawn.Members.Whole<TileGrid>() ?? spawn.Members.KeepWhole(compiled && CompiledCells(spawn.Members) is { } cells
            ? new TileGrid(TileSize, Width, Height, TileTypes, cells, Texture, Columns)
            : new TileGrid(TileSize, Width, Height, TileTypes, Tiles, Texture, Columns, Transforms)));
        if (Collider)
        {
            Add(new TileMapCollider2D());
        }
    }

    /// <summary>How many world units the grid spans, measured from the world origin.</summary>
    public Vector2 Size => new(Width * TileSize, Height * TileSize);

    internal TileGrid Grid => _grid;

    // The cells a collision grid reads in place.
    internal CellBlocks Cells => _cells;

    /// <summary>
    /// Returns the palette entry at a tile coordinate, and the entry named <see cref="TileGrid.EmptyTileName"/>
    /// where the map is empty. Every cell painted with one entry returns the same instance.
    /// </summary>
    /// <example>
    /// <code>
    /// if (map.TileAt(x, y) is Ice ice) { ... }
    /// bool open = map.TileAt(x, y).Name == TileGrid.EmptyTileName;
    /// </code>
    /// </example>
    public TileType TileAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        return _grid.Slots[_cells.ValueAt(x, y)];
    }

    /// <summary>
    /// Returns the palette entry of the cell a world position falls in, or null where the position lies
    /// outside the map.
    /// </summary>
    /// <example>
    /// <code>
    /// bool onIce = map.TileAt(Position + new Vector2(0f, 1f)) is Ice;
    /// </code>
    /// </example>
    public TileType? TileAt(Vector2 position)
    {
        (int x, int y) = CellAt(position);

        return (uint)x < (uint)Width && (uint)y < (uint)Height ? _grid.Slots[_cells.ValueAt(x, y)] : null;
    }

    /// <summary>Returns how the tile at a tile coordinate is mirrored or turned.</summary>
    public TileTransform TransformAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        return (TileTransform)_cells.VariantAt(x, y);
    }

    // The surface velocity of the tile a cell holds now, turned the way the cell faces.
    internal Vector2 SurfaceVelocityAt(int x, int y)
    {
        _cells.RequireOnGrid(x, y);

        // A direction maps as a point in a tile of size 0, where each flip negates its axis.
        return TileTransforms.Apply(_grid.Slots[_cells.ValueAt(x, y)].SurfaceVelocity, 0f, (TileTransform)_cells.VariantAt(x, y));
    }

    /// <summary>
    /// Returns the tile coordinate of the cell a world position falls in. The cell may lie outside the
    /// map, where <see cref="TileAt(int, int)"/> throws.
    /// </summary>
    /// <example>
    /// <code>
    /// var (x, y) = map.CellAt(Position);
    /// string tile = map.TileAt(x, y).Name;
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
    public void SetTiles(TileRegion region, string name, TileTransform transform = TileTransform.None)
    {
        RequireOnGrid(region, nameof(region));
        ValidatePaint(name, transform);
        int palette = PaintIndex(name, transform);
        foreach ((int x, int y) in region)
        {
            Paint(x, y, palette, transform);
        }
    }

    /// <summary>Clears every cell of the region.</summary>
    public void ClearTiles(TileRegion region) => SetTiles(region, TileGrid.EmptyTileName);

    /// <summary>Copies a region's tile names and transforms to the destination starting at <paramref name="x"/> and <paramref name="y"/>.</summary>
    /// <remarks>The destination palette must contain every copied name. Rule tiles use the destination's neighbours. Regions in the same map may overlap.</remarks>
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

        foreach ((int sx, int sy) in region)
        {
            int sourceValue = source._cells.ValueAt(sx, sy);
            var transform = (TileTransform)source._cells.VariantAt(sx, sy);
            _ = PaintIndex(source._grid.Slots[sourceValue].Name, transform);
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
                string name = source._grid.Slots[source._cells.ValueAt(sx, sy)].Name;
                var transform = (TileTransform)source._cells.VariantAt(sx, sy);
                Paint(x + dx, y + dy, PaletteIndexOf(name), transform);
            }
        }
    }

    /// <summary>
    /// Clears the tile at a tile coordinate to <see cref="TileGrid.EmptyTileName"/> with
    /// <see cref="TileTransform.None"/>.
    /// </summary>
    public void RemoveTile(int x, int y) => SetTile(x, y, TileGrid.EmptyTileName);

    /// <summary>
    /// Changes the tile at a tile coordinate to the palette entry named <paramref name="name"/>, facing
    /// the way <paramref name="transform"/> says. This sets what the cell draws and collides as.
    /// </summary>
    /// <remarks>
    /// A tile type with <see cref="TileType.Rules"/> picks the cell's look from its neighbours, and a paint that
    /// changes a cell's <see cref="TileType.Terrain"/> repicks the looks of the rule tiles around it.
    /// </remarks>
    /// <param name="x">The tile column.</param>
    /// <param name="y">The tile row.</param>
    /// <param name="name">
    /// A tile type name from the grid's palette. <see cref="TileGrid.EmptyTileName"/> clears the cell.
    /// </param>
    /// <param name="transform">
    /// How the tile is mirrored or turned. The default paints it as authored, whichever way the cell
    /// faced before.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The palette has no tile type named <paramref name="name"/>, or it names a rule tile with a transform.
    /// </exception>
    /// <example>
    /// <code>
    /// map.SetTile(x, y, "slope", TileTransform.FlipX);
    /// </code>
    /// </example>
    public void SetTile(int x, int y, string name, TileTransform transform = TileTransform.None)
    {
        ValidatePaint(name, transform);
        _cells.RequireOnGrid(x, y);
        Paint(x, y, PaintIndex(name, transform), transform);
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        if (_grid.Texture is { } texture && texture != default)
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

    private static void ValidatePaint(string name, TileTransform transform)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TileTransforms.IsDefined(transform))
        {
            throw new ArgumentOutOfRangeException(
                nameof(transform),
                transform,
                $"transform is {(byte)transform}. Use a TileTransform in 0..{TileTransforms.Count - 1}.");
        }
    }

    private int PaintIndex(string name, TileTransform transform)
    {
        int palette = PaletteIndexOf(name);
        if (_grid.Slots[palette].Rules is not null && transform != TileTransform.None)
        {
            throw new ArgumentException($"\"{name}\" is a rule tile, which picks its own look. Paint it without a transform.", nameof(transform));
        }

        return palette;
    }

    private void Paint(int x, int y, int palette, TileTransform transform)
    {
        if (_grid.Rules is not { } rules)
        {
            if (Write(x, y, palette, (int)transform))
            {
                AttachedCollider?.Refresh(x, y);
            }

            return;
        }

        int before = _cells.ValueAt(x, y);
        int value = rules.Pick(_cells, x, y, palette);
        if (!Write(x, y, value, (int)transform))
        {
            return;
        }

        AttachedCollider?.Refresh(x, y);
        if (rules.TerrainOf(value) == rules.TerrainOf(before))
        {
            return;
        }

        // Every look of an entry collides as the entry does. A repicked neighbour leaves the collider as it was.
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

    // A map with animated entries draws from its own copy of the table. Two maps may share a grid and step apart.
    // A grid with no texture draws nothing, and its map adds no renderer.
    [MemberNotNull(nameof(_grid), nameof(_cells))]
    private void Build(TileGrid grid)
    {
        _grid = grid;
        _cells = grid.Cells;
        TileSize = grid.TileSize;
        Width = grid.Width;
        Height = grid.Height;
        if (grid.Texture is null)
        {
            return;
        }

        ReadOnlyMemory<Sprite?> sprites = grid.Sprites;
        TileAnimator? animator = null;
        if (!grid.Animations.IsEmpty)
        {
            Sprite?[] own = grid.Sprites.ToArray();
            sprites = own;
            animator = new TileAnimator(grid.Animations, own);
            Add(animator);
        }

        _tiles = new VisibleTiles(this, grid, sprites, animator);
        Add(_tiles);
    }

    // The cells a compiled document's blocks hold, or null for a size no grid takes.
    private CellBlocks? CompiledCells(AuthoredMembers members)
    {
        if (members.Has(CompiledTiles.Tiles) || members.Has(CompiledTiles.Transforms))
        {
            throw new ArgumentException("The map authors both compiled blocks and dense tiles or transforms. Keep tiles and transforms, which the build compiles.", nameof(members));
        }

        // The grid refuses a size it cannot hold, naming the defect.
        if (Width <= 0 || Height <= 0)
        {
            return null;
        }

        (int width, int height) = (Width, Height);

        return members.Built(CompiledTiles.Key, blocks => CompiledTiles.Read(blocks.Span, width, height));
    }

    // Writes a cell unless it already holds value and variant, and says whether it wrote. The map edits its own copy
    // of the cells, never the grid's, and the collider's grid reads the copy from then on.
    private bool Write(int x, int y, int value, int variant)
    {
        if (_cells.ValueAt(x, y) == value && _cells.VariantAt(x, y) == variant)
        {
            return false;
        }

        if (_cells == _grid.Cells)
        {
            _cells = _grid.Cells.Share();
            AttachedCollider?.Rebind(_cells);
        }

        _cells.Set(x, y, value, variant);

        return true;
    }

    private int PaletteIndexOf(string name)
    {
        int index = _grid.IndexOf(name);

        return index >= 0
            ? index
            : throw new ArgumentException(
                $"The palette has no tile type named \"{name}\". Use one of: {string.Join(", ", _grid.TileTypes.ToArray().Select(static tileType => tileType.Name))}.",
                nameof(name));
    }

    // Steps each animated entry's clip and writes its current frame into the map's table. It steps with
    // the map, and a held map holds its frames. Each entry counts down the steps its frame has left. A step
    // reads an entry's clip only when its frame ends.
    private sealed class TileAnimator : Component
    {
        private readonly ReadOnlyMemory<TileGrid.Animation> _animations;
        private readonly Sprite?[] _sprites;
        private readonly int[] _frames;
        private readonly int[] _stepsLeft;

        // How many steps have shown some entry another frame.
        internal int Frames { get; private set; }

        internal TileAnimator(ReadOnlyMemory<TileGrid.Animation> animations, Sprite?[] sprites)
        {
            _animations = animations;
            _sprites = sprites;
            _frames = new int[animations.Length];
            _stepsLeft = new int[animations.Length];
            ReadOnlySpan<TileGrid.Animation> entries = animations.Span;
            for (int i = 0; i < entries.Length; i++)
            {
                _stepsLeft[i] = entries[i].Clip.FrameTicks[0];
            }
        }

        protected internal override void OnStep(in StepContext context)
        {
            ReadOnlySpan<TileGrid.Animation> entries = _animations.Span;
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
                ref Sprite? shown = ref _sprites[entries[i].Palette];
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
    private sealed class VisibleTiles(TileMap map, TileGrid grid, ReadOnlyMemory<Sprite?> sprites, TileAnimator? animator)
        : Renderer, ITileSource
    {
        // How many cell blocks run along one side of a chunk.
        private const int BlocksPerChunk = 1 << (TileRun.ChunkShift - CellBlocks.BlockShift);

        // Whether each palette entry animates, or null for a map with no animated entry.
        private readonly bool[]? _animates = Animates(grid);

        // The tint and flash the map was last drawn under.
        private (ColorRgba Tint, ColorRgba Flash) _style = (ColorRgba.White, default);

        TextureHandle ITileSource.Texture => grid.Texture!.Value;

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

        private static bool[]? Animates(TileGrid grid)
        {
            if (grid.Animations.IsEmpty)
            {
                return null;
            }

            bool[] animates = new bool[grid.Slots.Length];
            foreach (TileGrid.Animation animation in grid.Animations.Span)
            {
                animates[animation.Palette] = true;
            }

            return animates;
        }

        // Names each chunk the bounds reach that holds a block, with the stamps of its blocks and of the map's frames.
        private void DrawChunks(FrameView view, int minX, int minY, int maxX, int maxY)
        {
            CellBlocks cells = map._cells;
            int frames = animator?.Frames ?? 0;
            float span = TileRun.ChunkSize * (float)grid.TileSize;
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
            Vector2 size = new(grid.TileSize, grid.TileSize);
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
                (int)MathF.Floor(ToTiles(swept.Left, grid.Width)),
                (int)MathF.Floor(ToTiles(swept.Top, grid.Height)),
                (int)MathF.Ceiling(ToTiles(swept.Right, grid.Width)),
                (int)MathF.Ceiling(ToTiles(swept.Bottom, grid.Height)));
        }

        // A world coordinate in tiles, clamped to the grid's extent on that axis.
        private float ToTiles(float boundary, int limit) => Math.Clamp(boundary / grid.TileSize, 0f, limit);
    }
}
