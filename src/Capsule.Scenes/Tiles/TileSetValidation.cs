using System.Globalization;
using System.Numerics;
using Capsule.Assets;
using Capsule.Physics;

namespace Capsule.Tiles;

// The checks a TileSet runs on what it is built from. Every refusal is an ArgumentException naming the
// constructor parameter at fault.
internal static class TileSetValidation
{
    // A cell of a map holds its slot in 16 bits.
    internal const int MaxSlots = CellBlocks.MaxValue + 1;

    internal static void ValidateSheet(int tileSize, TextureHandle? texture, int columns, int rows)
    {
        if (tileSize <= 0)
        {
            throw new ArgumentException($"tileSize must be positive, not {tileSize}.", nameof(tileSize));
        }

        if (texture is null && (columns != 0 || rows != 0))
        {
            throw new ArgumentException($"the set is {columns} columns by {rows} rows of no texture. Pass 0 for both, or name a texture.", nameof(columns));
        }

        if (texture is not null && (columns < 1 || rows < 1))
        {
            throw new ArgumentException($"a texture of {columns} columns by {rows} rows has no cell. Give the cells it is wide and high.", nameof(columns));
        }

        if ((long)columns * rows >= MaxSlots)
        {
            throw new ArgumentException($"a texture of {columns} columns by {rows} rows has more than the {MaxSlots - 1} tiles a map can index. Split the sheet.", nameof(columns));
        }

        // A tile's region starts at a texel an int holds.
        if ((long)Math.Max(columns, rows) * tileSize > int.MaxValue)
        {
            throw new ArgumentException($"{columns} columns by {rows} rows of {tileSize} texels reach beyond a texture coordinate. Lower the tile size.", nameof(tileSize));
        }
    }

    // Each of cells cells, then each tile of its own. A tile named for a cell takes that cell's place.
    internal static TileType[] Arrange(IReadOnlyList<TileType> tiles, int cells)
    {
        TileType?[] numbered = new TileType?[cells];
        List<TileType> named = [];
        HashSet<string> seen = new(tiles.Count, StringComparer.Ordinal);
        for (int i = 0; i < tiles.Count; i++)
        {
            TileType tile = tiles[i] ?? throw Malformed($"tiles[{i}] is null. Give every entry a tile type.");
            if (NameDefect(tile.Name) is { } defect)
            {
                throw Malformed($"tiles[{i}] is named \"{tile.Name}\", {defect}");
            }

            if (!seen.Add(tile.Name))
            {
                throw Malformed($"{Tile(tile)} is listed twice. Give every tile a name of its own.");
            }

            if (!char.IsAsciiDigit(tile.Name[0]))
            {
                named.Add(tile);
                continue;
            }

            if (!TryCell(tile.Name, out int cell) || cell >= cells)
            {
                throw Malformed($"{Tile(tile)} names no cell of the set, {(cells == 0 ? "which has no texture" : $"whose last is {cells - 1}")}. A name that starts with a digit is a cell's number.");
            }

            if ((tile.Cell is { } drawn && drawn != cell) || tile.Frames is not null || tile.Rules is not null)
            {
                throw Malformed($"{Tile(tile)} is a cell of the sheet, which draws itself, and sets {(tile.Frames is not null ? "frames" : tile.Rules is not null ? "rules" : "cell")}. Give the tile a name that does not start with a digit.");
            }

            tile.Draws(cell);
            numbered[cell] = tile;
        }

        long slots = 1L + cells + named.Count + named.Sum(static tile => (long)(tile.Rules?.Length ?? 0));
        if (slots > MaxSlots)
        {
            throw Malformed($"the set has {cells} cells, {named.Count} named tiles and {slots - 1 - cells - named.Count} rules, more than the {MaxSlots - 1} a map can index. Split the sheet.");
        }

        TileType[] arranged = new TileType[cells + named.Count];
        for (int cell = 0; cell < cells; cell++)
        {
            arranged[cell] = numbered[cell] ?? new TileType { Name = cell.ToString(CultureInfo.InvariantCulture), Cell = cell };
        }

        named.CopyTo(arranged, cells);

        return arranged;
    }

