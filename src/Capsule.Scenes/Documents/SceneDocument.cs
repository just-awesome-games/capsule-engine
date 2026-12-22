using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Capsule.Assets;
using Capsule.Tiles;

namespace Capsule.Scenes;

/// <summary>A scene as data: its ordered entries and the members it authors, each as raw JSON its class reads.</summary>
/// <remarks>
/// File order is composition order. The constructor enforces the format's invariants, and every
/// document that exists is valid. <see cref="Parse"/> reads the JSON form and <see cref="ToJson"/> writes it.
/// </remarks>
public sealed class SceneDocument
{
    private const string KeyForm =
        "A key is one or more '/'-joined segments of ASCII letters, digits, hyphens and underscores, none of them a reserved Windows device name.";

    private readonly SceneDocumentEntry[] _entries;

    /// <summary>The key of the abstract <see cref="Scene"/> subclass the composed scene derives from, or null.</summary>
    public string? BaseScene { get; }

    // The document's members, or null when it authors none.
    internal AuthoredObject? Authored { get; }

    // The tile maps its entries name and the sets those paint from.
    internal TileFiles TileFiles { get; } = TileFiles.None;

    /// <summary>A validated document over <paramref name="entries"/>.</summary>
    /// <param name="entries">Every entry, in composition order.</param>
    /// <param name="members">
    /// The document's other top-level keys as one JSON object, or null when it authors none. Each sets the
    /// authorable member of that name on the composed scene.
    /// </param>
    /// <param name="baseScene">The key of the abstract <see cref="Scene"/> subclass the composed scene derives from, or null.</param>
    /// <exception cref="ArgumentException">The document is malformed. The message names the defect.</exception>
    /// <example>
    /// A document whose scene member names one of its entries:
    /// <code>
    /// JsonElement members = JsonSerializer.SerializeToElement(new { startBounds = "hall-bounds" });
    /// SceneDocument document = new([new SceneDocumentEntry("camera-bounds") { Id = "hall-bounds" }], members);
    /// </code>
    /// </example>
    public SceneDocument(IReadOnlyList<SceneDocumentEntry> entries, JsonElement? members = null, string? baseScene = null)
        : this([.. entries ?? throw new ArgumentNullException(nameof(entries))], ObjectOf(members), baseScene, parsed: false)
    {
    }

    // document with the tile files its entries name.
    internal SceneDocument(SceneDocument document, TileFiles tileFiles)
    {
        _entries = document._entries;
        Authored = document.Authored;
        BaseScene = document.BaseScene;
        TileFiles = tileFiles;
    }

    // A document over entries, which it keeps. A parsed document refuses a defect as a malformed file, and
    // one built in code refuses it as a bad argument.
    internal SceneDocument(SceneDocumentEntry[] entries, AuthoredObject? members, string? baseScene, bool parsed)
    {
        _entries = entries;
        Authored = members;
        BaseScene = baseScene;

        ValidateRoot(parsed);
        ValidateEntries(parsed);
    }

    /// <summary>Every entry, in composition order.</summary>
    public ReadOnlySpan<SceneDocumentEntry> Entries => _entries;

    /// <summary>The document's other top-level keys as one JSON object, or null when it authors none.</summary>
    /// <remarks>Each read builds a new object, which holds every key once.</remarks>
    public JsonElement? Members => Authored?.ToElement();

    /// <summary>Reads a document from its JSON form.</summary>
    /// <param name="json">The scene document's text.</param>
    /// <param name="tileFiles">
    /// The text of each tile map the document places and each tile set those name, by its path under <c>Assets/</c>, or
    /// null for none.
    /// </param>
    /// <exception cref="SceneDocumentFormatException">The JSON is malformed, or the document or a tile file breaks its format.</exception>
    /// <example>
    /// <code>
    /// SceneDocument document = SceneDocument.Parse(room, new Dictionary&lt;string, string&gt;
    /// {
    ///     ["scenes/room/terrain.tilemap.json"] = terrain,
    ///     ["tilesets/ground.tileset.json"] = ground,
    /// });
    /// </code>
    /// </example>
    public static SceneDocument Parse(string json, IReadOnlyDictionary<string, string>? tileFiles = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        SceneDocument document = SceneDocumentJson.Read(Encoding.UTF8.GetBytes(json));

        return tileFiles is null ? document : new SceneDocument(document, TileFiles.Parse(tileFiles));
    }

    /// <summary>Writes the document as compact JSON, which <see cref="Parse"/> reads back to the same entries and members.</summary>
    /// <remarks>The same document always writes the same text. Its tile files are not part of it.</remarks>
    public string ToJson() => Encoding.UTF8.GetString(SceneDocumentJson.Write(this));

