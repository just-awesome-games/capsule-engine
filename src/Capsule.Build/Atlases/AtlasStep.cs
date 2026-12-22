using System.Globalization;
using System.Security.Cryptography;
using Capsule.Assets;
using Capsule.Build.Caching;
using Capsule.Build.Textures;
using Capsule.Rendering;

namespace Capsule.Build.Atlases;

/// <summary>
/// Packs every texture whose <c>atlas</c> setting names a declared atlas onto that atlas's pages.
/// </summary>
internal static class AtlasStep
{
    private const string Step = "atlases";

    /// <summary>Texels of border duplicated outward on every side of a member.</summary>
    internal const int Extrude = 1;

    // Clear texels between the borders of two members of a compressed page.
    private const int CompressedSpacing = 3;

    // Where every page ships below assets/, as atlases/game.0.png. No key holds a '.', and no asset
    // ships at a page's path.
    private const string PageDirectory = "atlases/";

    /// <param name="declaredAtlases">Every declared atlas by its name.</param>
    /// <param name="settings">Every texture's resolved settings by its key.</param>
    /// <returns>The map the game ships, holding every packed texture's page and offset and every page's non-default facts.</returns>
    internal static TextureMapBuilder Run(PipelinePass pass, IReadOnlyDictionary<string, DeclaredAtlas> declaredAtlases, IReadOnlyDictionary<string, ResolvedTexture> settings)
    {
        TextureMapBuilder map = new();

        // A defective atlas file already failed the build.
        List<Packing> atlases = [];
        foreach ((string atlas, DeclaredAtlas declared) in declaredAtlases.OrderBy(static atlas => atlas.Key, StringComparer.Ordinal))
        {
            List<string> members = [.. settings.Where(texture => texture.Value.Atlas == atlas).Select(static texture => texture.Key).Order(StringComparer.Ordinal)];
            if (declared.Config is { } config && members.Count > 0)
            {
                atlases.Add(new Packing(atlas, config.MaxSize ?? AtlasConfigJson.DefaultMaxSize, declared.Path, members));
            }
        }

        // An atlas derives from its own settings and every member's texels, format, sampling and
        // compression.
        foreach ((_, TextureMapJson packed) in pass.Each(
            Step,
            atlases,
            atlas => new Derivation(
                atlas.Path,
                [.. atlas.Members.Select(key => pass.Textures[key].Path)],
                Settings(atlas, settings),
                typeof(AtlasStep).Assembly),
            (atlas, files) => Repack(pass, settings, atlas, files),
            TextureMapJsonContext.Default.TextureMapJson))
        {
            foreach ((string key, TextureEntryJson entry) in packed.Textures!)
            {
                map.AddTexture(key, entry);
            }

            foreach ((string page, TextureEntryJson facts) in packed.Pages!)
            {
                map.AddPage(page, facts);
            }
        }

        return map;
    }

    private static string PageName(string atlas, int page) =>
        $"{PageDirectory}{atlas}.{page.ToString(CultureInfo.InvariantCulture)}";

    // The atlas's name and page size, then each member's key, format, sampling and compression in key
    // order.
    private static string Settings(Packing atlas, IReadOnlyDictionary<string, ResolvedTexture> settings) =>
        $"name={atlas.Name}; maxSize={atlas.MaxSize.ToString(CultureInfo.InvariantCulture)}; members="
            + string.Join(", ", atlas.Members.Select(key => $"{key} {settings[key].Format} {settings[key].Sampling} {settings[key].Compression}"));

