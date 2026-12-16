using Capsule.Persistence;

namespace Capsule.Runtime.DevTools.Recordings;

// The run's medium with every document it restores copied into restored, for the recording's boot state.
internal sealed class TeeSaveStorage(ISaveStorage inner, List<RestoredSave> restored) : ISaveStorage
{
    public void Restore(Action<RestoredSave> restore) =>
        inner.Restore(save =>
        {
            restored.Add(save);
            restore(save);
        });

    public void Persist(string name, string document, SaveMetadata metadata) => inner.Persist(name, document, metadata);

    public void SetAside(string name) => inner.SetAside(name);

    public void Delete(string name) => inner.Delete(name);

    public void Commit() => inner.Commit();
}

// A replay's medium: the recording's restored documents, with nothing persisted anywhere.
internal sealed class RecordedSaveStorage(IReadOnlyList<RestoredSave> saves) : ISaveStorage
{
    public void Restore(Action<RestoredSave> restore)
    {
        foreach (RestoredSave save in saves)
        {
            restore(save);
        }
    }

    public void Persist(string name, string document, SaveMetadata metadata)
    {
    }

    public void SetAside(string name)
    {
    }

    public void Delete(string name)
    {
    }

    public void Commit()
    {
    }
}
