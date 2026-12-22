using Capsule.Input;
using Capsule.Persistence;
using Capsule.Runtime;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using Capsule.Tests.Persistence;
using static System.FormattableString;

namespace Capsule.Tests.Runtime;

// The game scene stops once, after the last step and the last scene's stop, however a run ends, a crash
// included. What it writes is persisted before the run returns.
[Collection(LogSinkCollection.Name)]
public sealed class RunEndTests
{
    private const int Hertz = 10;

    private static readonly SaveKey<int> Length = new("length", SaveTestJsonContext.Default.Int32, -1);

    // The exit the step of tick 1 requests ends the run at two steps. With no exit the script runs out at three.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHeadlessRunThatExitsOrRunsOutOfInput_EndsOnceAfterItsSceneStops_AndPersistsWhatItsEndWrote(bool exits)
    {
        using TempWorkspace workspace = new(nameof(RunEndTests));
        List<string> events = [];

        HeadlessRunResult result = Builder(events, () => new Ending(events, exitAt: exits ? 1 : null))
            .WithSaveDirectory(workspace.Root)
            .RunHeadless<Ending>(new InputScript().Wait(3).Build());

        Assert.Equal(exits ? 2 : 3, result.Steps);
        Assert.Equal(["stop", Ended(result.Steps)], events);
        Assert.Equal(result.Steps, SavedLength(workspace.Root));
    }

    // A first scene that fails to start ends the run before its first step, as a crash in a step does.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARunWhoseFirstSceneOrStepThrows_StillStopsTheGameSceneLast_AndPersistsWhatItsStopWrote(bool inStart)
    {
        using TempWorkspace workspace = new(nameof(RunEndTests));
        List<string> events = [];

        Assert.Throws<InvalidOperationException>(
            () => Builder(events, () => new Ending(events, throws: inStart ? Failing.Start : Failing.Step))
                .WithSaveDirectory(workspace.Root)
                .RunHeadless<Ending>(new InputScript().Wait(3).Build()));

        Assert.Equal(["stop", Ended(0)], events);
        Assert.Equal(0, SavedLength(workspace.Root));
    }

    // The step's failure is what ended the run, and the stop's joins it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARunWhoseStepAndStopBothThrow_ReportsTheStepsFailureFirst(bool headless)
    {
        EngineBuilder builder = Registered(() => new Ending([], throws: Failing.StepAndStop)).WithSaveStorage(new RecordedSaveStorage([])).WithoutRecording();

        AggregateException failure = Assert.Throws<AggregateException>(() =>
        {
            if (headless)
            {
                builder.RunHeadless<Ending>(new InputScript().Wait(3).Build());
            }
            else
            {
                builder.RunRecorded(SceneTransition.ToScene(typeof(Ending), null), replayed: null, (host, recorder, _, _) => StepThree(builder, host, recorder));
            }
        });

        Assert.Equal(
            ["Ending was told to fail its step.", "Ending was told to fail its stop."],
            failure.InnerExceptions.Select(static inner => inner.Message));
    }

    // A game scene whose stop writes and then throws, in a run whose first scene failed, still has what it wrote persisted.
    [Fact]
    public void AGameSceneStopThatThrowsAfterAFailedStart_StillPersistsWhatItWrote()
    {
        using TempWorkspace workspace = new(nameof(RunEndTests));
        List<string> events = [];

        Assert.ThrowsAny<Exception>(
            () => Registered(() => new Ending(events, throws: Failing.Start))
                .WithGame(_ => new Timing(events, throwsOnStop: true))
                .WithSaveDirectory(workspace.Root)
                .RunHeadless<Ending>(new InputScript().Wait(3).Build()));

        Assert.Equal(0, SavedLength(workspace.Root));
    }

    // A windowed run whose window closes, with no exit requested. Its recording is saved before the game
    // scene's stop draws from the run's random source, and the replay of it does not diverge. The replay
    // ends the same way.
    [Fact]
    public void ARecordedRunWhoseWindowCloses_EndsAfterSavingItsRecording_AndItsReplayEndsTheSameWay()
    {
        using TempWorkspace workspace = new("recordings");
        List<string> events = [];
        EngineBuilder builder = Builder(events, () => new Ending(events))
            .WithSaveStorage(new RecordedSaveStorage([]))
            .WithCommandLine(["--recordings", workspace.Root]);

        builder.RunRecorded(SceneTransition.ToScene(typeof(Ending), null), replayed: null, (host, recorder, _, _) => StepThree(builder, host, recorder));

        Assert.Equal(["stop", Ended(3)], events);

        Recording recording = Recording.Load(Assert.Single(Directory.GetFiles(Path.Combine(workspace.Root, "Recent"))));
        HeadlessRunResult replayed = builder.RunHeadless(recording);

        Assert.Null(replayed.DivergedAt);
        Assert.Equal(["stop", Ended(3), "stop", Ended(3)], events);
    }

