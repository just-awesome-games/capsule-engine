namespace Capsule.Persistence;

/// <summary>
/// The medium a run's save documents are kept on. The host calls it on its own thread between
/// steps, restoring once at boot and persisting, setting aside or removing after each step.
/// </summary>
/// <remarks>
/// The desktop medium is <c>Capsule.Runtime.Persistence.DirectorySaveStorage</c>, and a platform
/// that mounts a container replaces it through <c>EngineBuilder.WithSaveStorage</c>.
/// </remarks>
public interface ISaveStorage
{
    /// <summary>
    /// Hands every document held to <paramref name="restore"/> in any order. A document the medium
    /// cannot read in full is set aside and reported.
    /// </summary>
    void Restore(Action<RestoredSave> restore);

    /// <summary>
    /// Writes the document under <paramref name="name"/>, replacing what was there. The host logs a
    /// throw once and drops the write until the name is written again.
    /// </summary>
    void Persist(string name, string document, SaveMetadata metadata);

    /// <summary>
    /// Keeps the persisted document out of every later write, because it no longer reads as its key's type. Does
    /// nothing when absent.
    /// </summary>
    /// <remarks>
    /// The host calls it before the step's writes and deletes. Those then persist the backup read in the document's place,
    /// or delete the name when no backup read. A medium that keeps nothing aside removes the document.
    /// </remarks>
    void SetAside(string name);

    /// <summary>Removes the document and whatever the medium keeps beside it. Does nothing when absent.</summary>
    void Delete(string name);
}
