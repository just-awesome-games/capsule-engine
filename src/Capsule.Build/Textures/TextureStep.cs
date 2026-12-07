using Capsule.Assets;
using Capsule.Build.Caching;

namespace Capsule.Build.Textures;

/// <summary>
/// Ships every texture no atlas packs at its path, adds its non-default facts to the texture map, and
/// declares every texture as a <c>TextureHandle</c>. A compressed texture ships as a page of its own,
/// which the map serves it from.
/// </summary>
internal static class TextureStep
{
    private const string Step = "textures";

    internal static void Run(PipelinePass pass)
    {
        List<Source> packed = [];
        List<Source> unpacked = [];
        foreach (Source texture in pass.Of(AssetType.Textures))
        {
            (pass.TextureSettings[texture.Key].Atlas is null ? unpacked : packed).Add(texture);
        }

        // An unpacked texture ships as authored, an r8 texture as an 8-bit greyscale PNG of its values,
        // and a compressed texture as a DDS file of its blocks, its last row and column repeated out to
        // whole blocks.
        List<Source> shipped = pass.Each(
            Step,
            unpacked,
            source => Derivation.Of(source, Variant(pass.TextureSettings[source.Key])),
            (source, files) =>
            {
                string path = source.Key + source.Extension;
                if (pass.TextureSettings[source.Key].Compression == TextureCompression.Bc7)
                {
                    // Its map entry reads its size from the PNG header, which no other image format has.
                    if (TexturePixels.Size(pass.Full(source.Path)) is null)
                    {
                        throw new FormatException("is not a PNG. Export it again as a PNG.");
                    }

                    Texels texels = TexturePixels.Decode(pass.Full(source.Path), TextureFormatSetting.Rgba);
                    files.Write(source.Key + ".dds", temporary =>
                    {
                        using FileStream file = File.Create(temporary);
                        DdsWriter.WriteBc7(texels, file, pass.Configuration.Parallelism);
                    });
                }
                else if (pass.TextureSettings[source.Key].Format == TextureFormatSetting.R8)
                {
                    Texels values = TexturePixels.Decode(pass.Full(source.Path), TextureFormatSetting.R8);
                    files.Write(path, temporary =>
                    {
                        using FileStream file = File.Create(temporary);
                        PngWriter.Write(values.Data, values.Width, values.Height, 1, file);
                    });
                }
                else
                {
                    files.Copy(pass.Full(source.Path), path);
                }
            });

        foreach (Source texture in shipped)
        {
            ResolvedTexture settings = pass.TextureSettings[texture.Key];
            if (settings.Compression != TextureCompression.None)
            {
                // Its page is named as it is, and holds it at (0, 0) at its authored size.
                (int width, int height) = TexturePixels.Size(pass.Full(texture.Path))!.Value;
                pass.TextureMap.AddTexture(texture.Key, new TextureEntryJson { Page = texture.Key, X = 0, Y = 0, Width = width, Height = height });
                pass.TextureMap.AddPage(texture.Key, TextureEntryJson.Facts(settings.Format, settings.Sampling, settings.Compression)!);
            }
            else if (TextureEntryJson.Facts(settings.Format, settings.Sampling) is { } facts)
            {
                pass.TextureMap.AddTexture(texture.Key, facts);
            }
        }

        foreach (Source texture in packed.Concat(shipped))
        {
            pass.Assets.Index.Texture(texture);
            pass.Declare(texture, pass.TextureSettings[texture.Key], TextureMembers.Write);
        }
    }

    // The settings an unpacked texture's shipped file derives from besides its texels.
    private static string Variant(ResolvedTexture settings) =>
        settings.Compression != TextureCompression.None ? $"compression={settings.Compression}"
            : settings.Format == TextureFormatSetting.R8 ? "format=r8"
            : string.Empty;
}
