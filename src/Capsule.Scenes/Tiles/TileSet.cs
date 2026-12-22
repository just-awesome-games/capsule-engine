using System.Numerics;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Physics;
using Capsule.Rendering;

namespace Capsule.Tiles;

/// <summary>The tiles a <see cref="TileMap"/> paints with: every cell of one sheet, and the tiles that carry a name.</summary>
/// <remarks>
/// Each cell of the sheet is a tile named by its number, <c>"0"</c> onwards. A tile type listed under such a number gives
/// that cell its data, and one listed under a name is a tile of its own, such as an animation, a rule tile or a second
/// tile drawing one cell. A set without a texture has no numbered tiles and draws nothing.
/// <para>
/// A set never changes, and every map painted with it shares its tile types. A scene document's maps that name one
/// <c>.tileset.json</c> hold one set.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// TileSet ground = new(16, [new() { Name = "solid", Layer = "solid" }]);
/// TileMap map = new(ground, 20, 12);
/// map.SetTiles(new TileRegion(0, 11, 20, 1), "solid");
/// </code>
/// </example>
public sealed class TileSet
{
    // Every slot a cell of a map can hold: null for an empty cell, each cell of the sheet, each named tile, then a slot
    // per look of each rule tile. A cell n is at n + 1.
    private readonly TileType?[] _slots;

    // The slot of each tile that is no cell of the sheet, by its name.
    private readonly Dictionary<string, int> _indexByName;

    // One sprite per slot, or null for a slot that draws nothing. An animated tile's holds its first frame, and a map
    // steps its own copy from there.
    private readonly Sprite?[] _sprites;

    private readonly Animation[] _animations;

    /// <summary>The edge length of one tile in world units, which also equals its edge in texels.</summary>
    public int TileSize { get; }

    /// <summary>The sheet every tile is cut from, or null for a set that draws nothing.</summary>
    public TextureHandle? Texture { get; }

    /// <summary>
    /// How many cells wide <see cref="Texture"/> is, or 0 without one. Cell numbers run across a row of this many and
    /// then wrap to the next row.
    /// </summary>
    public int Columns { get; }

    /// <summary>How many cells high <see cref="Texture"/> is, or 0 without one.</summary>
    public int Rows { get; }

    /// <summary>Every tile: each cell of the sheet in order, then the named tiles as listed.</summary>
    public ReadOnlySpan<TileType> TileTypes => _slots.AsSpan(1, (Columns * Rows) + _indexByName.Count)!;

    // The set of a map that names none. It has no tile and is one unit wide.
    internal static TileSet None { get; } = new(1, []);

    // The key of the file the set came from, or null for one built in code.
    internal string? Key { get; init; }

    internal ReadOnlySpan<TileType?> Slots => _slots;

    // What the rule tiles pick between, or null when none has rules.
    internal TileRules? Rules { get; }

    // Memory instead of a span, which a map can hold. A map never writes the set's own table.
    internal ReadOnlyMemory<Sprite?> Sprites => _sprites;

    internal ReadOnlyMemory<Animation> Animations => _animations;

    // What a collider registers, or null when no tile is on a layer.
    internal TileCollision? Collision { get; }

    /// <summary>The tiles <paramref name="tiles"/> name, and every cell of <paramref name="texture"/>.</summary>
    /// <param name="tileSize">The edge length of one tile in world units and in texels.</param>
    /// <param name="tiles">
    /// The tiles that carry data. One named for a number gives that cell its data and names no cell, frames or rules.
    /// </param>
    /// <param name="texture">The sheet every tile is cut from, or null for a set that draws nothing.</param>
    /// <param name="columns">How many cells wide <paramref name="texture"/> is. Pass 0 without one.</param>
    /// <param name="rows">How many cells high <paramref name="texture"/> is. Pass 0 without one.</param>
    /// <exception cref="ArgumentException">The set is malformed. The message names the defect.</exception>
    public TileSet(int tileSize, IReadOnlyList<TileType> tiles, TextureHandle? texture = null, int columns = 0, int rows = 0)
    {
        ArgumentNullException.ThrowIfNull(tiles);

        TileSize = tileSize;
        Texture = texture;
        Columns = columns;
        Rows = rows;
        TileSetValidation.ValidateSheet(tileSize, texture, columns, rows);
        TileType[] arranged = TileSetValidation.Arrange(tiles, columns * rows);
        _indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = columns * rows; index < arranged.Length; index++)
        {
            _indexByName.Add(arranged[index].Name, 1 + index);
        }

        Shape2D?[] shapes = TileSetValidation.ValidateTiles(arranged, tileSize, texture, columns * rows);
        Rules = TileRules.Of(arranged);
        _slots = Rules?.Slots ?? [null, .. arranged];
        _sprites = CutSprites();
        _animations = CutAnimations();
        Collision = TileCollision.Of(this, shapes);
    }

    // The slot of the tile named name, or -1 where none is. A map finds one during play, and this allocates nothing.
    internal int IndexOf(string name) =>
        TileSetValidation.TryCell(name, out int cell) ? cell < Columns * Rows ? 1 + cell : -1 : _indexByName.GetValueOrDefault(name, -1);

    // Each sprite pivots on its centre. A mirrored or turned tile then stays inside its cell. A rule tile's own slot
    // draws nothing, since every cell painted with it holds one of its looks.
    private Sprite?[] CutSprites()
    {
        Sprite?[] sprites = new Sprite?[_slots.Length];
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            int? cell = slot > TileTypes.Length ? Rules!.LookCell(slot) : _slots[slot]?.Cell ?? _slots[slot]?.Frames?[0].Cell;
            sprites[slot] = cell is { } drawn ? CutCell(drawn) : null;
        }

        return sprites;
    }

    private Animation[] CutAnimations()
    {
        List<Animation> animations = [];
        for (int slot = 1; slot <= TileTypes.Length; slot++)
        {
            if (_slots[slot]?.Frames is { } frames)
            {
                Sprite[] sprites = [.. frames.Select(frame => CutCell(frame.Cell))];
                int[] ticks = [.. frames.Select(static frame => frame.Ticks)];
                animations.Add(new Animation(slot, new SpriteClip(sprites, ticks, loop: true)));
            }
        }

        return [.. animations];
    }

    private Sprite CutCell(int cell) => new(
        Texture!.Value,
        new TextureRegion(cell % Columns * TileSize, cell / Columns * TileSize, TileSize, TileSize),
        new Vector2(TileSize / 2f, TileSize / 2f));

    // One animated tile's slot and the looping clip its frames make.
    internal readonly record struct Animation(int Tile, SpriteClip Clip);
}