    // How a message names the entry at index: its place in the list and what it places.
    private static string Describe(SceneDocumentEntry entry, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"entities[{index}] ('{entry.Type}' at ({entry.Spawn.Position.X}, {entry.Spawn.Position.Y}))");

    private void ValidateEntries(bool parsed)
    {
        HashSet<string> seen = [];
        for (int i = 0; i < _entries.Length; i++)
        {
            SceneDocumentEntry entry = _entries[i];
            if (string.IsNullOrWhiteSpace(entry.Type))
            {
                throw Malformed(parsed, $"entities[{i}] has no type. Name the type key of the entity class it places.");
            }

            if (entry.Id is { } id)
            {
                if (!SceneDocumentEntry.IsId(id))
                {
                    throw Malformed(parsed, $"{Describe(entry, i)} has id \"{id}\", which is not an id. Write lower-case words joined by hyphens, as \"north-door\", or omit it.");
                }

                if (!seen.Add(id))
                {
                    throw Malformed(parsed, $"{Describe(entry, i)} has id \"{id}\", which an earlier entry has. Give every entry a unique id.");
                }
            }

            if (entry.Spawn.Name is { } name && string.IsNullOrWhiteSpace(name))
            {
                throw Malformed(parsed, $"{Describe(entry, i)} has a blank name. Write a name, or omit it.");
            }

            if (entry.Spawn.Name is { } numbered && Entity.EndsInNumber(numbered))
            {
                throw Malformed(parsed, $"{Describe(entry, i)} is named '{numbered}', which ends in a number in parentheses. The scene numbers a name itself. Write the name without it.");
            }

            // NaN and the infinities have no JSON number. A document holding one could not be written out.
            EntitySpawn spawn = entry.Spawn;
            Vector2 factor = spawn.ScrollFactor ?? Vector2.One;
            Vector2 offset = spawn.ScrollOffset ?? Vector2.Zero;
            if (!float.IsFinite(spawn.Position.X) || !float.IsFinite(spawn.Position.Y) || !float.IsFinite(spawn.Rotation)
                || !float.IsFinite(factor.X) || !float.IsFinite(factor.Y) || !float.IsFinite(offset.X) || !float.IsFinite(offset.Y))
            {
                throw Malformed(parsed, $"{Describe(entry, i)} places with a number that is not finite. Make its position, rotation, scroll factor and scroll offset finite.");
            }

            // A scale of zero or less has no size, and a non-finite one has no JSON number.
            if (!IsScale(spawn.Scale.X) || !IsScale(spawn.Scale.Y))
            {
                throw Malformed(parsed, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Describe(entry, i)} is scaled ({spawn.Scale.X}, {spawn.Scale.Y}), which is not a scale. Make both factors finite and greater than zero."));
            }

            // What each key means is the claiming class's contract, checked when the entry spawns.
            if (entry.Refusal is { } refusal)
            {
                throw Malformed(parsed, $"{Describe(entry, i)} has members that are {refusal}");
            }

            if (Array.Find(entry.Authored?.Keys ?? [], SceneDocumentKeys.Entry.Contains) is { } entryKey)
            {
                throw Malformed(parsed, $"{Describe(entry, i)} has a member '{entryKey}', which the format reserves for the entry itself. Set it on the entry.");
            }
        }
    }

    private void ValidateRoot(bool parsed)
    {
        if (BaseScene is { } baseScene && !AssetPaths.IsKey(baseScene))
        {
            throw Malformed(parsed, $"baseScene is '{baseScene}', which is not a key. {KeyForm}", "baseScene");
        }

        if (Array.Find(Authored?.Keys ?? [], SceneDocumentKeys.Document.Contains) is { } rootKey)
        {
            throw Malformed(parsed, $"the scene's members include '{rootKey}', which the format reserves for the document itself. Set it on the document.", "members");
        }
    }

    // The members a caller handed in.
    private static AuthoredObject? ObjectOf(JsonElement? members)
    {
        if (members is not { } handed)
        {
            return null;
        }

        (AuthoredObject? authored, string? refusal) = AuthoredObject.From(handed, SceneDocumentJson.MaxDepth);

        return refusal is null ? authored : throw new ArgumentException($"the scene's members are {refusal}", nameof(members));
    }

    private static bool IsScale(float factor) => float.IsFinite(factor) && factor > 0f;

    private static Exception Malformed(bool parsed, string message, string parameterName = "entries") =>
        parsed ? new SceneDocumentFormatException(message) : new ArgumentException(message, parameterName);
}
