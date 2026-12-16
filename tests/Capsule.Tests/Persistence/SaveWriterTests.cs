using Capsule.Diagnostics;
using Capsule.Persistence;
using Capsule.Runtime.Persistence;
using Capsule.Scenes;

namespace Capsule.Tests.Persistence;

[Collection(LogSinkCollection.Name)]
public sealed class SaveWriterTests : IDisposable
{
    private static readonly SaveKey<int> Visits = new("visits", SaveTestJsonContext.Default.Int32, 0);

    // Long enough that no batch after the first starts on its own while a test runs.
    private static readonly TimeSpan Held = TimeSpan.FromHours(1);

    private readonly TempWorkspace _workspace = new(nameof(SaveWriterTests));
    private readonly CollectingLogSink _log = new();
    private readonly SaveStore _saves = new Run().Saves;

    public SaveWriterTests() => Log.UseSink(_log);

    public void Dispose()
    {
        Log.UseSink(null);
        _workspace.Dispose();
    }

    // Writes the medium has not taken yet wait for the interval and coalesce: only the latest lands.
    [Fact]
    public void WritesWithinTheInterval_Coalesce_AndOnlyTheLatestLands()
    {
        MemorySaveStorage storage = new();
        using SaveWriter writer = new(storage, Held);

        Submit(writer, 1);
        Assert.True(writer.Drain());

        Submit(writer, 2);
        Submit(writer, 3);
        Submit(writer, 4);
        Assert.Equal(["1"], storage.Persisted);

        Assert.True(writer.Drain());
        Assert.Equal(["1", "4"], storage.Persisted);
        Assert.Equal("4", storage.Documents["visits"]);
    }

    // Writing what a document already holds persists nothing. A restored document not yet read is the exception: the
    // write still replaces the backup the medium keeps beside it.
    [Fact]
    public void WritingWhatADocumentHolds_PersistsNothing_UnlessItWasRestoredAndNotYetRead()
    {
        MemorySaveStorage storage = new();
        storage.Documents["visits"] = "1";
        storage.Metadata["visits"] = new SaveMetadata(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        storage.Backups["visits"] = "0";
        _saves.Restore(storage);
        using SaveWriter writer = new(storage, TimeSpan.Zero);

        Submit(writer, 1);
        writer.Drain();
        Submit(writer, 1);
        writer.Drain();

        Assert.Equal(["1"], storage.Persisted);
    }

    // A document deleted and written again is a new document, whether both reach the writer in one batch or in two
    // it coalesces. The old one's backup goes with it and can never restore in the new one's place.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADocumentDeletedThenWrittenAgain_KeepsNoBackupOfTheOldOne(bool separateSubmits)
    {
        DirectorySaveStorage storage = new(_workspace.Root);
        using SaveWriter writer = new(storage, Held);

        Submit(writer, 1);
        writer.Drain();
        Submit(writer, 2);
        writer.Drain();
        Assert.True(File.Exists(Path.Combine(_workspace.Root, "visits.save.json.bak")));

        _saves.Delete(Visits);
        if (separateSubmits)
        {
            writer.Submit(_saves);
        }

        Submit(writer, 3);
        Assert.True(writer.Drain());

        Assert.False(File.Exists(Path.Combine(_workspace.Root, "visits.save.json.bak")));
        Assert.Empty(_log.Entries);
    }

    // A batch whose commit fails stays pending whole, with one warning, and lands with the next batch.
    [Fact]
    public void ABatchWhoseCommitFails_IsAppliedAgainWithTheNext()
    {
        MemorySaveStorage storage = new() { RefusesCommit = true };
        using SaveWriter writer = new(storage, Held);

        Submit(writer, 1);
        writer.Drain();
        writer.Drain();
        Assert.Empty(storage.Documents);
        Assert.Contains("unmounted", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);

        storage.RefusesCommit = false;
        Assert.True(writer.Drain());
        Assert.Equal("1", storage.Documents["visits"]);
    }

    // The end of a run waits for a hung medium only up to its timeout, and warns. The writer still finishes what the
    // end of the run handed it once the medium returns, and then stops.
    [Fact]
    public void AMediumHungAtTheEndOfTheRun_IsWaitedForOnlyUntilTheTimeout_AndStillTakesWhatWasPending()
    {
        using ManualResetEventSlim hung = new(false);
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim landed = new(false);
        MemorySaveStorage storage = new();
        storage.Persisting = () =>
        {
            entered.Set();
            hung.Wait();
        };
        storage.Committed = () =>
        {
            if (storage.Documents.GetValueOrDefault("visits") == "2")
            {
                landed.Set();
            }
        };
        SaveWriter writer = new(storage, Held, TimeSpan.FromMilliseconds(50));

        Submit(writer, 1);
        entered.Wait();
        Submit(writer, 2);
        writer.Dispose();

        Assert.Contains("still being written", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);
        hung.Set();
        Assert.True(landed.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(["1", "2"], storage.Persisted);
    }

    private void Submit(SaveWriter writer, int visits)
    {
        _saves.Write(Visits, visits);
        writer.Submit(_saves);
    }
}
