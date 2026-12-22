using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Capsule.Diagnostics;

namespace Capsule.Persistence;

/// <summary>
/// A run's save documents, held in memory and reached through <c>Run.Saves</c>. Reads and writes
/// return at once, and the host persists each change on a writer thread after the step that made it.
/// </summary>
/// <remarks>
/// A step never waits for the medium. Changes the medium has not caught up with are coalesced: only the latest
/// version of a document lands. When the run ends, the host writes every change at once, trying again what the medium
/// refuses, for up to a few seconds. A run with no storage behind it persists and stamps nothing. A document that no
/// longer reads as its key's type, as <see cref="SaveKey{T}"/> states, is set aside with a warning at its first read,
/// and its backup read in its place, else it is absent.
/// </remarks>
public sealed class SaveStore
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    private readonly Dictionary<string, Entry> _documents = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];

    // What changed since the last hand-off, stamped by it.
    private readonly Dictionary<string, SaveChange> _pending = new(StringComparer.Ordinal);

    // Created on the first write. A run that never saves holds no serializer state.
    private ArrayBufferWriter<byte>? _buffer;
    private Utf8JsonWriter? _writer;

    internal SaveStore()
    {
    }

    /// <summary>
    /// Every document present, sorted ordinally. Invalidated by the next write or delete, each of
    /// which maintains the order in place, and by a read that sets a document aside with no backup that reads.
    /// </summary>
    public ReadOnlySpan<string> Names => CollectionsMarshal.AsSpan(_names);

    /// <summary>Reads the document, deserialized afresh, or the key's fallback when absent.</summary>
    /// <exception cref="KeyNotFoundException">The document is absent and the key declares no fallback.</exception>
    public T Read<T>(SaveKey<T> key) =>
        TryRead(key, out T value)
            ? value
            : JsonSerializer.Deserialize(
                key.FallbackJson ?? throw new KeyNotFoundException($"No save document is named '{key.Name}' and the key declares no fallback."),
                key.TypeInfo)!;

    /// <summary>Reads the document when present, deserialized afresh, reporting absence instead of using the key's fallback.</summary>
    public bool TryRead<T>(SaveKey<T> key, out T value)
    {
        ArgumentNullException.ThrowIfNull(key);

        ref Entry entry = ref CollectionsMarshal.GetValueRefOrNullRef(_documents, key.Name);
        if (Unsafe.IsNullRef(ref entry))
        {
            value = default!;
            return false;
        }

        // A document this run wrote reads back as written. Only one the medium restored is checked against its type.
        if (!entry.Unread)
        {
            value = JsonSerializer.Deserialize(entry.Document, key.TypeInfo)!;
            return true;
        }

        if (TryDeserialize(entry.Document, key, out value, out string? failure))
        {
            entry.Unread = false;
            entry.Backup = null;
            return true;
        }

        // The persisted document stays on the medium, out of reach of the writes that follow.
        if (entry.Backup is { } backup && TryDeserialize(backup, key, out value, out _))
        {
            entry.Document = backup;
            entry.Unread = false;
            entry.Backup = null;
            SaveChange.Merge(_pending, key.Name, new SaveChange(backup, SetAside: true));
            Log.Warning($"save '{key.Name}' no longer reads as {typeof(T).Name} and is set aside, and its backup is read in its place: {failure}");
            return true;
        }

        // Deleted once set aside. The medium keeps no backup that does not read either.
        Remove(key.Name, setAside: true);
        Log.Warning($"save '{key.Name}' no longer reads as {typeof(T).Name} and is set aside, and reads as absent: {failure}");
        value = default!;
        return false;
    }

    /// <summary>Replaces the document. The value is serialized before this returns.</summary>
    /// <remarks>
    /// A later mutation of <paramref name="value"/> does not reach the store. Writing what the document already holds
    /// persists nothing once this run has read or written it. Accepted after <c>Run.RequestExit</c>.
    /// </remarks>
    /// <exception cref="JsonException">The value cannot be serialized. The store is unchanged.</exception>
    public void Write<T>(SaveKey<T> key, T value)
    {
        ArgumentNullException.ThrowIfNull(key);

        string document = Serialize(key, value);

        // A restored document not yet read still carries the medium's backup, which a write discards.
        ref Entry held = ref CollectionsMarshal.GetValueRefOrNullRef(_documents, key.Name);
        if (!Unsafe.IsNullRef(ref held) && !held.Unread && held.Document == document)
        {
            return;
        }

        // What the medium held before is no longer this document's, nor its backup.
        ref Entry entry = ref Put(key.Name, document);
        entry.Unread = false;
        entry.Backup = null;
        SaveChange.Merge(_pending, key.Name, new SaveChange(document));
    }

    /// <summary>Whether the document is present.</summary>
    /// <remarks>A document not read since boot counts as present until a read finds it unreadable.</remarks>
    public bool Exists(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return _documents.ContainsKey(key.Name);
    }

    /// <summary>Removes the document. Accepted after <c>Run.RequestExit</c>.</summary>
    /// <remarks>
    /// A document deleted and written again in one step can be lost, old and new, on a disk that fails between the two.
    /// </remarks>
    /// <returns>Whether it was present.</returns>
    public bool Delete(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return Remove(key.Name, setAside: false);
    }

    /// <summary>
    /// When the host first and last handed the document to the medium. Null while the document is absent or
    /// not yet handed over.
    /// </summary>
    /// <remarks>
    /// This is host state, restored at boot and set when the host takes a step's changes, before the medium has
    /// written them. A document written this step shows its stamp from the next step. Reading it into gameplay takes an
    /// input the determinism contract does not cover.
    /// </remarks>
    public SaveMetadata? Metadata(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return _documents.TryGetValue(key.Name, out Entry entry) ? entry.Metadata : null;
    }

    // Whether a document was written or deleted since the last flush.
    internal bool IsDirty => _pending.Count > 0;

    // The host seam. A storage failure to restore propagates, because a run booted over saves it cannot
    // read would otherwise persist fresh documents over the player's.
    internal void Restore(ISaveStorage storage) => storage.Restore(Restore);

    // Merges what changed since the last hand-off into the host's own pending changes, each write stamped with `now`
    // from the host's clock.
    internal void Flush(Dictionary<string, SaveChange> pending, DateTimeOffset now)
    {
        foreach ((string name, SaveChange change) in _pending)
        {
            SaveMetadata stamp = default;
            if (change.Document is not null)
            {
                ref Entry entry = ref CollectionsMarshal.GetValueRefOrNullRef(_documents, name);
                stamp = new SaveMetadata(entry.Metadata?.CreatedAt ?? now, now);
                entry.Metadata = stamp;
            }

            SaveChange.Merge(pending, name, change with { Metadata = stamp });
        }

        _pending.Clear();
    }

    private void Restore(RestoredSave save)
    {
        ref Entry entry = ref Put(save.Name, save.Document);
        entry.Metadata = save.Metadata;
        entry.Unread = true;
        entry.Backup = save.Backup;
    }

    // A document a hand or a newer build left as JSON this type cannot hold, null included, is a failure and not a throw.
    // The serializer lets through whatever a setter or a constructor throws. It throws NotSupportedException itself for a
    // type it cannot build, which is the game's defect and not the document's.
    private static bool TryDeserialize<T>(string json, SaveKey<T> key, out T value, out string? failure)
    {
        try
        {
            value = JsonSerializer.Deserialize(json, key.TypeInfo)!;
            failure = value is null ? "the document is null" : null;
        }
        catch (Exception exception) when (exception is not NotSupportedException)
        {
            value = default!;
            failure = exception.Message;
        }

        return failure is null;
    }

    private bool Remove(string name, bool setAside)
    {
        if (!_documents.Remove(name))
        {
            return false;
        }

        _names.RemoveAt(_names.BinarySearch(name, StringComparer.Ordinal));
        SaveChange.Merge(_pending, name, new SaveChange(null, SetAside: setAside));
        return true;
    }

    // Sets the document under name, adding the name in order when it is new.
    private ref Entry Put(string name, string document)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_documents, name, out bool present);
        entry.Document = document;

        if (!present)
        {
            _names.Insert(~_names.BinarySearch(name, StringComparer.Ordinal), name);
        }

        return ref entry;
    }

    private string Serialize<T>(SaveKey<T> key, T value)
    {
        _buffer ??= new ArrayBufferWriter<byte>();
        _writer ??= new Utf8JsonWriter(_buffer, WriterOptions);

        _buffer.ResetWrittenCount();
        _writer.Reset(_buffer);

        // Serialized through the store's writer, not the type info's options. A game context declaring
        // the platform's newline would write CRLF on Windows.
        JsonSerializer.Serialize(_writer, value, key.TypeInfo);
        _writer.Flush();

        return Encoding.UTF8.GetString(_buffer.WrittenSpan);
    }

    private struct Entry
    {
        public string Document;
        public SaveMetadata? Metadata;

        // Whether the document is the medium's, not yet read as its key's type.
        public bool Unread;

        // The medium's previous write, held until the document first reads or is written.
        public string? Backup;
    }
}