    // The window host ends the run before its window closes, after which the operating system may end the
    // process, as a Windows session's end does. The end saves the recording, then ends the run and persists what
    // its end wrote, before the host returns. The end after the host returns then adds nothing.
    [Fact]
    public void ARunEndedByItsHost_SavesItsRecordingAndPersistsBeforeTheHostReturns()
    {
        using TempWorkspace workspace = new(nameof(RunEndTests));
        string saves = Path.Combine(workspace.Root, "saves");
        string recent = Path.Combine(workspace.Root, "recordings", "Recent");
        List<string> events = [];
        EngineBuilder builder = Builder(events, () => new Ending(events))
            .WithSaveDirectory(saves)
            .WithCommandLine(["--recordings", Path.Combine(workspace.Root, "recordings")]);
        bool persisted = false;
        bool recorded = false;

        builder.RunRecorded(SceneTransition.ToScene(typeof(Ending), null), replayed: null, (host, recorder, _, end) =>
        {
            StepThree(builder, host, recorder);
            end();
            persisted = Directory.Exists(saves) && Directory.GetFiles(saves).Length > 0;
            recorded = Directory.Exists(recent) && Directory.GetFiles(recent).Length == 1;
        });

        Assert.True(persisted, "nothing was written before the host returned");
        Assert.True(recorded, "the recording was not saved before the host returned");
        Assert.Single(Directory.GetFiles(recent));
        Assert.Equal(["stop", Ended(3)], events);
        Assert.Equal(3, SavedLength(saves));
    }

    // Three steps of a windowed run, as its scheduler takes them.
    private static void StepThree(EngineBuilder builder, SceneHost host, Recorder? recorder)
    {
        FixedStepScheduler scheduler = new(host.Run.StepSeconds, 8, host.Run.InputState, scenes: host, recorder: recorder);
        for (int step = 0; step < 3; step++)
        {
            scheduler.Advance(host.Run.StepSeconds, DeviceSnapshot.Empty, host);
        }
    }

    // The length an ended run persisted in saves, read back by a fresh run.
    private static int SavedLength(string saves)
    {
        int read = 0;
        Registered(() => new Ending([]))
            .WithGame(CallbackGame.Starting(run => read = run.Saves.Read(Length)))
            .WithSaveDirectory(saves)
            .RunHeadless<Ending>(new InputScript().Build());

        return read;
    }

    private static EngineBuilder Builder(List<string> events, Func<Ending> scene) =>
        Registered(scene).WithGame(_ => new Timing(events));

    private static EngineBuilder Registered(Func<Ending> scene) =>
        QuietEngine.Configure([SceneRegistration.Plain(typeof(Ending), _ => scene())], Hertz);

    private static string Ended(long steps) => Invariant($"end at {steps}, {steps * (1.0 / Hertz)} s");

    // Reports the run's clock at its end, writes the run's length in steps, and draws from the run's random source.
    // Then throws when throwsOnStop is set.
    private sealed class Timing(List<string> events, bool throwsOnStop = false) : Scene
    {
        protected override void OnStop()
        {
            events.Add(Invariant($"end at {Run.Tick}, {Run.TotalSeconds} s"));
            Run.Saves.Write(Length, (int)Run.Tick);
            Run.Random.NextFloat();
            if (throwsOnStop)
            {
                throw new InvalidOperationException("Timing was told to fail its stop.");
            }
        }
    }

    private enum Failing
    {
        None,
        Start,
        Step,
        StepAndStop,
    }

    // Requests exit at exitAt, or throws where throws says, and reports its stop.
    private sealed class Ending(List<string> events, long? exitAt = null, Failing throws = Failing.None) : Scene
    {
        protected override void OnStart()
        {
            if (throws == Failing.Start)
            {
                throw new InvalidOperationException("Ending was told to fail its start.");
            }
        }

        protected override void OnStep(in StepContext context)
        {
            if (throws is Failing.Step or Failing.StepAndStop)
            {
                throw new InvalidOperationException("Ending was told to fail its step.");
            }

            if (context.Tick == exitAt)
            {
                Run.RequestExit();
            }
        }

        protected override void OnStop()
        {
            events.Add("stop");
            if (throws == Failing.StepAndStop)
            {
                throw new InvalidOperationException("Ending was told to fail its stop.");
            }
        }
    }
}
