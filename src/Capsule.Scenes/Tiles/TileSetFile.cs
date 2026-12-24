using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Capsule.Assets;
using Capsule.Scenes;

namespace Capsule.Tiles;

// A .tileset.json as read: where each of its tiles is, which a tile map file resolves against, and the set itself once a
// scene composes it. The set replaces the JSON it was read from. Any thread reads one, and the game thread composes it.
internal sealed class TileSetFile
{
    internal const string Extension = ".tileset.json";

    private readonly Lock _gate = new();

    // Each named tile's place among them, and whether it picks its look by rules.
    private readonly Dictionary<string, (int Index, bool Picks)> _named = new(StringComparer.Ordinal);

    // Every listed tile in order, a cell of a range apart. Null once the set is built.
    private List<(string Name, string Key, JsonElement Members)>? _listed = [];

    // The highest cell the set names or draws, or -1 for none, and how many rules its tiles pick between.
    private readonly int _highest;
    private readonly int _looks;

    private TileSet? _set;
    private readonly AssetCollection _assets = new();

    // The set's path under Assets/, without its extension.
    internal string Key { get; }

    internal TextureHandle? Texture { get; }

    internal int TileSize { get; }

    internal int Columns { get; }

    // How many rows the texture has. Without a build to measure it, enough for every cell the set and its maps name.
    internal int Rows { get; private set; }

    private TileSetFile(string key, TileSetJson json, int? rows)
    {
        Key = key;
        TileSize = json.TileSize ?? throw Malformed("has no tileSize. Give the edge length of one tile.");
        if (TileSize < 1)
        {
            throw Malformed($"has a tileSize of {TileSize}. Make it positive.");
        }

        if ((json.Texture is null) != (json.Columns is null))
        {
            throw Malformed(json.Texture is null ? "has columns but no texture. Name the texture, or drop columns." : "has a texture but no columns. Give how many cells wide it is.");
        }

        if (json.Columns is < 1)
        {
            throw Malformed($"has {json.Columns} columns. Make them positive.");
        }

        Columns = json.Columns ?? 0;
        if (json.Texture is { } texture)
        {
            string path = AssetPaths.NormalizePath(texture) ?? throw Malformed($"names the texture \"{texture}\". Write a texture's key and extension, as \"textures/ground.png\".");
            int dot = path.LastIndexOf('.');
            Texture = new TextureHandle(path[..dot], path[dot..]);
        }

        (_highest, _looks) = List(json.Tiles);
        Measure(Texture is null ? 0 : rows ?? (_highest / Columns) + 1);
    }

    internal string Path => Key + Extension;

    // How many tiles a map can write, the empty one among them.
    internal int Count => 1 + (Columns * Rows) + _named.Count;

    // Every named tile in order.
    internal IEnumerable<string> Named => _named.OrderBy(static tile => tile.Value.Index).Select(static tile => tile.Key);

    // The set, once Compose has built it.
    internal TileSet Set => _set ?? throw new InvalidOperationException($"{Path} is read before a scene composes it.");

    // Every asset the set's tile types name.
    internal AssetCollection Assets => _assets;

    // Reads an authored file, whose texture has rows rows, or null for one nothing has measured.
    internal static TileSetFile Parse(string key, ReadOnlySpan<byte> json, int? rows) =>
        new(key, TileFiles.Deserialize(key + Extension, json, TileSetJsonContext.Default.TileSetJson), rows);

    // Reads what Ship writes.
    internal static TileSetFile ParseShipped(string key, ReadOnlySpan<byte> shipped) =>
        Parse(key, shipped[sizeof(int)..], BinaryPrimitives.ReadInt32LittleEndian(shipped));

    // What the build ships of an authored file whose texture has rows rows: those, then the file as compact JSON.
    internal static byte[] Ship(string key, ReadOnlySpan<byte> json, int rows)
    {
        TileSetJson set = TileFiles.Deserialize(key + Extension, json, TileSetJsonContext.Default.TileSetJson);
        byte[] shipped = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(shipped, rows);

        return [.. shipped, .. JsonSerializer.SerializeToUtf8Bytes(set, TileSetJsonContext.Default.TileSetJson)];
    }

    // Takes the rows the set's texture has, which every cell it names or draws must lie on.
    internal void Measure(int rows)
    {
        long cells = (long)Columns * rows;
        if (_highest >= cells)
        {
            throw Malformed($"names or draws cell {_highest}, and its texture has {cells} cells. Count them from 0, left to right then top to bottom.");
        }

        if (1 + cells + _named.Count + _looks > TileSetValidation.MaxSlots)
        {
            throw Malformed($"has {cells} cells, {_named.Count} named tiles and {_looks} rules, more than the {TileSetValidation.MaxSlots - 1} a map can index. Split the sheet.");
        }

        Rows = rows;
    }

    // Makes room for a cell a tile map names, where no build measured the texture.
    internal void Reach(int cell) => Rows = Texture is null ? 0 : Math.Max(Rows, (Math.Min(cell, TileSetValidation.MaxSlots) / Columns) + 1);

