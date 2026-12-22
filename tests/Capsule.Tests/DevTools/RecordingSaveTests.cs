using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Runtime;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Scenes;
using static Capsule.Tests.DevTools.RecordingFixtures;

namespace Capsule.Tests.DevTools;

// Which runs are saved, where, and what an automatic save keeps. A run logs to the process-wide sink.
[Collection(LogSinkCollection.Name)]
public sealed class RecordingSaveTests
{
    private static readonly DateTime Oldest = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // The run's host is never built, and the recording holds its boot state under the opening's name.
    [Fact]
    public void ARunWhoseOpeningSceneFailsToStart_StillSavesItsBootIntoRecent()
    {
        using TempWorkspace workspace = new("recordings");
        EngineBuilder builder = Builder(() => new Reading { ThrowsOnStart = true })
            .WithSaveStorage(new RecordedSaveStorage([]))
            .WithCommandLine(["--recordings", workspace.Root]);

        Assert.Throws<InvalidOperationException>(
            () => builder.RunRecorded(SceneTransition.ToScene(typeof(Reading), null), replayed: null, static (_, _, _, _) => { }));

        string saved = Assert.Single(Directory.GetFiles(Path.Combine(workspace.Root, "Recent")));
        Assert.StartsWith("Reading ", Path.GetFileName(saved), StringComparison.Ordinal);
        Recording recording = Recording.Load(saved);
        Assert.Equal(0, recording.End.FinalTick);
        Assert.Null(recording.End.Checksum);
    }

    // A recording holds a payload's class alone. A run whose payload a replay could not build again says why it
    // is not recorded.
    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    [InlineData(1, false, true)]
    public void ARunOpenedWithAPayload_IsRecordedOnlyWhenAReplayBuildsAnEqualOne(int number, bool recorded, bool throws = false)
    {
        using TempWorkspace workspace = new("recordings");
        CollectingLogSink sink = new();
        EngineBuilder builder = QuietEngine.Configure(
                [SceneRegistration.Plain(typeof(Reading), static _ => new Reading())],
                payloads: new([new(nameof(Level), () => throws ? throw new InvalidOperationException("no level") : new Level())]))
            .WithLogSink(sink)
            .WithSaveStorage(new RecordedSaveStorage([]))
            .WithCommandLine(["--recordings", workspace.Root]);

        builder.RunRecorded(SceneTransition.ToScene(typeof(Reading), new Level { Number = number }), replayed: null, static (_, _, _, _) => { });

        Assert.Equal(recorded, Directory.Exists(Path.Combine(workspace.Root, "Recent")));
        Assert.Equal(!recorded, sink.Entries.Any(static entry => entry.Message.StartsWith("this run is not recorded: it opens Reading with a Level payload", StringComparison.Ordinal)));
    }

    // W writes the run so far beside Recent, never into it, and the status line says where.
    [Fact]
    public void SaveRecording_WritesTheRunSoFarAndSaysWhere()
    {
        using TempWorkspace workspace = new("recordings");
        using OverlayRig rig = new(recordings: workspace.Root);
        rig.Frame();
        rig.Frame();
        rig.Open();

        rig.Press(Key.W);

        string saved = Assert.Single(Directory.GetFiles(workspace.Root));
        Assert.Equal($"Saved 2 ticks to {saved}", rig.Overlay.Scene.Status);
        Assert.Equal(2, Recording.Load(saved).End.FinalTick);
    }

    // An automatic save keeps Recent to the newest twenty by write time and leaves the developer's own
    // saves beside it alone.
    [Fact]
    public void AnAutomaticSave_PrunesRecentToTheNewestTwentyAndLeavesRecordingsAlone()
    {
        using TempWorkspace workspace = new("recordings");
        using RecordedRun run = new(Builder());
        run.Step(DeviceSnapshot.Empty);
        string mine = workspace.PathTo("Mine.recording");
        File.WriteAllBytes(mine, []);
        File.SetLastWriteTimeUtc(mine, Oldest);
        FillRecent(workspace, 25);

        string? saved = RecordingFiles.SaveRecent(run.Recorder, workspace.Root, "Reading", crashed: false);

        string[] kept = [.. Directory.GetFiles(Path.Combine(workspace.Root, "Recent")).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
        Assert.Equal(20, kept.Length);
        Assert.Contains(Path.GetFileName(saved), kept);
        Assert.DoesNotContain("Old 05.recording", kept);
        Assert.Contains("Old 06.recording", kept);
        Assert.True(File.Exists(mine));
    }

    // Windows deletes no file another handle holds. Elsewhere the prune succeeds.
    [Fact]
    public void AnAutomaticSaveWhosePruneFails_StillReportsTheFileItWrote()
    {
        using TempWorkspace workspace = new("recordings");
        using RecordedRun run = new(Builder());
        run.Step(DeviceSnapshot.Empty);
        FillRecent(workspace, RecordingFiles.RecentKept);
        using FileStream held = File.OpenRead(workspace.PathTo("Recent/Old 00.recording"));

        string? saved = RecordingFiles.SaveRecent(run.Recorder, workspace.Root, "Reading", crashed: true);

        Assert.Equal(saved, Assert.Single(Directory.GetFiles(Path.Combine(workspace.Root, "Recent"), "Reading*")));
    }

    // Count recordings in Recent, numbered from the oldest and written a minute apart.
    private static void FillRecent(TempWorkspace workspace, int count)
    {
        for (int index = 0; index < count; index++)
        {
            string old = workspace.PathTo($"Recent/Old {index:00}.recording");
            File.WriteAllBytes(old, []);
            File.SetLastWriteTimeUtc(old, Oldest.AddMinutes(index));
        }
    }

    private sealed record Level : IScenePayload
    {
        public int Number { get; init; } = 1;
    }
}