    // Decodes, packs and writes every page of one atlas, one run of pages per format, sampling and
    // compression with the defaults first. A compressed page is a DDS file, and any other a PNG. Reports
    // every member that cannot be packed, which fails the atlas.
    private static TextureMapJson Repack(PipelinePass pass, IReadOnlyDictionary<string, ResolvedTexture> settings, Packing packing, DerivedFiles files)
    {
        (string atlas, int maxSize, string atlasPath, List<string> members) = packing;
        int failures = pass.Failures;
        Dictionary<string, Texels> images = pass.Each(
            members.Select(key => pass.Textures[key]),
            member =>
            {
                Texels image = TexturePixels.Decode(pass.Full(member.Path), settings[member.Key].Format);

                return image.Width + (2 * Extrude) > maxSize || image.Height + (2 * Extrude) > maxSize
                    ? throw new FormatException(
                        $"is {image.Width}x{image.Height}, which with its {Extrude}-texel border exceeds the {maxSize}-texel page of the atlas \"{atlas}\". Set \"atlas\": false for it in its config, or raise \"maxSize\" in '{atlasPath}'.")
                    : image;
            })
            .ToDictionary(static decoded => decoded.Source.Key, static decoded => decoded.Value, StringComparer.Ordinal);

        if (pass.Failures > failures)
        {
            return new TextureMapJson();
        }

        Dictionary<string, TextureEntryJson> packed = new(members.Count, StringComparer.Ordinal);
        Dictionary<string, TextureEntryJson> pageFacts = new(StringComparer.Ordinal);
        int first = 0;

        foreach (IGrouping<(TextureFormatSetting Format, TextureSampling Sampling, TextureCompression Compression), string> group in members
            .GroupBy(key => (settings[key].Format, settings[key].Sampling, settings[key].Compression))
            .OrderBy(static group => group.Key.Format)
            .ThenBy(static group => group.Key.Sampling)
            .ThenBy(static group => group.Key.Compression))
        {
            // Members holding the same texels share one cell, packed as the first of them by key.
            Dictionary<(int, int, string), string> cells = [];
            Dictionary<string, string> cellOf = new(StringComparer.Ordinal);
            List<string> distinct = [];
            foreach (string key in group)
            {
                Texels image = images[key];
                (int, int, string) texels = (image.Width, image.Height, Convert.ToHexString(SHA256.HashData(image.Data)));
                if (!cells.TryGetValue(texels, out string? cell))
                {
                    cells.Add(texels, cell = key);
                    distinct.Add(key);
                }

                cellOf.Add(key, cell);
            }

            // On a compressed page, three clear texels between members keep any 4x4 block from holding
            // texels of two, whose colours one block cannot always keep apart.
            (Placement[] placements, (int Width, int Height)[] extents) = AtlasPacker.Pack(
                [.. distinct.Select(key => (key, images[key].Width + (2 * Extrude), images[key].Height + (2 * Extrude)))],
                maxSize,
                group.Key.Compression == TextureCompression.None ? AtlasPacker.Spacing : CompressedSpacing);
            int channels = TexturePixels.Channels(group.Key.Format);
            byte[][] pages = [.. extents.Select(extent => new byte[extent.Width * extent.Height * channels])];
            Dictionary<string, TextureEntryJson> placed = new(StringComparer.Ordinal);

            foreach (Placement placement in placements)
            {
                int x = placement.X + Extrude;
                int y = placement.Y + Extrude;
                TexturePixels.Blit(pages[placement.Page], extents[placement.Page].Width, images[placement.Key], x, y, Extrude);
                placed.Add(placement.Key, new TextureEntryJson
                {
                    Page = PageName(atlas, first + placement.Page),
                    X = x,
                    Y = y,
                    Width = images[placement.Key].Width,
                    Height = images[placement.Key].Height,
                });
            }

            foreach (string key in group)
            {
                packed.Add(key, placed[cellOf[key]]);
            }

            for (int page = 0; page < pages.Length; page++)
            {
                string name = PageName(atlas, first + page);
                if (TextureEntryJson.Facts(group.Key.Format, group.Key.Sampling, group.Key.Compression) is { } facts)
                {
                    pageFacts.Add(name, facts);
                }

                byte[] texels = pages[page];
                (int width, int height) = extents[page];
                bool compressed = group.Key.Compression != TextureCompression.None;
                files.Write(name + (compressed ? ".dds" : ".png"), path =>
                {
                    using FileStream file = File.Create(path);
                    if (compressed)
                    {
                        DdsWriter.WriteBc7(new Texels(texels, width, height, channels), file, pass.Configuration.Parallelism);
                    }
                    else
                    {
                        PngWriter.Write(texels, width, height, channels, file);
                    }
                });
            }

            first += pages.Length;
        }

        return new TextureMapJson { Textures = packed, Pages = pageFacts };
    }

    // One declared atlas and its members in key order.
    private readonly record struct Packing(string Name, int MaxSize, string Path, List<string> Members);
}
