namespace Capsule.Persistence;

// One document's change as the host hands it to the medium: its JSON, or null for a delete. SetAside keeps the
// medium's copy out of reach first, because it no longer reads as its key's type. Fresh means the document was
// deleted since the medium last held it, and nothing the medium kept beside the old one carries over.
internal readonly record struct SaveChange(string? Document, SaveMetadata Metadata, bool SetAside, bool Fresh);
