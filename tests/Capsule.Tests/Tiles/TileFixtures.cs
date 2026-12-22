using System.Globalization;

namespace Capsule.Tests.Tiles;

// Authored tile files, as a document's tests hand them to SceneDocument.Parse.
internal static class TileFixtures
{
    /// <summary>The one tile set the fixtures' maps paint from.</summary>
    internal const string TileSet = "tilesets/ground";

    /// <summary><paramref name="tileSet"/> at <see cref="TileSet"/>, and each map at its key.</summary>
    internal static Dictionary<string, string> Files(string tileSet, params (string Key, string Json)[] maps)
    {
        Dictionary<string, string> files = maps.ToDictionary(static map => map.Key + ".tilemap.json", static map => map.Json);
        files.Add(TileSet + ".tileset.json", tileSet);

        return files;
    }

    /// <summary>A map of <see cref="TileSet"/> whose cell (x, y) is written as <paramref name="tile"/> gives it, <c>"."</c> for none.</summary>
    internal static string Map(int width, int height, Func<int, int, string> tile)
    {
        List<string> blocks = [];
        for (int top = 0; top < height; top += 16)
        {
            for (int left = 0; left < width; left += 16)
            {
                string[] rows = [.. Enumerable.Range(top, 16).Select(y => string.Join(' ', Enumerable.Range(left, 16).Select(x => x < width && y < height ? tile(x, y) : ".")))];
                if (rows.Any(static row => row.AsSpan().ContainsAnyExcept(". ")))
                {
                    blocks.Add($"\"{left},{top}\": [{string.Join(", ", rows.Select(static row => $"\"{row}\""))}]");
                }
            }
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"tileSet\": \"{TileSet}.tileset.json\", \"width\": {width}, \"height\": {height}, \"blocks\": {{{string.Join(", ", blocks)}}}}}");
    }
}
