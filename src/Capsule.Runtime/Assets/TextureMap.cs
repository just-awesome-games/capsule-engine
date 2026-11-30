using System.Numerics;
using System.Text.Json;
using Capsule.Assets;
using Capsule.Rendering;

namespace Capsule.Runtime.Assets;

// Where a packed texture's texels are: the page that holds it, the texel its (0, 0) landed on and its size.
internal readonly record struct AtlasSlot(TextureHandle Page, int X, int Y, int Width, int Height)
{
    // Where the texture's (0, 0) sits on a page of this size and how far it spans, as fractions of the page.
    internal Vector4 RegionOn(int pageWidth, int pageHeight) =>
        new((float)X / pageWidth, (float)Y / pageHeight, (float)Width / pageWidth, (float)Height / pageHeight);
}

// A texture file's settings. The default is four channels, filtered linearly, uncompressed.
internal readonly record struct TextureFacts(bool SingleChannel, TextureSampling Sampling, TextureCompression Compression = TextureCompression.None);

// The map the build shipped: which texture handles are served from a page instead of a file of their
// own, and which files carry a non-default format, sampling or compression. A compressed page is a
// .dds file. Read once at boot. A game with every texture unpacked and default ships no map, and every
// handle resolves to itself.
internal sealed class TextureMap
{
    private const string MapPath = "assets/textures.json";

    internal static readonly TextureMap Empty = new([], []);

    private readonly Dictionary<TextureHandle, AtlasSlot> _slots;
    private readonly Dictionary<TextureHandle, TextureFacts> _facts;

    // A compressed page's name, or null when the game ships none.
    internal string? Compressed { get; }

    private TextureMap(Dictionary<TextureHandle, AtlasSlot> slots, Dictionary<TextureHandle, TextureFacts> facts)
    {
        _slots = slots;
        _facts = facts;
        Compressed = facts.FirstOrDefault(static file => file.Value.Compression != TextureCompression.None).Key.Name;
    }

    // The map shipped at the content root, or Empty when none shipped.
    internal static TextureMap Load(HostPlatform platform)
    {
        Stream file;
        try
        {
            file = platform.OpenContent(MapPath);
        }
        catch (IOException missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return Empty;
        }

        using (file)
        {
            return Parse(file, MapPath);
        }
    }

    // Throws InvalidDataException when the map is malformed. A shipped map is derived, and a defect in
    // it means the build went wrong.
    internal static TextureMap Parse(Stream json, string path)
    {
        TextureMapJson? raw;
        try
        {
            raw = JsonSerializer.Deserialize(json, TextureMapJsonContext.Default.TextureMapJson);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The texture map '{path}' is not valid JSON: {ex.Message}", ex);
        }

        if (raw?.Textures is not { } textures)
        {
            throw new InvalidDataException($"The texture map '{path}' declares no \"textures\".");
        }

        // Pages first, since a page's compression names its file.
        Dictionary<TextureHandle, TextureFacts> facts = [];
        Dictionary<string, string> extensions = new(StringComparer.Ordinal);
        foreach ((string page, TextureEntryJson? entry) in raw.Pages ?? new Dictionary<string, TextureEntryJson>())
        {
            TextureFacts pageFacts = Facts(entry ?? new TextureEntryJson());
            if (pageFacts.Compression != TextureCompression.None && pageFacts.SingleChannel)
            {
                throw new InvalidDataException($"The texture map '{path}' compresses the r8 page '{page}', which only an rgba page can be.");
            }

            string extension = pageFacts.Compression == TextureCompression.None ? ".png" : ".dds";
            extensions.Add(page, extension);
            facts.Add(new TextureHandle(page, extension), pageFacts);
        }

        Dictionary<TextureHandle, AtlasSlot> slots = new(textures.Count);
        foreach ((string key, TextureEntryJson? entry) in textures)
        {
            TextureHandle handle = new(key, ".png");
            if (entry?.Page is { Length: > 0 } page)
            {
                if (entry.X is not >= 0 || entry.Y is not >= 0)
                {
                    throw new InvalidDataException($"The texture map '{path}' gives '{key}' a page and no offset or a negative one.");
                }

                if (entry.Width is not > 0 || entry.Height is not > 0)
                {
                    throw new InvalidDataException($"The texture map '{path}' gives '{key}' a page and no size or an empty one.");
                }

                slots.Add(handle, new AtlasSlot(new TextureHandle(page, extensions.GetValueOrDefault(page, ".png")), entry.X.Value, entry.Y.Value, entry.Width.Value, entry.Height.Value));
            }
            else if (entry?.Compression is not null)
            {
                throw new InvalidDataException($"The texture map '{path}' compresses '{key}' outside a page, and only a page is compressed.");
            }
            else if (entry is null || (entry.Format is null && entry.Sampling is null))
            {
                throw new InvalidDataException($"The texture map '{path}' gives '{key}' no page and no setting.");
            }
            else
            {
                facts.Add(handle, Facts(entry));
            }
        }

        return new TextureMap(slots, facts);
    }

    internal bool TryGet(in TextureHandle handle, out AtlasSlot slot) => _slots.TryGetValue(handle, out slot);

    // The settings of a file the store loads: a page or an unpacked texture.
    internal TextureFacts Facts(in TextureHandle file) => _facts.GetValueOrDefault(file);

    // What the store must hold for these handles: each packed handle becomes its page, and the rest
    // stay themselves. Returns the list unchanged when nothing is packed, and a game with no atlas
    // allocates nothing.
    internal IReadOnlyList<TextureHandle> Residency(IReadOnlyList<TextureHandle> handles)
    {
        if (_slots.Count == 0)
        {
            return handles;
        }

        TextureHandle[] pages = new TextureHandle[handles.Count];
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i] = _slots.TryGetValue(handles[i], out AtlasSlot slot) ? slot.Page : handles[i];
        }

        return pages;
    }

    private static TextureFacts Facts(TextureEntryJson entry) =>
        new(entry.Format == TextureFormatSetting.R8, entry.Sampling ?? TextureSampling.Linear, entry.Compression ?? TextureCompression.None);
}
