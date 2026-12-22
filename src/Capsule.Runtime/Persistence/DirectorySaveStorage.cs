using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Diagnostics;
using Capsule.Persistence;

namespace Capsule.Runtime.Persistence;

/// <summary>Keeps each document as a <c>&lt;name&gt;.save.json</c> file under one directory.</summary>
/// <remarks>
/// A file is UTF-8 without a byte-order mark, LF and two-space indent. It holds the engine's <c>metadata</c>
/// and the game's JSON verbatim as <c>document</c>. A write is staged as <c>.save.json.tmp</c>, flushed to the disk
/// and swapped in, keeping the previous file as <c>.save.json.bak</c>, which restores as the document's backup. At
/// restore, a file that is not valid UTF-8 JSON is set aside as <c>.save.json.corrupt</c> and its backup restored in its place,
/// with a warning either way. A document set aside later is moved to the same name.
/// </remarks>
public sealed class DirectorySaveStorage : ISaveStorage
{
    private const string Extension = ".save.json";
    private const string StagingSuffix = ".tmp";
    private const string BackupSuffix = ".bak";
    private const string CorruptSuffix = ".corrupt";

    // One level of nesting inside the envelope, the depth every line of the document sits at.
    private const string DocumentIndent = "\n  ";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    // The writer takes a document up to 64 levels deep, and the envelope adds one.
    private static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 65 };

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    // Created on the first persist, and a run that never saves allocates no writer.
    private ArrayBufferWriter<byte>? _buffer;
    private Utf8JsonWriter? _writer;

    /// <summary>The directory documents are stored in, as a full path. It is created on the first write.</summary>
    public string Directory { get; }

    /// <summary>Stores documents under <paramref name="directory"/>. A relative path resolves against the working directory.</summary>
    public DirectorySaveStorage(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory = Path.GetFullPath(directory);
    }

    /// <inheritdoc/>
    /// <exception cref="IOException">A file could not be read, moved or copied. The run does not boot.</exception>
    /// <exception cref="UnauthorizedAccessException">The directory or a file in it denies access.</exception>
    public void Restore(Action<RestoredSave> restore)
    {
        ArgumentNullException.ThrowIfNull(restore);

        if (!System.IO.Directory.Exists(Directory))
        {
            return;
        }

        // Listed before anything is moved: a set-aside changes the directory under a lazy walk.
        foreach (string path in System.IO.Directory.GetFiles(Directory))
        {
            // A backup alone is a set-aside whose promoted backup never landed, and it is restored in place of the primary.
            bool alone = path.EndsWith(Extension + BackupSuffix, StringComparison.Ordinal) && !File.Exists(path[..^BackupSuffix.Length]);
            string primary = alone ? path[..^BackupSuffix.Length] : path;
            string file = Path.GetFileName(primary);
            if (!file.EndsWith(Extension, StringComparison.Ordinal))
            {
                continue;
            }

            // A name no key can spell was never written by a game.
            string name = file[..^Extension.Length];
            if (!SafeName.IsOneSafeDirectoryName(name))
            {
                continue;
            }

            string backup = primary + BackupSuffix;
            if (alone)
            {
                if (TryParse(backup, out string promoted, out SaveMetadata stamp))
                {
                    File.Copy(backup, primary);
                    Log.Warning($"save '{name}' was held only by its backup, which is restored in its place");
                    restore(new RestoredSave(name, promoted, stamp));
                }

                continue;
            }

            if (TryParse(primary, out string document, out SaveMetadata info))
            {
                restore(new RestoredSave(name, document, info, File.Exists(backup) && TryParse(backup, out string previous, out _) ? previous : null));
                continue;
            }

            File.Move(primary, primary + CorruptSuffix, overwrite: true);

            if (File.Exists(backup) && TryParse(backup, out document, out info))
            {
                File.Copy(backup, primary, overwrite: true);
                Log.Warning($"save '{name}' was corrupt and is set aside as '{file}{CorruptSuffix}'. Its backup is restored in its place");
                restore(new RestoredSave(name, document, info));
            }
            else
            {
                Log.Warning($"save '{name}' was corrupt and is set aside as '{file}{CorruptSuffix}'. It has no usable backup and reads as absent");
            }
        }
    }

    /// <inheritdoc/>
    /// <exception cref="IOException">The staged file could not be written or swapped in.</exception>
    /// <exception cref="UnauthorizedAccessException">The directory or the file denies access.</exception>
    public void Persist(string name, string document, SaveMetadata metadata)
    {
        ThrowIfUnsafe(name);
        ArgumentNullException.ThrowIfNull(document);

        _buffer ??= new ArrayBufferWriter<byte>();
        _writer ??= new Utf8JsonWriter(_buffer, WriterOptions);

        _buffer.ResetWrittenCount();
        _writer.Reset(_buffer);

        _writer.WriteStartObject();
        _writer.WritePropertyName("metadata");
        JsonSerializer.Serialize(_writer, metadata, SaveFileJsonContext.Default.SaveMetadata);
        _writer.WritePropertyName("document");

        // A JSON string never holds a raw newline. Every newline in the document is between tokens
        // and indenting each line by the envelope's depth changes no value. The read strips the same
        // indent and hands the text back as written.
        _writer.WriteRawValue(document.Replace("\n", DocumentIndent, StringComparison.Ordinal));
        _writer.WriteEndObject();
        _writer.Flush();
        _buffer.Write("\n"u8);

        System.IO.Directory.CreateDirectory(Directory);

        string primary = PathOf(name);
        string staging = primary + StagingSuffix;

        // On the disk before the swap. A power loss after it cannot leave the swapped-in file empty.
        using (FileStream file = new(staging, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(_buffer.WrittenSpan);
            file.Flush(flushToDisk: true);
        }

        if (File.Exists(primary))
        {
            // Metadata errors are ignored because on exFAT, FAT and some network volumes, where a
            // portable build beside its executable lives, ReplaceFile cannot merge ACLs or streams and
            // would fail the swap over metadata the save never needed.
            File.Replace(staging, primary, primary + BackupSuffix, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(staging, primary);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Moves the file to <c>.save.json.corrupt</c>, replacing one set aside before, and leaves its backup.</remarks>
    /// <exception cref="IOException">The file is in use.</exception>
    /// <exception cref="UnauthorizedAccessException">The file denies access.</exception>
    public void SetAside(string name)
    {
        ThrowIfUnsafe(name);

        string primary = PathOf(name);
        if (File.Exists(primary))
        {
            File.Move(primary, primary + CorruptSuffix, overwrite: true);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Removes the file, its backup and any staged write. A set-aside corrupt file stays.</remarks>
    /// <exception cref="IOException">A file is in use.</exception>
    /// <exception cref="UnauthorizedAccessException">A file denies access.</exception>
    public void Delete(string name)
    {
        ThrowIfUnsafe(name);

        string primary = PathOf(name);

        // The backup goes first. A backup left alone would restore as an unfinished set-aside. The first write creates
        // the directory, and until then nothing is there to remove.
        try
        {
            File.Delete(primary + BackupSuffix);
            File.Delete(primary);
            File.Delete(primary + StagingSuffix);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    /// <inheritdoc/>
    /// <remarks>Each change is durable once its call returns, and this does nothing.</remarks>
    public void Commit()
    {
    }

    private static bool TryParse(string path, out string document, out SaveMetadata metadata)
    {
        byte[] bytes = File.ReadAllBytes(path);

        // A hand-edited file may carry a byte-order mark, which the parser does not skip.
        ReadOnlyMemory<byte> text = bytes.AsSpan().StartsWith(Utf8Bom) ? bytes.AsMemory(Utf8Bom.Length) : bytes;

        try
        {
            using JsonDocument parsed = JsonDocument.Parse(text, ReadOptions);
            JsonElement root = parsed.RootElement;

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("metadata", out JsonElement head)
                && head.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("document", out JsonElement body))
            {
                metadata = head.Deserialize(SaveFileJsonContext.Default.SaveMetadata);
                document = body.GetRawText().Replace(DocumentIndent, "\n", StringComparison.Ordinal);

                return true;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // The parser passes an invalid UTF-8 byte inside a string, and reading its text throws the second.
        }

        document = "";
        metadata = default;

        return false;
    }

    private static void ThrowIfUnsafe(string name)
    {
        if (!SafeName.IsOneSafeDirectoryName(name))
        {
            throw new ArgumentException("Save name is not one safe file name. Use a name with no separators or reserved characters.", nameof(name));
        }
    }

    private string PathOf(string name) => Path.Combine(Directory, name + Extension);
}

// The envelope's `metadata` half: camel-cased ISO-8601 instants with their offsets. Reflection-based
// serialization is off solution-wide. This generated context reads and writes it.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SaveMetadata))]
internal sealed partial class SaveFileJsonContext : JsonSerializerContext;
