using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Assets;
using Capsule.Audio;
using Capsule.Localization;
using Capsule.Navigation;
using Capsule.Rendering;
using Capsule.Tiles;

namespace Capsule.Scenes;

/// <summary>
/// The authorable member values of one scene-document entry, of the document itself or of one object nested in
/// either, which the generated applier of the owner's class reads into the
/// <see cref="AuthorableAttribute"/> members by key.
/// </summary>
/// <remarks>
/// A read that meets an absent key, a JSON null or the wrong JSON throws
/// <see cref="SceneDocumentFormatException"/> naming the entry or the document, the key path and the form to write.
/// The applier checks <see cref="Has"/> before reading an optional member and <see cref="IsNull"/> before
/// reading a nullable one. <see cref="Array{T}"/> hands each element to the applier's read as a
/// value of its own, whose reads take the array's key. The applier first names every key its class takes to
/// <see cref="Declares"/>, which fails the same way on any other.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct AuthoredMembers
{
    private const string TypeKey = SceneDocumentKeys.MemberObject.Type;

    // Plain options with no reflection-based resolver, which a trimmed or ahead-of-time build keeps.
    private static readonly JsonSerializerOptions ConverterOptions = new();

    // What every owner of one composition shares, or null for a spawn built in code.
    private readonly Composition? _owner;

    // The object holding the members beside its reserved keys, undefined when none are authored, or one element of an
    // authored array.
    private readonly JsonElement _value;

    // The element's index, or -1 for the members themselves.
    private readonly int _index;

    // The key path from the owner to these values, as "exit." or "items[2].", and empty at the top.
    private readonly string _path;

    // The owner's index among the document's entries, or -1 for the document itself.
    private readonly int _entry;

    // Whether the member holding this object takes another in its place, which the object's type key names.
    private readonly bool _replaces;

    // Whether the applier of the class composed has named its keys. A base class's applier then names fewer.
    private readonly bool _declared;

    // The members authored holds for the document's entry at index entry, or for the document itself at -1.
    internal AuthoredMembers(Composition owner, JsonElement authored, int entry)
        : this(owner, authored, string.Empty, entry, replaces: false)
    {
    }

    // The members of one tile a tile set file lists, at path within it.
    internal AuthoredMembers(Composition file, JsonElement tile, string path)
        : this(file, tile, path, -1, replaces: true)
    {
    }

    private AuthoredMembers(Composition owner, JsonElement authored, string path, int entry, bool replaces)
    {
        _owner = owner;
        _value = authored;
        _index = -1;
        _path = path;
        _entry = entry;
        _replaces = replaces;
    }

    // One element of an authored array, read by the array's key.
    private AuthoredMembers(AuthoredMembers array, JsonElement element, int index)
    {
        this = array;
        _value = element;
        _index = index;
    }

    // These members with their keys named.
    private AuthoredMembers(AuthoredMembers members)
    {
        this = members;
        _declared = true;
    }

    /// <summary>Whether the members author <paramref name="key"/>, as a JSON null included.</summary>
    public bool Has(string key) => Find(key, out _);

    /// <summary>Whether the members author <paramref name="key"/> as a JSON null.</summary>
    public bool IsNull(string key) => Find(key, out JsonElement value) && value.ValueKind == JsonValueKind.Null;

    /// <summary>Reads a <see langword="bool"/>, written <c>true</c> or <c>false</c>.</summary>
    public bool Bool(string key) => Authored(key).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Mismatch(key, "bool", "true or false"),
    };

    /// <summary>Reads an <see langword="int"/>, written as a whole number in range.</summary>
    public int Int(string key) =>
        Authored(key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int read)
            ? read
            : throw Mismatch(key, "int", "a whole number from -2147483648 to 2147483647");

    /// <summary>Reads a <see langword="float"/>, written as a finite number.</summary>
    public float Float(string key) =>
        TryFloat(Authored(key), out float read) ? read : throw Mismatch(key, "float", "a finite number");

    /// <summary>Reads a <see langword="string"/>.</summary>
    public string String(string key) =>
        Quoted(Authored(key)) ?? throw Mismatch(key, "string", "a string in quotes");

    /// <summary>Reads a <see cref="System.Numerics.Vector2"/>, written <c>[x, y]</c> with both finite.</summary>
    public Vector2 Vector2(string key)
    {
        Span<float> read = stackalloc float[2];

        return TryFloats(Authored(key), read)
            ? new Vector2(read[0], read[1])
            : throw Mismatch(key, "Vector2", "[x, y] with both numbers finite");
    }

    /// <summary>
    /// Reads a <see cref="Capsule.Rendering.Rect"/>, written <c>[left, top, right, bottom]</c> with all four finite
    /// and neither pair of edges crossed.
    /// </summary>
    public Rect Rect(string key)
    {
        Span<float> read = stackalloc float[4];

        return TryFloats(Authored(key), read)
            && read[2] >= read[0]
            && read[3] >= read[1]
            ? Capsule.Rendering.Rect.FromEdges(read[0], read[1], read[2], read[3])
            : throw Mismatch(key, "Rect", "[left, top, right, bottom] with all four finite, right no less than left and bottom no less than top");
    }

    /// <summary>
    /// Reads a <see cref="Path2D"/>, written as its points <c>[[x, y], [x, y]]</c>, at least two of them, all finite
    /// and not all the same.
    /// </summary>
    public Path2D Path(string key)
    {
        if (Authored(key).ValueKind != JsonValueKind.Array)
        {
            throw Mismatch(key, "Path2D", "its points, [[x, y], [x, y]]");
        }

        try
        {
            return new Path2D(Array(key, element => element.Vector2(key)));
        }
        catch (ArgumentException ex)
        {
            throw new SceneDocumentFormatException($"{Sets(key)} to points that make no path. {ex.Message}", ex);
        }
    }

    /// <summary>Reads a <see cref="ColorRgba"/>, written <c>"#rrggbb"</c> or <c>"#rrggbbaa"</c>.</summary>
    public ColorRgba Color(string key) =>
        ColorRgba.TryReadHex(Quoted(Authored(key)), out ColorRgba read)
            ? read
            : throw Mismatch(key, "ColorRgba", "\"#rrggbb\" or \"#rrggbbaa\"");

    /// <summary>Reads the enum member or definition the members name, which the applier then matches.</summary>
    public string Name(string key) =>
        Quoted(Authored(key)) ?? throw Mismatch(key, "a name", "a name in quotes");

    /// <summary>The failure for a name that matches none of <paramref name="names"/>.</summary>
    /// <param name="key">The member's key.</param>
    /// <param name="names">Every name the member accepts, comma-joined.</param>
    public SceneDocumentFormatException NotAName(string key, string names) =>
        new($"{Sets(key)} to {Found(Authored(key))}, which names nothing the member accepts. Write one of: {names}.");

    /// <summary>
    /// Reads a <c>[Flags]</c> enum's value, written as its members' names joined by commas, as the
    /// bits of each name ORed together. An empty string is no flags.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="member">The bits one camel-cased name stands for, or null for a name the enum lacks.</param>
    /// <param name="names">Every name the member accepts, comma-joined.</param>
    public ulong Flags(string key, Func<string, ulong?> member, string names)
    {
        ArgumentNullException.ThrowIfNull(member);
        JsonElement value = Authored(key);
        if (Quoted(value) is not { } text)
        {
            throw Mismatch(key, "flags", "member names in quotes, joined by commas");
        }

        ulong flags = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return flags;
        }

        foreach (string name in text.Split(','))
        {
            flags |= member(name.Trim()) ?? throw new SceneDocumentFormatException(
                $"{Sets(key)} to {Found(value)}, whose \"{name.Trim()}\" names nothing the member accepts. Write one or more of: {names}, joined by commas.");
        }

        return flags;
    }

    /// <summary>
    /// Reads a texture, written as its key and extension as <c>"textures/hazard.png"</c> in any spelling
    /// that keys the same. The texture joins the scene's preload.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="find">The texture a normalized key and extension name, or null for one the game does not ship.</param>
    public TextureHandle Texture(string key, Func<string, TextureHandle?> find) =>
        Asset(
            key,
            find,
            AssetPaths.NormalizePath,
            "a texture's key and extension, as \"textures/hazard.png\"",
            "Write the key and extension of a texture under Assets/.",
            static (assets, texture) => assets.Add(texture));

    /// <summary>
    /// Reads a sound, written as its key and extension as <c>"audio/step.wav"</c> in any spelling that
    /// keys the same. The sound joins the scene's preload.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="find">The sound a normalized key and extension name, or null for one the game does not ship.</param>
    public AudioClip Sound(string key, Func<string, AudioClip?> find) =>
        Asset(
            key,
            find,
            AssetPaths.NormalizePath,
            "a sound's key and extension, as \"audio/step.wav\"",
            "Write the key and extension of a sound under Assets/.",
            static (assets, clip) => assets.Add(clip));

    /// <summary>
    /// Reads a scene document's key, written with no extension as <c>"scenes/halls/hall"</c> in any
    /// spelling that keys the same. The scene loads nothing until a request opens it.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="find">The scene a normalized key names, or null for one the game does not ship.</param>
    public SceneKey Scene(string key, Func<string, SceneKey?> find) =>
        Asset(
            key,
            find,
            static text => AssetPaths.NormalizeKey(text, out _),
            "a scene document's key, as \"scenes/halls/hall\"",
            "Write the key of a scene document under Assets/, with no extension.",
            join: null);

    /// <summary>Reads a text, written as its key path exactly as its source language authors it, as <c>"hints.jump"</c>.</summary>
    /// <param name="key">The member's key.</param>
    /// <param name="find">The text a key path names, or null for one the game does not ship.</param>
    public TextKey Text(string key, Func<string, TextKey?> find) =>
        Asset(
            key,
            find,
            static text => text,
            "a text's key path, as \"hints.jump\"",
            "Write the key path of a text in the source language's .strings.json files.",
            join: null);

    /// <summary>
    /// Reads an array, written <c>[a, b, c]</c>, into a new array with one element read by
    /// <paramref name="element"/> per authored element.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="element">Reads one element from the value it is handed, by the same key.</param>
    public T[] Array<T>(string key, Func<AuthoredMembers, T> element)
    {
        ArgumentNullException.ThrowIfNull(element);
        JsonElement value = Authored(key);
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Mismatch(key, typeof(T).Name + "[]", "an array, [a, b, c]");
        }

        T[] read = new T[value.GetArrayLength()];
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            read[index] = element(new AuthoredMembers(this, item, index));
            index++;
        }

        return read;
    }

    /// <summary>
    /// Reads a tile map, written as its path under <c>Assets/</c> as <c>"scenes/hall/floor.tilemap.json"</c>. Every scene
    /// composed from the document receives the same cells and tile types.
    /// </summary>
    /// <param name="key">The member's key.</param>
    /// <param name="tile">Reads one tile the map's set lists off the members it is handed.</param>
    public TileMapFile TileMap(string key, Func<AuthoredMembers, TileType> tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        string path = Quoted(Authored(key)) ?? throw Mismatch(key, "a tile map", "a tile map's path, as \"scenes/hall/floor.tilemap.json\"");
        TileMapFile file = _owner!.TileFiles.Map(path) ?? throw new SceneDocumentFormatException(
            $"{Sets(key)} to the string \"{path}\", which names no tile map the document came with. Write the path of a {TileMapFile.Extension} under Assets/, and hand its text to SceneDocument.Parse where no build ships it.");
        file.Compose(tile, _owner.Assets);

        return file;
    }

    /// <summary>
    /// Reads a value through <typeparamref name="TConverter"/>, the converter the member's type names with
    /// <see cref="JsonConverterAttribute"/>. A JSON null is refused.
    /// </summary>
    public T Read<T, TConverter>(string key)
        where TConverter : JsonConverter<T>, new()
    {
        JsonElement value = Authored(key);
        if (value.ValueKind == JsonValueKind.Null)
        {
            throw Mismatch(key, typeof(T).Name, "the form " + typeof(TConverter).Name + " reads");
        }

        try
        {
            Utf8JsonReader reader = new(JsonMarshal.GetRawUtf8Value(value), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
            reader.Read();

            return new TConverter().Read(ref reader, typeof(T), ConverterOptions)!;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // new() constructs through reflection, which wraps what a throwing constructor throws.
            Exception cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

            throw new SceneDocumentFormatException(
                $"{Sets(key)} to {Found(value)}, which {typeof(TConverter).Name} could not read as {typeof(T).Name}: {cause.Message} Write the value in the form that converter reads.",
                cause);
        }
    }

    /// <summary>
    /// Reads the entity an entry id names, which must be a <typeparamref name="T"/> placed by the same
    /// document. It is read once every entry is constructed.
    /// </summary>
    public T Entity<T>(string key)
        where T : class
    {
        string id = Quoted(Authored(key)) ?? throw Mismatch(key, typeof(T).Name, "an entity's id in quotes");

        if (!_owner!.Placed.TryGetValue(id, out Entity? target))
        {
            throw new SceneDocumentFormatException(
                $"{Sets(key)} to \"{id}\", which names no entity in the document. Write the id of an entity entry.");
        }

        return target as T ?? throw new SceneDocumentFormatException(
            $"{Sets(key)} to entity \"{id}\", a {target.GetType().Name}, but the member takes {typeof(T).Name}. Write the id of an entity that is a {typeof(T).Name}.");
    }

    /// <summary>Reads an object, written <c>{ "member": value }</c>, as the values its class's authorable members read in turn.</summary>
    /// <param name="key">The member's key.</param>
    /// <param name="replaces">Whether the member takes a new object, whose class the object's own <c>type</c> key may then name.</param>
    public AuthoredMembers Object(string key, bool replaces)
    {
        JsonElement value = Authored(key);
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Mismatch(key, "an object", "{ \"member\": value }");
        }

        string path = _index < 0 ? $"{_path}{key}." : string.Create(CultureInfo.InvariantCulture, $"{_path}{key}[{_index}].");

        return new AuthoredMembers(_owner!, value, path, _entry, replaces);
    }

    /// <summary>The key of the class an object's <c>type</c> names, or null when it names none.</summary>
    /// <exception cref="SceneDocumentFormatException">The object names a class, and the member holding it takes no other object.</exception>
    public string? Type()
    {
        if (!Find(TypeKey, out JsonElement value))
        {
            return null;
        }

        if (!_replaces)
        {
            throw new SceneDocumentFormatException(
                $"{OwnerName} sets '{_path}{TypeKey}', but '{_path.TrimEnd('.')}' fills the object its member holds and has no setter to take another. Drop the type, or give the member a setter.");
        }

        return Quoted(value) ?? throw new SceneDocumentFormatException($"{OwnerName} sets '{_path}{TypeKey}' to {Found(value)}. Write the key of a class in quotes.");
    }

    /// <summary>The failure for an object whose <c>type</c> names no class the member takes, or that needs a type and names none.</summary>
    /// <param name="types">Every key the member takes, comma-joined, or empty when it takes none.</param>
    public SceneDocumentFormatException NotAType(string types)
    {
        string member = _path.TrimEnd('.');
        string fix = types.Length == 0 ? "No class the member takes has a key." : $"Write one of: {types}.";

        return Type() is { } type
            ? new($"{OwnerName} sets '{_path}{TypeKey}' to \"{type}\", which names no class '{member}' takes. {fix}")
            : new($"{OwnerName} sets '{member}' with no type, and the member holds no object to fill. {fix}");
    }

    /// <summary>
    /// Defers <paramref name="set"/> until every entry of the document is constructed, for a member that reads an
    /// entity reference.
    /// </summary>
    /// <param name="target">The object whose member <paramref name="set"/> assigns.</param>
    /// <param name="set">Reads the reference off the members it is handed and assigns it.</param>
    public void Link(object target, Action<object, AuthoredMembers> set)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(set);
        _owner!.Defer(target, set, this);
    }

    /// <summary>
    /// Refuses every key that is none of <paramref name="keys"/>, the ones the class's authorable members take, and
    /// returns the members to read. The appliers of its base classes, handed those, name fewer keys and refuse none.
    /// </summary>
    /// <param name="keys">The keys in declaration order.</param>
    /// <exception cref="SceneDocumentFormatException">The members author another key.</exception>
    public AuthoredMembers Declares(params ReadOnlySpan<string> keys)
    {
        if (_declared || _value.ValueKind != JsonValueKind.Object)
        {
            return this;
        }

        ReadOnlySpan<string> reserved = _path.Length > 0 ? [TypeKey] : _entry < 0 ? SceneDocumentKeys.Document.Keys : SceneDocumentKeys.Entry.Keys;
        List<string>? unknown = null;
        foreach (JsonProperty member in _value.EnumerateObject())
        {
            if (!SceneDocumentJson.IsNamed(member, keys) && !SceneDocumentJson.IsNamed(member, reserved))
            {
                (unknown ??= []).Add($"'{_path}{member.Name}'");
            }
        }

        return unknown is null ? new AuthoredMembers(this) : throw new SceneDocumentFormatException(
            $"{OwnerName} sets {string.Join(", ", unknown)}, which no authorable member takes. "
            + $"{(_path.Length == 0 ? "Its" : $"'{_path.TrimEnd('.')}'s")} authorable members are: {(keys.IsEmpty ? "none" : string.Join(", ", keys))}. Correct the key, or mark the member [Authorable].");
    }

    private string OwnerName => _owner?.Name(_entry) ?? "the spawn";

    // The refusal by an entity's constructor or a scene's setter of what the owner authors, as the failure naming the owner.
    internal SceneDocumentFormatException Refused(Exception defect) =>
        new($"{OwnerName} cannot be built: {defect.Message}", defect);

    // The owner and what it sets: a key, or one element of the array a key holds.
    private string Sets(string key) =>
        _index < 0 ? $"{OwnerName} sets '{_path}{key}'" : string.Create(CultureInfo.InvariantCulture, $"{OwnerName} sets '{_path}{key}' element {_index}");

    // Out of line, since a game's appliers call it once or more for every member of every class.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool Find(string key, out JsonElement value)
    {
        value = default;

        return _value.ValueKind == JsonValueKind.Object && _value.TryGetProperty(key, out value);
    }

    // The applier reads an optional member only after Has. An absent key here is a required member.
    private JsonElement Authored(string key) =>
        _index >= 0 ? _value
        : Find(key, out JsonElement value)
            ? value
            : throw new SceneDocumentFormatException(
                $"{OwnerName} omits '{_path}{key}', which its class requires. Add \"{key}\" to {(_path.Length > 0 ? $"'{_path.TrimEnd('.')}'" : _entry < 0 ? "the document" : "the entry")}.");

    private SceneDocumentFormatException Mismatch(string key, string expected, string form)
    {
        JsonElement value = Authored(key);

        return new(value.ValueKind == JsonValueKind.Null && _index < 0
            ? $"{Sets(key)} to null, which only a nullable member accepts. The member takes {expected}. Write {form}, or make the member nullable."
            : $"{Sets(key)} to {Found(value)}, but the member takes {expected}. Write {form}.");
    }

    // An asset the members name by key: the string it wrote, normalized, resolved through find, and joined to the
    // scene's preload where join adds it.
    private T Asset<T>(string key, Func<string, T?> find, Func<string, string?> normalize, string form, string fix, Action<AssetCollection, T>? join)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(find);
        string authored = Quoted(Authored(key)) ?? throw Mismatch(key, typeof(T).Name, form);
        string? keyed = normalize(authored);
        T asset = keyed is not null && find(keyed) is { } found
            ? found
            : throw new SceneDocumentFormatException($"{Sets(key)} to the string \"{authored}\", but no {typeof(T).Name} keys as \"{keyed ?? authored}\". {fix}");
        if (_owner?.Assets is { } assets)
        {
            join?.Invoke(assets, asset);
        }

        return asset;
    }

    // The text of a string value, or null for any other value.
    private static string? Quoted(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // A number that reads as a finite float.
    private static bool TryFloat(JsonElement value, out float read)
    {
        read = float.NaN;

        return value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out read) && float.IsFinite(read);
    }

    // An array of exactly read.Length finite numbers.
    private static bool TryFloats(JsonElement value, Span<float> read)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != read.Length)
        {
            return false;
        }

        int count = 0;
        foreach (JsonElement element in value.EnumerateArray())
        {
            if (!TryFloat(element, out read[count++]))
            {
                return false;
            }
        }

        return true;
    }

    // What the document wrote, short enough for one line of a message.
    private static string Found(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => $"the string \"{value.GetString()}\"",
        JsonValueKind.Number => $"the number {value.GetRawText()}",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => "null",
    };

    // What every owner of one composition shares: how a message names an owner, what references resolve against, the
    // preload, the document's tile files, and every reference deferred until every owner is constructed.
    internal sealed class Composition
    {
        // The document whose entries own the values, or null for a tile set file's own.
        private readonly SceneDocument? _document;

        // The path of the tile set file, or null for a document.
        private readonly string? _file;

        // Each deferred reference: the object whose member set assigns, and the values it reads the reference from.
        private readonly List<(object Target, Action<object, AuthoredMembers> Set, AuthoredMembers From)> _links = [];

        internal TileFiles TileFiles { get; }

        internal Dictionary<string, Entity> Placed { get; } = [];

        internal AssetCollection Assets { get; }

        // The document's entries and its own members.
        internal Composition(SceneDocument document, AssetCollection assets)
        {
            _document = document;
            Assets = assets;
            TileFiles = document.TileFiles;
        }

        // The tiles of the tile set file at path. No reference resolves in one.
        internal Composition(string path, AssetCollection assets)
        {
            _file = path;
            Assets = assets;
            TileFiles = TileFiles.None;
        }

        // How a message names the owner of entry's values, where an entry of -1 is the document or file itself.
        internal string Name(int entry) =>
            _document is null || entry < 0 ? _file ?? "the scene document" : _document.Describe(entry);

        internal void Defer(object target, Action<object, AuthoredMembers> set, AuthoredMembers from) => _links.Add((target, set, from));

        // Sets every reference deferred so far, in document order.
        internal void Link()
        {
            foreach ((object target, Action<object, AuthoredMembers> set, AuthoredMembers from) in _links)
            {
                set(target, from);
            }

            _links.Clear();
        }
    }
}
