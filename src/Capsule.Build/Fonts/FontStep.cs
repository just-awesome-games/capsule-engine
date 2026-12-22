using Capsule.Build.Caching;

namespace Capsule.Build.Fonts;

/// <summary>
/// Reads every bitmap font and declares it as a <c>BitmapFont</c>.
/// </summary>
/// <remarks>
/// The textures a font names beside it are its pages. A misspelt font is a compile error and nothing
/// is parsed at run time.
/// </remarks>
internal static class FontStep
{
    private const string Step = "fonts";

    /// <returns>The key of every texture a font names as its page.</returns>
    internal static IReadOnlySet<string> Run(PipelinePass pass)
    {
        HashSet<string> pages = new(StringComparer.Ordinal);
        foreach ((Source font, BmFontDescription description) in pass.Each(
            Step,
            pass.Of(AssetType.Fonts),
            Derivation.Of,
            (source, _) => BmFontParser.Parse(File.ReadAllBytes(pass.Full(source.Path))),
            DerivationCacheJsonContext.Default.BmFontDescription))
        {
            // Resolved on every run, since the pages are not the font's.
            Source[] fontPages;
            try
            {
                fontPages = [.. description.PageFiles.Select(file => Page(pass, font, file))];
            }
            catch (FormatException ex)
            {
                pass.Fail(font.Path, ex.Message);
                continue;
            }

            pages.UnionWith(fontPages.Select(static page => page.Key));
            pass.Declare(font, (description, fontPages), FontMembers.Write);
        }

        return pages;
    }

    // The texture a page file names, resolved beside the font, below the root the font was read from: the
    // asset root, or the imports' for a baked font.
    private static Source Page(PipelinePass pass, Source font, string file)
    {
        string path = Path.Combine(Path.GetDirectoryName(font.Path)!, file).Replace('\\', '/');
        string imported = BuildRequests.Relative(pass.Project, pass.Imported.Root);
        string below = Keys.Below(path.StartsWith(imported + "/", StringComparison.Ordinal) ? imported : pass.Requests.AssetRoot, path);
        string subject = $"names page \"{file}\"";

        return pass.Textures.TryGetValue(Keys.Of(below[..^Path.GetExtension(below).Length], subject), out Source texture)
            ? texture
            : throw new FormatException(
                $"{subject}, and this game authors no texture at \"{path}\". Author the page beside the font and keep it out of a development-only directory.");
    }
}
