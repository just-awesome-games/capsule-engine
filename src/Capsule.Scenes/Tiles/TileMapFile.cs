using System.ComponentModel;
using Capsule.Assets;
using Capsule.Physics;
using Capsule.Scenes;

namespace Capsule.Tiles;

/// <summary>A tile map file a scene document's entry names, whose cells every map placed from it reads.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TileMapFile
{
    internal const string Extension = ".tilemap.json";

    // The version of what Ship writes, which a change to it raises.
    internal const byte Version = 1;

    private readonly TileSetFile? _set;
    private bool _settled;

    // Each cell's index in the set, and its look once the set is built. No map writes them.
    internal CellBlocks Cells { get; }

    private TileMapFile(TileSetFile? set, CellBlocks cells)
    {
        _set = set;
        Cells = cells;
    }

    internal int Width => Cells.Width;

    internal int Height => Cells.Height;

    internal TileSet TileSet => _set?.Set ?? TileSet.None;

    // The key of the set json names, or null for a map that names none.
    internal static string? SetOf(string key, TileMapJson json) =>
        json.TileSet is null
            ? null
            : TileFiles.KeyOf(json.TileSet, TileSetFile.Extension)
                ?? throw Malformed(key, $"names the tile set \"{json.TileSet}\". Write its path under Assets/, as \"tilesets/ground.tileset.json\".");

    // The highest cell a map writes by number, or 0 when it writes none.
    internal static int HighestCell(TileMapJson json) =>
        (json.Blocks ?? []).Values
            .SelectMany(static rows => rows ?? [])
            .SelectMany(static row => (row ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(static token => TileSetValidation.TryCell(token.AsSpan(0, token.IndexOf(':') is var colon and >= 0 ? colon : token.Length), out int cell) ? cell : 0)
            .DefaultIfEmpty(0)
            .Max();

    // The map json authors, painted from set.
    internal static TileMapFile Read(string key, TileMapJson json, TileSetFile? set)
    {
        int width = json.Width ?? throw Malformed(key, "has no width. Give its width in tiles.");
        int height = json.Height ?? throw Malformed(key, "has no height. Give its height in tiles.");
        if (width < 1 || height < 1)
        {
            throw Malformed(key, $"is {width} by {height} tiles. Make both positive.");
        }

        if (set is null && json.Blocks is { Count: > 0 })
        {
            throw Malformed(key, "paints tiles and names no tileSet. Name the set they come from.");
        }

        CellBlocks cells = new(width, height);
        (int X, int Y) last = (-1, -1);
        foreach ((string at, string?[]? rows) in json.Blocks ?? [])
        {
            (int x, int y) = Corner(key, at, width, height);
            if (y < last.Y || (y == last.Y && x < last.X))
            {
                throw Malformed(key, $"has block \"{at}\" after \"{last.X},{last.Y}\". Order blocks by y, then x.");
            }

            last = (x, y);
            Paint(key, at, x, y, rows, set!, cells);
        }

        return new TileMapFile(set, cells);
    }

    // The map Ship wrote, painted from the set set reads by its key.
    internal static TileMapFile Load(string key, byte[] shipped, Func<string, TileSetFile> set)
    {
        using BinaryReader reader = new(new MemoryStream(shipped));
        string named;
        CellBlocks cells;
        try
        {
            if (reader.ReadByte() is not Version and byte version)
            {
                throw Malformed(key, $"is packed in version {version}, and this engine reads version {Version}. Rebuild the assets.");
            }

            named = reader.ReadString();
            cells = CellBlocks.Load(reader);
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentOutOfRangeException)
        {
            throw Malformed(key, "is cut short or holds a block off the map. Rebuild the assets.");
        }

        TileSetFile? file = named.Length == 0 ? null : set(named);

        return cells.TryFindBeyond(file?.Count ?? 1, TileTransforms.Count, out int x, out int y)
            ? throw Malformed(key, $"holds a tile or a turn at cell ({x}, {y}) that {file?.Path ?? "no tile set"} does not have. Rebuild the assets.")
            : new TileMapFile(file, cells);
    }

    // What the build ships of the map: Version, the set's key, and the painted blocks. A rule tile's cell holds the tile
    // and not its look.
    internal byte[] Ship()
    {
        using MemoryStream shipped = new();
        using (BinaryWriter writer = new(shipped))
        {
            writer.Write(Version);
            writer.Write(_set?.Key ?? string.Empty);
            Cells.Save(writer);
        }

        return shipped.ToArray();
    }

    // Builds the set, each listed tile read by read, and picks every rule tile's look, unless a composition already has.
    internal void Compose(Func<AuthoredMembers, TileType> read, AssetCollection assets)
    {
        if (_set is null)
        {
            return;
        }

        _set.Compose(read);
        assets.Add(_set.Assets);
        lock (Cells)
        {
            if (!_settled)
            {
                _set.Set.Rules?.Settle(Cells);
                _settled = true;
            }
        }
    }

    // The top-left cell a block's key names.
    private static (int X, int Y) Corner(string key, string at, int width, int height)
    {
        int comma = at.IndexOf(',');
        if (comma < 0
            || !TileSetValidation.TryCell(at.AsSpan(0, comma), out int x)
            || !TileSetValidation.TryCell(at.AsSpan(comma + 1), out int y)
            || x % CellBlocks.BlockSize != 0
            || y % CellBlocks.BlockSize != 0)
        {
            throw Malformed(key, $"has a block \"{at}\". Name a block by its top-left cell, as \"16,32\", both multiples of {CellBlocks.BlockSize} from 0 up.");
        }

        return x < width && y < height
            ? (x, y)
            : throw Malformed(key, $"has a block \"{at}\" outside its {width} by {height} tiles. Drop it, or raise width or height.");
    }

    private static void Paint(string key, string at, int x, int y, string?[]? rows, TileSetFile set, CellBlocks cells)
    {
        if (rows is not { Length: CellBlocks.BlockSize })
        {
            throw Malformed(key, $"has {rows?.Length ?? 0} rows in block \"{at}\". Write {CellBlocks.BlockSize}.");
        }

        bool painted = false;
        for (int row = 0; row < rows.Length; row++)
        {
            string[] tokens = (rows[row] ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != CellBlocks.BlockSize)
            {
                throw Malformed(key, $"has {tokens.Length} tiles in block \"{at}\" row {row}. Write {CellBlocks.BlockSize}, separated by spaces, with \".\" for an empty cell.");
            }

            for (int column = 0; column < tokens.Length; column++)
            {
                if (tokens[column] == ".")
                {
                    continue;
                }

                if (x + column >= cells.Width || y + row >= cells.Height)
                {
                    throw Malformed(key, $"paints \"{tokens[column]}\" in block \"{at}\" row {row} at cell ({x + column}, {y + row}), outside its {cells.Width} by {cells.Height} tiles. Write \".\" there, or raise width or height.");
                }

                (int tile, TileTransform transform) = Tile(key, at, row, tokens[column], set);
                cells.Set(x + column, y + row, tile, (int)transform);
                painted = true;
            }
        }

        if (!painted)
        {
            throw Malformed(key, $"has nothing painted in block \"{at}\". Drop the block.");
        }
    }

    // The index and facing a token writes, as "wall:xy".
    private static (int Tile, TileTransform Transform) Tile(string key, string at, int row, string token, TileSetFile set)
    {
        int colon = token.IndexOf(':');
        string name = colon < 0 ? token : token[..colon];
        TileTransform transform = TileTransform.None;
        foreach (char turn in colon < 0 ? string.Empty : token[(colon + 1)..])
        {
            TileTransform bit = turn switch
            {
                'x' => TileTransform.FlipX,
                'y' => TileTransform.FlipY,
                't' => TileTransform.Transpose,
                _ => TileTransform.None,
            };
            if (bit == TileTransform.None || (transform & bit) != 0)
            {
                throw Malformed(key, $"writes \"{token}\" in block \"{at}\" row {row}, whose \"{turn}\" is no turn left to take. Follow ':' with x, y and t, each at most once.");
            }

            transform |= bit;
        }

        if (colon >= 0 && transform == TileTransform.None)
        {
            throw Malformed(key, $"writes \"{token}\" in block \"{at}\" row {row}, which ends at its ':'. Follow it with x, y or t, or drop it.");
        }

        int tile = set.IndexOf(name, out bool picks);
        if (tile < 0)
        {
            throw Malformed(key, $"writes \"{token}\" in block \"{at}\" row {row}, and {set.Path} has no tile \"{name}\". Its cells are 0 to {(set.Columns * set.Rows) - 1}, and its named tiles are: {string.Join(", ", set.Named.DefaultIfEmpty("none"))}.");
        }

        return picks && transform != TileTransform.None
            ? throw Malformed(key, $"writes \"{token}\" in block \"{at}\" row {row}, a rule tile, which picks its own look. Drop the turn.")
            : (tile, transform);
    }

    private static SceneDocumentFormatException Malformed(string key, string defect) => new($"{key}{Extension} {defect}");
}
