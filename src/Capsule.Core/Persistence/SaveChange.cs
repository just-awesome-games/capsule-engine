namespace Capsule.Persistence;

// One document's change as the host hands it to the medium: its JSON, or null for a delete. SetAside keeps the
// medium's copy out of reach first, because it no longer reads as its key's type. Fresh means the document was
// deleted since the medium last held it, and nothing the medium kept beside the old one carries over.
internal readonly record struct SaveChange(string? Document, SaveMetadata Metadata = default, bool SetAside = false, bool Fresh = false)
{
    // Puts a newer change of a name over the one pending still owes, keeping a set-aside the older owes. A write after a
    // delete starts a new document.
    internal static void Merge(Dictionary<string, SaveChange> pending, string name, SaveChange newer) =>
        pending[name] = pending.TryGetValue(name, out SaveChange older)
            ? newer with
            {
                SetAside = newer.SetAside || older.SetAside,
                Fresh = newer.Fresh || older.Fresh || older.Document is null,
            }
            : newer;
}
