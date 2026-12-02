using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Persistence;
using Capsule.Runtime;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Persistence;

[Collection(LogSinkCollection.Name)]
public sealed class SavePersistenceTests : IDisposable
{
    private static readonly SaveKey<int> Visits = new("visits", SaveTestJsonContext.Default.Int32, 0);

    private static readonly SaveKey<ButtonHolder> JumpBinding =
        new("jump-binding", SaveTestJsonContext.Default.ButtonHolder, new ButtonHolder());

    private static readonly SaveKey<Settings> Preferences = new("settings", SaveTestJsonContext.Default.Settings, new Settings());

    private static readonly InputAction Jump = new("jump");

    private readonly TempWorkspace _workspace = new(nameof(SavePersistenceTests));
    private readonly CollectingLogSink _log = new();

    public SavePersistenceTests() => Log.UseSink(_log);

    public void Dispose()
    {
        Log.UseSink(null);
        _workspace.Dispose();
    }

    // The whole desktop path end to end: a headless run given a directory writes the file, including
    // the last write in the step that ends the run. The next run reads it before its first scene
    // starts. The file is LF whatever the game's context declares.
    [Fact]
    public void AHeadlessRunWithASaveDirectory_WritesTheFileASecondRunReads()
    {
        string saves = Path.Combine(_workspace.Root, "saves");
        List<int> seen = [];

        for (int run = 0; run < 2; run++)
        {
            HeadlessRunResult result = CapsuleEngine.Configure(
                    "Save Game",
                    new SceneRegistry(
                        new EntityRegistry([]),
                        [SceneRegistration.Plain(typeof(Counting), _ => new Counting(seen.Add))]))
                .WithFixedStep(10)
                .WithSaveDirectory(saves)
                .WithoutCrashLog()
                .WithLogSink(_log)
                .RunHeadless<Counting>(new InputScript().Wait(1).Build());

            Assert.Equal(1, result.Steps);
        }

        // Each run reads at start, then writes at start and once per step: two ahead by its end.
        Assert.Equal([0, 2], seen);
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(saves, "visits.save.json")));
        Assert.Empty(_log.Entries);
    }

    // The game object binds from a document a storage already holds, and the run's first step already
    // reads the binding it made: the game object starts after saves are restored and before that step.
    [Fact]
    public void AHeadlessRunWithAStorageHoldingADocument_TheGameObjectBindsFromIt_AndTheFirstStepReadsTheAction()
    {
        MemorySaveStorage storage = new();
        storage.Documents["jump-binding"] = "{\"Button\":\"Key.F\"}";
        storage.Metadata["jump-binding"] = new SaveMetadata(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        bool pressedOnFirstStep = false;

        HeadlessRunResult result = CapsuleEngine.Configure(
                "Save Game",
                new SceneRegistry(
                    new EntityRegistry([]),
                    [SceneRegistration.Plain(typeof(Jumping), _ => new Jumping(pressed => pressedOnFirstStep = pressed))]))
            .WithFixedStep(10)
            .WithSaveStorage(storage)
            .WithGame(CallbackGame.Starting(run => run.Input.Bind(Jump, run.Saves.Read(JumpBinding).Button)))
            .WithoutCrashLog()
            .WithLogSink(_log)
            .RunHeadless<Jumping>(new InputScript().Tap(Key.F).Build());

        Assert.Equal(1, result.Steps);
        Assert.True(pressedOnFirstStep);
    }

    // The stamp is host state: unstamped through the step that wrote it, stamped once the flush
    // after that step persisted it, with the creation time carried forward by later flushes.
    [Fact]
    public void MetadataWrittenThisStep_IsVisibleNextStepAndCarriesItsCreationForward()
    {
        MemorySaveStorage storage = new();
        List<SaveMetadata?> metadata = [];

        using SceneHost host = new(ToScene<Counting>(), (in SceneTransition _) => new Counting(null, metadata.Add), new Run(), storage);

        host.Step(SceneFixtures.Step(0));
        host.FlushSaves();
        SaveMetadata? first = host.Run.Saves.Metadata(Visits);

        host.Step(SceneFixtures.Step(1));
        host.FlushSaves();
        SaveMetadata? second = host.Run.Saves.Metadata(Visits);

        Assert.Equal([null, first], metadata);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.Value.CreatedAt, second.Value.CreatedAt);
        Assert.True(second.Value.UpdatedAt >= first.Value.UpdatedAt);
        Assert.Equal(second, storage.Metadata["visits"]);
    }

    // A document edited into JSON its type cannot hold, null included, is set aside at its first read with a warning. Its
    // backup reads and is persisted in its place, and with no backup that reads the document is absent.
    [Theory]
    [InlineData("{\"Volume\":\"loud\"}", "{\"Volume\":4}", 4)]
    [InlineData("null", "{\"Volume\":4}", 4)]
    [InlineData("{\"Volume\":\"loud\"}", null, null)]
    [InlineData("{\"Volume\":\"loud\"}", "null", null)]
    public void ADocumentItsTypeCannotRead_IsSetAside_AndItsBackupReadInItsPlace(string document, string? backup, int? volume)
    {
        MemorySaveStorage storage = new();
        storage.Documents["settings"] = document;
        storage.Metadata["settings"] = new SaveMetadata(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        if (backup is not null)
        {
            storage.Backups["settings"] = backup;
        }

        using SceneHost host = new(ToScene<Counting>(), (in SceneTransition _) => new Counting(null), new Run(), storage);
        SaveStore saves = host.Run.Saves;
        Assert.True(saves.Exists(Preferences));

        Assert.Equal(volume ?? new Settings().Volume, saves.Read(Preferences).Volume);
        Assert.Equal(volume ?? new Settings().Volume, saves.Read(Preferences).Volume);
        host.FlushSaves();

        Assert.Equal(volume is not null, saves.Exists(Preferences));
        Assert.Equal(["settings"], storage.SetAside);
        Assert.Equal(volume is null ? null : backup, storage.Documents.GetValueOrDefault("settings"));
        Assert.Contains(volume is null ? "absent" : "backup", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);
    }

    // A document the medium could not set aside stays as it is, beside the backup a write of the name would replace. Each
    // later write of the name tries the set-aside again first, and persists once it lands.
    [Fact]
    public void ADocumentTheMediumCannotSetAside_IsNotPersistedOverUntilItIs()
    {
        MemorySaveStorage storage = new() { RefusesSetAside = true };
        storage.Documents["settings"] = "{\"Volume\":\"loud\"}";
        storage.Metadata["settings"] = new SaveMetadata(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        storage.Backups["settings"] = "{\"Volume\":4}";

        using SceneHost host = new(ToScene<Counting>(), (in SceneTransition _) => new Counting(null), new Run(), storage);
        Assert.Equal(4, host.Run.Saves.Read(Preferences).Volume);
        host.FlushSaves();

        Assert.Equal("{\"Volume\":\"loud\"}", storage.Documents["settings"]);
        Assert.Contains(_log.Entries, static entry => entry.Message.Contains("could not be set aside", StringComparison.Ordinal));

        host.Run.Saves.Write(Preferences, new Settings { Volume = 5 });
        host.FlushSaves();
        Assert.Equal("{\"Volume\":\"loud\"}", storage.Documents["settings"]);

        storage.RefusesSetAside = false;
        host.Run.Saves.Write(Preferences, new Settings { Volume = 6 });
        host.FlushSaves();
        Assert.Equal(["settings"], storage.SetAside);
        Assert.Contains("6", storage.Documents["settings"], StringComparison.Ordinal);
    }

    // A medium that fails is a warning, never an exception into the step loop. The write is dropped
    // and the next write of the name is the retry.
    [Fact]
    public void AStorageThatThrows_LogsAWarningAndTheRunContinues()
    {
        ThrowingSaveStorage storage = new();
        using SceneHost host = new(ToScene<SceneFixtures.Idle>(), (in SceneTransition _) => new SceneFixtures.Idle(), new Run(), storage);

        host.Run.Saves.Write(Visits, 1);
        host.FlushSaves();
        host.Step(SceneFixtures.Step(0));
        host.FlushSaves();

        LogEntry warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("visits", warning.Message, StringComparison.Ordinal);
        Assert.Contains("disk full", warning.Message, StringComparison.Ordinal);
        Assert.Null(host.Run.Saves.Metadata(Visits));
        Assert.Equal(1, storage.Attempts);
    }

    // A window closed from outside the run tears the host down with no step after it: what the
    // scene's stop wrote lands through the flush at disposal.
    [Fact]
    public void ADocumentWrittenInOnStop_IsPersistedByDispose()
    {
        MemorySaveStorage storage = new();
        SceneHost host = new(ToScene<SavingOnStop>(), (in SceneTransition _) => new SavingOnStop(), new Run(), storage);

        host.Step(SceneFixtures.Step(0));
        host.FlushSaves();
        Assert.Empty(storage.Documents);

        host.Dispose();

        Assert.Equal("7", storage.Documents["visits"]);
    }

    // The document an older build wrote carries no Volume. It reads as the property's initializer,
    // which is what lets a game add a setting without breaking the saves already on disk.
    [Fact]
    public void AFieldAnOlderDocumentDoesNotCarry_ReadsAsItsInitializer()
    {
        MemorySaveStorage storage = new();
        storage.Documents["settings"] = "{\"Name\": \"old\"}";
        storage.Metadata["settings"] = new SaveMetadata(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        using SimulationHost host = new(new Scene());
        host.Run.Saves.Restore(storage);

        Settings settings = host.Run.Saves.Read(new SaveKey<Settings>("settings", SaveTestJsonContext.Default.Settings));

        Assert.Equal("old", settings.Name);
        Assert.Equal(7, settings.Volume);
    }

    private static SceneTransition ToScene<TScene>()
        where TScene : Scene
        => SceneTransition.ToScene(typeof(TScene), null);

    // Reads the counter at start and writes one more at start and each step, reporting what it
    // read on the way in and the stamp it sees while writing.
    private sealed class Counting(Action<int>? read, Action<SaveMetadata?>? metadataSeen = null) : Scene
    {
        protected override void OnStart()
        {
            int visits = Run.Saves.Read(Visits);
            read?.Invoke(visits);
            Run.Saves.Write(Visits, visits + 1);
        }

        protected override void OnStep(in StepContext context)
        {
            Run.Saves.Write(Visits, Run.Saves.Read(Visits) + 1);
            metadataSeen?.Invoke(Run.Saves.Metadata(Visits));
        }
    }

    // The game object's bind is already live for this scene's first step, not just its second.
    private sealed class Jumping(Action<bool> pressed) : Scene
    {
        protected override void OnStep(in StepContext context) => pressed(context.Input.WasPressed(Jump));
    }

    private sealed class SavingOnStop : Scene
    {
        protected override void OnStop() => Run.Saves.Write(Visits, 7);
    }

    private sealed class MemorySaveStorage : ISaveStorage
    {
        internal Dictionary<string, string> Documents { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, SaveMetadata> Metadata { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, string> Backups { get; } = new(StringComparer.Ordinal);

        internal List<string> SetAside { get; } = [];

        internal bool RefusesSetAside { get; set; }

        public void Restore(Action<RestoredSave> restore)
        {
            foreach ((string name, string document) in Documents)
            {
                restore(new RestoredSave(name, document, Metadata[name], Backups.GetValueOrDefault(name)));
            }
        }

        public void Persist(string name, string document, SaveMetadata metadata)
        {
            Documents[name] = document;
            Metadata[name] = metadata;
        }

        void ISaveStorage.SetAside(string name)
        {
            if (RefusesSetAside)
            {
                throw new IOException("in use");
            }

            SetAside.Add(name);
            Delete(name);
        }

        public void Delete(string name)
        {
            Documents.Remove(name);
            Metadata.Remove(name);
        }
    }

    private sealed class ThrowingSaveStorage : ISaveStorage
    {
        internal int Attempts { get; private set; }

        public void Restore(Action<RestoredSave> restore)
        {
        }

        public void SetAside(string name)
        {
        }

        public void Persist(string name, string document, SaveMetadata metadata)
        {
            Attempts++;

            throw new IOException("disk full");
        }

        public void Delete(string name)
        {
        }
    }
}
