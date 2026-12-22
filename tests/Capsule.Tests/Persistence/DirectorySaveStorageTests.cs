using System.Text;
using Capsule.Diagnostics;
using Capsule.Persistence;
using Capsule.Runtime.Persistence;

namespace Capsule.Tests.Persistence;

[Collection(LogSinkCollection.Name)]
public sealed class DirectorySaveStorageTests : IDisposable
{
    private const string Document = "{\n  \"Volume\": 5,\n  \"Name\": \"a\"\n}";

    private static readonly SaveMetadata Metadata = new(
        new DateTimeOffset(2026, 9, 17, 10, 0, 0, TimeSpan.FromHours(1)),
        new DateTimeOffset(2026, 9, 18, 11, 30, 0, TimeSpan.FromHours(-7)));

    private readonly TempWorkspace _workspace = new(nameof(DirectorySaveStorageTests));
    private readonly CollectingLogSink _log = new();

    public DirectorySaveStorageTests() => Log.UseSink(_log);

    public void Dispose()
    {
        Log.UseSink(null);
        _workspace.Dispose();
    }

    private string Saves => Path.Combine(_workspace.Root, "saves");

    private string Primary => Path.Combine(Saves, "settings.save.json");

    // The file is one a person reads and hand-edits: no byte-order mark, LF alone, and the envelope's
    // two halves. What comes back is the document text and metadata exactly as persisted.
    [Fact]
    public void PersistThenRestore_RoundTripsTheDocumentAndTheMetadata_ThroughAnExactFile()
    {
        new DirectorySaveStorage(Saves).Persist("settings", Document, Metadata);

        Assert.Equal(
            """
            {
              "metadata": {
                "createdAt": "2026-09-17T10:00:00+01:00",
                "updatedAt": "2026-09-18T11:30:00-07:00"
              },
              "document": {
                "Volume": 5,
                "Name": "a"
              }
            }

            """.ReplaceLineEndings("\n"),
            Encoding.UTF8.GetString(File.ReadAllBytes(Primary)));
        File.Copy(Primary, Path.Combine(Saves, "other.SAVE.JSON"));

        Assert.Equal(new RestoredSave("settings", Document, Metadata), Assert.Single(Restore()).Value);
        Assert.Empty(_log.Entries);
    }

    // The envelope adds a level to the deepest document the write takes.
    [Fact]
    public void TheDeepestDocumentTheWriteTakes_ReadsBack()
    {
        string document = new string('[', 64) + new string(']', 64);
        new DirectorySaveStorage(Saves).Persist("settings", document, Metadata);

        Assert.Equal(document, Assert.Single(Restore()).Value.Document);
    }

    // A second persist keeps the previous file as the backup. A corrupt primary is set aside over
    // an earlier set-aside and the backup restored in its place with a warning. Nothing but a
    // `.json` is ever a document. A byte that is not UTF-8 inside a string is corruption the parser itself passes.
    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"metadata\": {}, \"document\": \"\u00E9\" }")]
    public void ACorruptPrimary_IsSetAsideAndTheBackupRestoredInItsPlace(string contents)
    {
        DirectorySaveStorage storage = new(Saves);
        storage.Persist("settings", "1", Metadata);
        storage.Persist("settings", "2", Metadata);
        File.WriteAllText(Primary + ".corrupt", "earlier");
        File.WriteAllText(Primary + ".tmp", "staged");
        File.Copy(Primary, Path.Combine(Saves, "notes.txt"));
        File.Copy(Primary, Path.Combine(Saves, "plain.json"));
        File.WriteAllText(Primary, contents, Encoding.Latin1);

        Assert.Equal("1", Assert.Single(Restore()).Value.Document);

        Assert.Equal(contents, File.ReadAllText(Primary + ".corrupt", Encoding.Latin1));
        Assert.Contains("\"document\": 1", File.ReadAllText(Primary), StringComparison.Ordinal);
        LogEntry warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("backup", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"document\": 1 }")]
    [InlineData("{ \"metadata\": 3, \"document\": 1 }")]
    public void ACorruptPrimaryWithNoBackup_IsAbsentWithAWarning(string contents)
    {
        Directory.CreateDirectory(Saves);
        File.WriteAllText(Primary, contents);

        Assert.Empty(Restore());
        Assert.False(File.Exists(Primary));
        Assert.Equal(contents, File.ReadAllText(Primary + ".corrupt"));
        Assert.Contains("absent", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);
    }

    // The previous write restores as the backup. Setting a document aside moves the primary over an earlier set-aside and
    // leaves the backup, which the next persist of the name writes past.
    [Fact]
    public void APrimary_RestoresWithItsBackup_AndSetAsideMovesOnlyThePrimary()
    {
        DirectorySaveStorage storage = new(Saves);
        storage.Persist("settings", "1", Metadata);
        storage.Persist("settings", "2", Metadata);
        File.WriteAllText(Primary + ".corrupt", "earlier");

        Assert.Equal(new RestoredSave("settings", "2", Metadata, Backup: "1"), Assert.Single(Restore()).Value);

        storage.SetAside("settings");
        storage.SetAside("absent");

        Assert.Contains("\"document\": 2", File.ReadAllText(Primary + ".corrupt"), StringComparison.Ordinal);
        Assert.Equal([Primary + ".bak", Primary + ".corrupt"], Directory.GetFiles(Saves).Order(StringComparer.Ordinal));
        Assert.Empty(_log.Entries);
    }

    // A backup alone is a set-aside whose promoted backup never landed: it restores in the primary's place.
    [Fact]
    public void ABackupWithNoPrimary_IsRestoredInItsPlace()
    {
        DirectorySaveStorage storage = new(Saves);
        storage.Persist("settings", "1", Metadata);
        storage.Persist("settings", "2", Metadata);
        storage.SetAside("settings");

        Assert.Equal(new RestoredSave("settings", "1", Metadata), Assert.Single(Restore()).Value);
        Assert.Contains("\"document\": 1", File.ReadAllText(Primary), StringComparison.Ordinal);
        Assert.Contains("backup", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);
    }

    // A delete before the first write, as a document deleted and written again on a first run asks for, finds no
    // directory and does nothing.
    [Fact]
    public void Delete_RemovesThePrimaryBackupAndStagedWrite_AndLeavesTheSetAside()
    {
        DirectorySaveStorage storage = new(Saves);
        storage.Delete("settings");

        storage.Persist("settings", "1", Metadata);
        storage.Persist("settings", "2", Metadata);
        File.WriteAllText(Primary + ".corrupt", "old");
        File.WriteAllText(Primary + ".tmp", "staged");

        storage.Delete("settings");

        Assert.Equal([Primary + ".corrupt"], Directory.GetFiles(Saves));
    }

    // The file invites hand-editing, and an editor may write a byte-order mark: that is a document,
    // not corruption.
    [Fact]
    public void APrimaryWrittenWithAByteOrderMark_RestoresAsTheDocument()
    {
        new DirectorySaveStorage(Saves).Persist("settings", Document, Metadata);
        File.WriteAllBytes(Primary, [.. Encoding.UTF8.Preamble, .. File.ReadAllBytes(Primary)]);

        Assert.Equal(Document, Assert.Single(Restore()).Value.Document);
        Assert.Empty(_log.Entries);
    }

    private Dictionary<string, RestoredSave> Restore()
    {
        Dictionary<string, RestoredSave> restored = new(StringComparer.Ordinal);
        new DirectorySaveStorage(Saves).Restore(save => restored[save.Name] = save);

        return restored;
    }
}