    // The index of the tile a map writes as name, or -1 where the set has none.
    internal int IndexOf(string name, out bool picks)
    {
        picks = false;
        int cells = Columns * Rows;
        if (TileSetValidation.TryCell(name, out int cell))
        {
            return cell < cells ? 1 + cell : -1;
        }

        if (!_named.TryGetValue(name, out (int Index, bool Picks) named))
        {
            return -1;
        }

        picks = named.Picks;

        return 1 + cells + named.Index;
    }

    // Builds the set, each listed tile read by read, unless a composition already has.
    internal void Compose(Func<AuthoredMembers, TileType> read)
    {
        lock (_gate)
        {
            if (_set is not null)
            {
                return;
            }

            AuthoredMembers.Composition composition = new(Path, _assets);
            List<TileType> tiles = new(_listed!.Count);
            foreach ((string name, string key, JsonElement members) in _listed)
            {
                TileType tile = read(new AuthoredMembers(composition, members, $"tiles.{key}."));
                tile.Named(name);
                tiles.Add(tile);
            }

            try
            {
                _set = new TileSet(TileSize, tiles, Texture, Columns, Rows) { Key = Key };
            }
            catch (ArgumentException ex)
            {
                throw new SceneDocumentFormatException($"{Path} cannot be built: {ex.Message}", ex);
            }

            _listed = null;
        }
    }

    // Lists every tile the file gives data. Returns the highest cell any of them names or draws, or -1 for none, and how
    // many rules they pick between.
    private (int Highest, int Looks) List(JsonElement? tiles)
    {
        if (tiles is not { } listed)
        {
            return (-1, 0);
        }

        if (listed.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("has tiles that are not an object. Write { \"wall\": { \"cell\": 3 } }.");
        }

        int highest = -1;
        int looks = 0;
        Dictionary<int, string> claimed = [];
        foreach (JsonProperty tile in listed.EnumerateObject())
        {
            (string name, JsonElement data) = (tile.Name, tile.Value);
            if (data.ValueKind != JsonValueKind.Object)
            {
                throw Malformed($"has a tile \"{name}\" whose data is not an object. Write it as {{ \"layer\": \"solid\" }}.");
            }

            highest = Math.Max(highest, HighestDrawn(data));
            if (name.Length == 0 || !char.IsAsciiDigit(name[0]))
            {
                if (TileSetValidation.NameDefect(name) is { } defect)
                {
                    throw Malformed($"has a tile \"{name}\", {defect}");
                }

                bool picks = data.TryGetProperty("rules", out JsonElement rules) && rules.ValueKind == JsonValueKind.Array;
                looks += picks ? rules.GetArrayLength() : 0;
                _named.Add(name, (_named.Count, picks));
                _listed!.Add((name, name, data));
                continue;
            }

            foreach ((int first, int last) in Ranges(name))
            {
                highest = Math.Max(highest, last);
                for (int cell = first; cell <= last; cell++)
                {
                    if (!claimed.TryAdd(cell, name))
                    {
                        throw Malformed($"gives cell {cell} data under \"{claimed[cell]}\" and under \"{name}\". Keep one.");
                    }

                    _listed!.Add((cell.ToString(CultureInfo.InvariantCulture), name, data));
                }
            }
        }

        return (highest, looks);
    }

    // The cells a key names, as "12" or "0-63, 96-127".
    private List<(int First, int Last)> Ranges(string key)
    {
        List<(int, int)> ranges = [];
        foreach (string part in key.Split(','))
        {
            string[] ends = part.Trim().Split('-');
            if (ends.Length > 2
                || !TileSetValidation.TryCell(ends[0].Trim(), out int first)
                || !TileSetValidation.TryCell(ends[^1].Trim(), out int last)
                || last < first
                || last >= TileSetValidation.MaxSlots)
            {
                throw Malformed($"has a tile \"{key}\", which starts with a digit and is no list of cells. Write \"12\" or \"0-63, 96-127\", or start the tile's name with a letter.");
            }

            ranges.Add((first, last));
        }

        return ranges;
    }

    // The highest cell a tile draws as its cell, its frames or its rules, or -1 for none. Building the tile refuses a
    // malformed one.
    private static int HighestDrawn(JsonElement tile)
    {
        int highest = CellOf(tile);
        foreach (string looks in (ReadOnlySpan<string>)["frames", "rules"])
        {
            if (tile.TryGetProperty(looks, out JsonElement listed) && listed.ValueKind == JsonValueKind.Array)
            {
                highest = Math.Max(highest, listed.EnumerateArray().Select(CellOf).DefaultIfEmpty(-1).Max());
            }
        }

        return highest;
    }

    private static int CellOf(JsonElement look) =>
        look.ValueKind == JsonValueKind.Object && look.TryGetProperty("cell", out JsonElement written)
            && written.ValueKind == JsonValueKind.Number && written.TryGetInt32(out int cell) ? cell : -1;

    private SceneDocumentFormatException Malformed(string defect) => new($"{Path} {defect}");
}
