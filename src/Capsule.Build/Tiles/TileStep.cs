using System.IO.Compression;
using Capsule.Build.Caching;
using Capsule.Build.Scenes;
using Capsule.Build.Textures;
using Capsule.Scenes;
using Capsule.Tiles;

namespace Capsule.Build.Tiles;

/// <summary>
/// Every tile set, checked against the texture it cuts, and every tile map with its cells packed as indices into its
/// set. A set's named tiles are declared as a class of keys.
/// </summary>
internal static class TileStep
{
    internal static void Run(PipelinePass pass)
    {
        CompressionLevel level = SceneStep.Compression(pass);
        string shipping = $"gzip={level};layout={TileMapFile.Version}";

        // Read on every run, since the texture that gives a set its rows is not the set's.
        List<(Source Source, TileSetFile File)> sets = pass.Each(pass.Of(AssetType.TileSets), source => Measured(pass, source));
        pass.Each(
            "tile-sets",
            sets,
            set => Derivation.Of(set.Source, $"rows={set.File.Rows};{shipping}"),
            (set, files) => files.Write(
                ShippedName(set.Source),
                path => ShippedSceneDocument.Write(TileSetFile.Ship(set.Source.Key, File.ReadAllBytes(pass.Full(set.Source.Path)), set.File.Rows), path, level)));
        foreach ((Source source, TileSetFile file) in sets)
        {
            if (file.Named.Any())
            {
                pass.Declare(source, file, TileSetMembers.Write);
            }
        }

        Dictionary<string, (Source Source, TileSetFile File)> byKey = sets.ToDictionary(static set => set.Source.Key, StringComparer.Ordinal);
        HashSet<string> authored = [.. pass.Of(AssetType.TileSets).Select(static source => source.Key)];
        List<(Source Source, (Source Source, TileSetFile File)? Set)> maps = [];
        foreach ((Source map, string named) in pass.Each(
            "tile-map-sets",
            pass.Of(AssetType.TileMaps),
            Derivation.Of,
            (source, _) => TileMapFile.SetOf(source.Key, Read(pass, source)) ?? string.Empty,
            DerivationCacheJsonContext.Default.String))
        {
            if (named.Length == 0)
            {
                maps.Add((map, null));
            }
            else if (byKey.TryGetValue(named, out (Source, TileSetFile) set))
            {
                maps.Add((map, set));
            }
            else if (!authored.Contains(named))
            {
                // A set that failed has reported that, and its maps wait for it.
                pass.Fail(map.Path, $"paints from \"{named}{TileSetFile.Extension}\", which this game does not ship. Name a tile set authored under Assets/.");
            }
        }

        // A map holds indices into its set, and is stamped with everything that numbers them.
        pass.Each(
            "tile-maps",
            maps,
            map => map.Set is { } set
                ? Derivation.Of(map.Source, $"rows={set.File.Rows};{shipping}") with { Inputs = [map.Source.Path, set.Source.Path] }
                : Derivation.Of(map.Source, shipping),
            (map, files) => files.Write(
                ShippedName(map.Source),
                path => ShippedSceneDocument.Write(TileMapFile.Read(map.Source.Key, Read(pass, map.Source), map.Set?.File).Ship(), path, level)));
    }

    private static string ShippedName(Source source) => source.Key + source.Type.Extensions[0] + ShippedSceneDocument.Compressed;

    private static TileMapJson Read(PipelinePass pass, Source source) =>
        TileFiles.Deserialize(source.Key + TileMapFile.Extension, File.ReadAllBytes(pass.Full(source.Path)), TileMapJsonContext.Default.TileMapJson);

    // The set with as many rows as its texture has, whose width its columns span exactly.
    private static TileSetFile Measured(PipelinePass pass, Source source)
    {
        TileSetFile set = TileSetFile.Parse(source.Key, File.ReadAllBytes(pass.Full(source.Path)), rows: null);
        if (set.Texture is not { } handle)
        {
            return set;
        }

        // The game opens a texture by its key and extension both.
        string named = handle.Name + handle.Extension;
        if (!pass.Textures.TryGetValue(handle.Name, out Source texture)
            || texture.Key + texture.Extension != named
            || TexturePixels.Size(pass.Full(texture.Path)) is not { } size)
        {
            throw new FormatException($"cuts from texture \"{named}\", which this game does not ship. Author it at Assets/{named}.");
        }

        if (size.Width != (long)set.Columns * set.TileSize || size.Height < set.TileSize)
        {
            throw new FormatException(
                $"cuts {set.Columns} columns of {set.TileSize}px tiles from \"{named}\", which is {size.Width}x{size.Height}. Set columns to the texture's width over tileSize, and make the width a whole number of tiles.");
        }

        set.Measure(size.Height / set.TileSize);

        return set;
    }
}
