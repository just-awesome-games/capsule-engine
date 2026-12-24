using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Capsule.Assets;
using Capsule.Scenes;

namespace Capsule.Tiles;

// The tile maps a scene document places and the tile sets they name, each read once and held as long as the document is.
internal sealed class TileFiles
{
    // The member of a tile map's entry that names its file.
    internal const string Member = "tiles";

    private readonly Dictionary<string, TileMapFile> _maps = new(StringComparer.Ordinal);

    internal static TileFiles None { get; } = new();

    // Every authored tile map among files, by its path under Assets/, painted from the sets beside it.
    internal static TileFiles Parse(IReadOnlyDictionary<string, string> files)
    {
        Dictionary<string, TileSetFile> sets = new(StringComparer.Ordinal);
        List<(string Key, TileMapJson Json, TileSetFile? Set)> maps = [];
        foreach ((string path, string text) in files)
        {
            if (KeyOf(path, TileSetFile.Extension) is { } key)
            {
                sets.Add(key, TileSetFile.Parse(key, Encoding.UTF8.GetBytes(text), rows: null));
            }
            else if (KeyOf(path, TileMapFile.Extension) is null)
            {
                throw new SceneDocumentFormatException(
                    $"the tile file \"{path}\" is neither a tile map nor a tile set. Name each by its path under Assets/, ending in {TileMapFile.Extension} or {TileSetFile.Extension}.");
            }
        }

        foreach ((string path, string text) in files)
        {
            if (KeyOf(path, TileMapFile.Extension) is { } key)
            {
                TileMapJson json = Deserialize(key + TileMapFile.Extension, Encoding.UTF8.GetBytes(text), TileMapJsonContext.Default.TileMapJson);
                TileSetFile? set = TileMapFile.SetOf(key, json) is { } named
                    ? sets.GetValueOrDefault(named) ?? throw new SceneDocumentFormatException($"{key}{TileMapFile.Extension} names the tile set \"{named}{TileSetFile.Extension}\", which is not among the tile files. Hand its text over too.")
                    : null;
                set?.Reach(TileMapFile.HighestCell(json));
                maps.Add((key, json, set));
            }
        }

        // Every map of a set has widened it by now, and a named tile's index holds.
        TileFiles read = new();
        foreach ((string key, TileMapJson json, TileSetFile? set) in maps)
        {
            read._maps.Add(key, TileMapFile.Read(key, json, set));
        }

        return read;
    }

    // Every shipped tile map the document's entries name, and each set those name, through open, which reads the file
    // shipped at a path under Assets/.
    internal static TileFiles Load(ReadOnlySpan<SceneDocumentEntry> entries, Func<string, byte[]> open)
    {
        TileFiles read = new();
        Dictionary<string, TileSetFile> sets = new(StringComparer.Ordinal);
        foreach (ref readonly SceneDocumentEntry entry in entries)
        {
            if (entry.Authored.ValueKind != JsonValueKind.Object
                || !entry.Authored.TryGetProperty(Member, out JsonElement path)
                || path.ValueKind != JsonValueKind.String
                || KeyOf(path.GetString()!, TileMapFile.Extension) is not { } key
                || read._maps.ContainsKey(key))
            {
                continue;
            }

            read._maps.Add(key, TileMapFile.Load(key, open(key + TileMapFile.Extension), Set));
        }

        return read;

        TileSetFile Set(string key)
        {
            if (!sets.TryGetValue(key, out TileSetFile? set))
            {
                set = TileSetFile.ParseShipped(key, open(key + TileSetFile.Extension));
                sets.Add(key, set);
            }

            return set;
        }
    }

    // The key of the file path names in any spelling that keys the same, or null when it names none of extension.
    internal static string? KeyOf(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? AssetPaths.NormalizeKey(path[..^extension.Length], out _) : null;

    // The tile map a member writes as path, or null when the document has none there.
    internal TileMapFile? Map(string path) => KeyOf(path, TileMapFile.Extension) is { } key ? _maps.GetValueOrDefault(key) : null;

    internal static T Deserialize<T>(string path, ReadOnlySpan<byte> json, JsonTypeInfo<T> type)
        where T : class
    {
        ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
        try
        {
            return JsonSerializer.Deserialize(json.StartsWith(bom) ? json[bom.Length..] : json, type)
                ?? throw new SceneDocumentFormatException($"{path} is empty.");
        }
        catch (JsonException ex)
        {
            throw new SceneDocumentFormatException($"{path} is malformed: {ex.Message}", ex);
        }
    }
}
