using Capsule.Persistence;

namespace Capsule.Tests.Persistence;

// A medium in memory that can be told to refuse a set-aside, a persist or a commit. It records what it was asked,
// and a write lands in Documents only once the batch commits.
internal sealed class MemorySaveStorage : ISaveStorage
{
    private readonly List<(string Name, string? Document, SaveMetadata Metadata)> _uncommitted = [];

    internal Dictionary<string, string> Documents { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, SaveMetadata> Metadata { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, string> Backups { get; } = new(StringComparer.Ordinal);

    internal List<string> SetAside { get; } = [];

    // Every document persisted, in order, committed or not.
    internal List<string> Persisted { get; } = [];

    internal bool RefusesSetAside { get; set; }

    internal bool RefusesPersist { get; set; }

    internal bool RefusesCommit { get; set; }

    // Called at the start of each persist, on the writer's thread. A test blocks the medium here.
    internal Action? Persisting { get; set; }

    // Called after each commit lands, on the writer's thread.
    internal Action? Committed { get; set; }

    public void Restore(Action<RestoredSave> restore)
    {
        foreach ((string name, string document) in Documents)
        {
            restore(new RestoredSave(name, document, Metadata[name], Backups.GetValueOrDefault(name)));
        }
    }

    public void Persist(string name, string document, SaveMetadata metadata)
    {
        Persisting?.Invoke();
        Persisted.Add(document);
        if (RefusesPersist)
        {
            throw new IOException("disk full");
        }

        _uncommitted.Add((name, document, metadata));
    }

    void ISaveStorage.SetAside(string name)
    {
        if (RefusesSetAside)
        {
            throw new IOException("in use");
        }

        SetAside.Add(name);
        _uncommitted.Add((name, null, default));
    }

    public void Delete(string name)
    {
        _uncommitted.Add((name, null, default));
    }

    public void Commit()
    {
        if (RefusesCommit)
        {
            _uncommitted.Clear();
            throw new IOException("unmounted");
        }

        foreach ((string name, string? document, SaveMetadata metadata) in _uncommitted)
        {
            if (document is null)
            {
                Documents.Remove(name);
                Metadata.Remove(name);
                Backups.Remove(name);
            }
            else
            {
                if (Documents.TryGetValue(name, out string? previous))
                {
                    Backups[name] = previous;
                }

                Documents[name] = document;
                Metadata[name] = metadata;
            }
        }

        _uncommitted.Clear();
        Committed?.Invoke();
    }
}