    // The cell a tile's name numbers, written as a cell is named: digits with no leading zero.
    internal static bool TryCell(ReadOnlySpan<char> name, out int cell) =>
        int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out cell) && (name[0] != '0' || name.Length == 1);

    // Why no tile takes name, or null for one a tile map file can write.
    internal static string? NameDefect(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "which is blank. Name every tile."
        : name == "." ? "which a tile map writes for an empty cell. Rename it."
        : name.AsSpan().ContainsAny("/:,") || name.Any(char.IsWhiteSpace) ? "which holds a '/', ':', ',' or space that a tile map reads as its own. Rename it."
        : null;

    // Returns each tile's collision polygon, or null for a whole tile.
    internal static Shape2D?[] ValidateTiles(TileType[] tiles, int tileSize, TextureHandle? texture, int cells)
    {
        Shape2D?[] shapes = new Shape2D?[tiles.Length];
        for (int i = 0; i < tiles.Length; i++)
        {
            TileType tile = tiles[i];
            ValidateLook(tile, texture, cells);

            if (tile.Layer is { } layer && string.IsNullOrWhiteSpace(layer))
            {
                throw Malformed($"{Tile(tile)} has a blank layer. Name the layer a colliding tile is on.");
            }

            if (tile.Layer is null && (tile.Shape is not null || tile.OneWay))
            {
                throw Malformed($"{Tile(tile)} declares {(tile.Shape is null ? "oneWay" : "a shape")} but no layer and collides as nothing. Add a layer or drop it.");
            }

            if (!float.IsFinite(tile.SurfaceVelocity.X) || !float.IsFinite(tile.SurfaceVelocity.Y))
            {
                throw Malformed($"{Tile(tile)} has a surfaceVelocity that is not finite. Give it finite world units per second.");
            }

            if (tile.Layer is null && tile.SurfaceVelocity != Vector2.Zero)
            {
                throw Malformed($"{Tile(tile)} declares a surfaceVelocity but no layer and carries nothing. Add a layer or drop it.");
            }

            if (tile.SolidSides && !tile.OneWay)
            {
                throw Malformed($"{Tile(tile)} declares solidSides but no oneWay. Add oneWay, or drop solidSides for a tile solid from every side.");
            }

            if (tile.Shape is { } points)
            {
                shapes[i] = ShapeOf(tile, points, tileSize);
            }
        }

        return shapes;
    }

    // How a message names a tile, by the name an author finds it by.
    internal static string Tile(TileType tile) => $"the tile \"{tile.Name}\"";

    internal static ArgumentException Malformed(string message) => new(message, "tiles");

    // The cells a tile draws lie on the sheet, and it picks one way of drawing them.
    private static void ValidateLook(TileType tile, TextureHandle? texture, int cells)
    {
        if (texture is null && (tile.Cell is not null || tile.Frames is not null || tile.Rules is not null))
        {
            throw Malformed($"{Tile(tile)} draws {(tile.Cell is { } drawn ? $"cell {drawn}" : tile.Frames is null ? "rules" : "frames")} but the set names no texture. Name one to cut from.");
        }

        if (tile.Cell is { } cell)
        {
            ValidateCell(tile, "cell", cell, cells);
        }

        if (tile.Frames is { } frames)
        {
            if (tile.Cell is not null)
            {
                throw Malformed($"{Tile(tile)} sets both cell and frames. Keep cell for a still tile, or frames for an animated one.");
            }

            if (frames.Length == 0)
            {
                throw Malformed($"{Tile(tile)} has no frames. Give it at least one frame, or drop frames.");
            }

            for (int frame = 0; frame < frames.Length; frame++)
            {
                ValidateCell(tile, $"frames[{frame}]", frames[frame].Cell, cells);
                if (frames[frame].Ticks < 1)
                {
                    throw Malformed($"{Tile(tile)} holds frames[{frame}] for {frames[frame].Ticks} ticks. Hold every frame for at least 1 tick.");
                }
            }
        }

        for (int rule = 0; tile.Rules is { } rules && rule < rules.Length; rule++)
        {
            ValidateCell(tile, $"rules[{rule}]", (rules[rule] ?? throw Malformed($"{Tile(tile)} has a null rules[{rule}]. Give every rule a cell.")).Cell, cells);
        }
    }

    private static void ValidateCell(TileType tile, string member, int cell, int cells)
    {
        if (cell < 0 || cell >= cells)
        {
            throw Malformed($"{Tile(tile)} draws cell {cell} as its {member}, off a sheet of {cells} cells. Use a cell in 0..{cells - 1}.");
        }
    }

    // A tile's shape is a convex polygon inside its own tile.
    private static Shape2D ShapeOf(TileType tile, Vector2[] points, int tileSize)
    {
        Shape2D shape;
        try
        {
            shape = Shape2D.Polygon(points);
        }
        catch (ArgumentException ex)
        {
            throw Malformed($"{Tile(tile)} has a shape that is not a convex polygon of 3 to {Shape2D.MaxPoints} points. {ex.Message}");
        }

        Aabb2D bounds = shape.Bounds;
        if (bounds.Min.X < 0f || bounds.Min.Y < 0f || bounds.Max.X > tileSize || bounds.Max.Y > tileSize)
        {
            throw Malformed($"{Tile(tile)} has a shape point outside its tile. Keep every point within [0, {tileSize}] on both axes, measured from the tile's top-left corner.");
        }

        return shape;
    }
}
