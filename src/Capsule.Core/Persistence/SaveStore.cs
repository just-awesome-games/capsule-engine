using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Capsule.Diagnostics;

namespace Capsule.Persistence;

/// <summary>
/// A run's save documents, held in memory and reached through <c>Run.Saves</c>. Reads are
/// synchronous, and a write or delete is persisted by the host after the step that made it and at
/// the run's teardown.
/// </summary>
/// <remarks>
/// A run with no storage behind it persists and stamps nothing. A document that no longer reads as its key's type, whatever
/// edited it, is set aside with a warning at its first read, and its backup read in its place, else it is absent.
/// </remarks>
public sealed class SaveStore
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    private readonly Dictionary<string, Entry> _documents = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    private readonly HashSet<string> _setAside = new(StringComparer.Ordinal);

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
        _setAside.Add(key.Name);
        if (entry.Backup is { } backup && TryDeserialize(backup, key, out value, out _))
        {
            entry.Document = backup;
            entry.Unread = false;
            entry.Backup = null;
            _dirty.Add(key.Name);
            Log.Warning($"save '{key.Name}' no longer reads as {typeof(T).Name} and is set aside, and its backup is read in its place: {failure}");
            return true;
        }

        // Deleted once set aside. The medium keeps no backup that does not read either.
        _documents.Remove(key.Name);
        _names.RemoveAt(_names.BinarySearch(key.Name, StringComparer.Ordinal));
        _dirty.Add(key.Name);
        Log.Warning($"save '{key.Name}' no longer reads as {typeof(T).Name} and is set aside, and reads as absent: {failure}");
        value = default!;
        return false;
    }

    /// <summary>Replaces the document. The value is serialized before this returns.</summary>
    /// <remarks>
    /// A later mutation of <paramref name="value"/> does not reach the store. Accepted after
    /// <c>Run.RequestExit</c>.
    /// </remarks>
    /// <exception cref="JsonException">The value cannot be serialized. The store is unchanged.</exception>
    public void Write<T>(SaveKey<T> key, T value)
    {
        ArgumentNullException.ThrowIfNull(key);

        // What the medium held before is no longer this document's, nor its backup.
        ref Entry entry = ref Put(key.Name, Serialize(key, value));
        entry.Unread = false;
        entry.Backup = null;
        _dirty.Add(key.Name);
    }

    /// <summary>Whether the document is present.</summary>
    /// <remarks>A document not read since boot counts as present until a read finds it unreadable.</remarks>
    public bool Exists(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return _documents.ContainsKey(key.Name);
    }

    /// <summary>Removes the document. Accepted after <c>Run.RequestExit</c>.</summary>
    /// <returns>Whether it was present.</returns>
    public bool Delete(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!_documents.Remove(key.Name))
        {
            return false;
        }

        _names.RemoveAt(_names.BinarySearch(key.Name, StringComparer.Ordinal));
        _dirty.Add(key.Name);
        return true;
    }

    /// <summary>
    /// When the host first and last persisted the document. Null while the document is absent or
    /// not yet persisted.
    /// </summary>
    /// <remarks>
    /// This is host state, restored at boot and set at each flush. A document written this step
    /// shows its stamp from the next step. Reading it into gameplay takes an input the determinism
    /// contract does not cover.
    /// </remarks>
    public SaveMetadata? Metadata(SaveKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return _documents.TryGetValue(key.Name, out Entry entry) ? entry.Metadata : null;
    }

    // Whether a document was written or deleted since the last flush.
    internal bool IsDirty => _dirty.Count > 0;

    // The host seam. A storage failure to restore propagates, because a run booted over saves it cannot
    // read would otherwise persist fresh documents over the player's.
    internal void Restore(ISaveStorage storage) => storage.Restore(Restore);

    // Persists every document written and removes every one deleted since the last flush, setting aside first a
    // document found unreadable, and stamps what landed with `now` from the host's clock. A storage failure logs one
    // warning and drops the name until it is written again. Nothing is thrown into the step loop.
    internal void Flush(ISaveStorage storage, DateTimeOffset now)
    {
        foreach (string name in _dirty)
        {
            // Every set-aside comes with a write or delete of its name, which waits until the set-aside lands. Until then
            // a write would rotate the document set aside over its backup.
            if (_setAside.Contains(name))
            {
                try
                {
                    storage.SetAside(name);
                    _setAside.Remove(name);
                }
                catch (Exception failure)
                {
                    Log.Warning($"save '{name}' could not be set aside, and waits for its next write: {failure.Message}");
                    continue;
                }
            }

            ref Entry entry = ref CollectionsMarshal.GetValueRefOrNullRef(_documents, name);

            try
            {
                if (Unsafe.IsNullRef(ref entry))
                {
                    storage.Delete(name);
                    continue;
                }

                SaveMetadata metadata = new(entry.Metadata?.CreatedAt ?? now, now);
                storage.Persist(name, entry.Document, metadata);
                entry.Metadata = metadata;
            }
            catch (Exception failure)
            {
                Log.Warning($"save '{name}' could not be persisted: {failure.Message}");
            }
        }

        _dirty.Clear();
    }

    private void Restore(RestoredSave save)
    {
        ref Entry entry = ref Put(save.Name, save.Document);
        entry.Metadata = save.Metadata;
        entry.Unread = true;
        entry.Backup = save.Backup;
    }

    // A document a hand or a newer build left as JSON this type cannot hold, null included, is a failure and not a throw.
    private static bool TryDeserialize<T>(string json, SaveKey<T> key, out T value, out string? failure)
    {
        try
        {
            value = JsonSerializer.Deserialize(json, key.TypeInfo)!;
            failure = value is null ? "the document is null" : null;
        }
        catch (JsonException exception)
        {
            value = default!;
            failure = exception.Message;
        }

        return failure is null;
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
