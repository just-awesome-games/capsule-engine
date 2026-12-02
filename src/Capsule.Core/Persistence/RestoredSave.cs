namespace Capsule.Persistence;

/// <summary>One document a medium holds, as it hands it to the run at boot.</summary>
/// <param name="Name">The document's name.</param>
/// <param name="Document">The game's JSON as persisted.</param>
/// <param name="Metadata">When the document was first and last persisted.</param>
/// <param name="Backup">
/// The medium's previous write of the document, or null when it keeps none. The run reads it in the document's place
/// if the document no longer reads as its key's type.
/// </param>
public readonly record struct RestoredSave(string Name, string Document, SaveMetadata Metadata, string? Backup = null);
