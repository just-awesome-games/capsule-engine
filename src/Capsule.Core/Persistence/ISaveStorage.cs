namespace Capsule.Persistence;

/// <summary>
/// The medium a run's save documents are kept on. The host restores from it once at boot on the main thread, and
/// from then on calls it from one writer thread, never two calls at once, in batches that each end with
/// <see cref="Commit"/>.
/// </summary>
/// <remarks>
/// The desktop medium is <c>Capsule.Runtime.Persistence.DirectorySaveStorage</c>, and a platform
/// that mounts a container replaces it through <c>EngineBuilder.WithSaveStorage</c>. A throw from any
/// call after boot is logged once on the main thread, and the change it failed is retried with the next batch. When the
/// run ends, the host retries at once until every change lands or a few seconds pass.
/// </remarks>
public interface ISaveStorage
{
    /// <summary>
    /// Hands every document held to <paramref name="restore"/> in any order. A document the medium
    /// cannot read in full is set aside and reported.
    /// </summary>
    void Restore(Action<RestoredSave> restore);

    /// <summary>Writes the document under <paramref name="name"/>, replacing what was there.</summary>
    void Persist(string name, string document, SaveMetadata metadata);

    /// <summary>
    /// Keeps the persisted document out of every later write, because it no longer reads as its key's type. Does
    /// nothing when absent.
    /// </summary>
    /// <remarks>
    /// The host calls it before the name's write or delete in the same batch. That write then persists the backup read
    /// in the document's place, or the delete removes the name when no backup read. A medium that keeps nothing aside
    /// removes the document.
    /// </remarks>
    void SetAside(string name);

    /// <summary>Removes the document and whatever the medium keeps beside it. Does nothing when absent.</summary>
    void Delete(string name);

    /// <summary>
    /// Makes the batch's writes, set-asides and deletes durable together. A medium that writes each change through
    /// does nothing here.
    /// </summary>
    /// <remarks>
    /// A return means the whole batch is durable. A throw leaves the medium as if the batch was never applied, and the
    /// host applies it again with the next one. A medium that cannot undo what it made visible before failing does not
    /// throw.
    /// </remarks>
    void Commit();
}
