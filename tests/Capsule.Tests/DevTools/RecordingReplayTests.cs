using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Runtime;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Scenes;
using static Capsule.Tests.DevTools.RecordingFixtures;

namespace Capsule.Tests.DevTools;

// A recorded run replays to the checksums it recorded, and a replay that strays reports where. A
// replay with divergences logs them to the process-wide sink.
[Collection(LogSinkCollection.Name)]
public sealed class RecordingReplayTests
{
    private const int Steps = 60;

    // The recording holds each save the run restored with its backup, which a replay reads should the save not.
    [Fact]
    public void ARecordedRun_ReplaysHeadlessWithoutDiverging()
    {
        using RecordedRun run = new(Builder());
        run.Play(Steps);

        HeadlessRunResult result = AssertReplaysTheWalker(run);

        Assert.Equal(Steps, result.Steps);
        Assert.Equal([RecordedRun.Save], run.Saved().Header.Saves);
    }

    // The extra draw lands in the step of tick 25. The checkpoint at 20 still matches, the one at 30 is
    // the first after it, and the replay plays on to its end.
    [Fact]
    public void AReplayAgainstPerturbedBehaviour_DivergesByTheFirstCheckpointAfterIt()
    {
        using RecordedRun run = new(Builder());
        run.Play(Steps);

        HeadlessRunResult result = Builder(() => new Reading { ExtraDrawAt = 25 }).RunHeadless(run.Saved());

        Assert.Equal(30, result.DivergedAt);
        Assert.Equal(Steps, result.Steps);
    }

    // A change only the game scene shows, one of its entities hidden in the step of tick 25, diverges by the first
    // checkpoint after it.
    [Fact]
    public void AReplayThatStraysOnlyInTheGameScene_DivergesByTheFirstCheckpointAfterIt()
    {
        using RecordedRun run = new(Builder().WithGame(_ => new Hiding(hidesAt: null)));
        run.Play(Steps);

        HeadlessRunResult result = Builder().WithGame(_ => new Hiding(hidesAt: 25)).RunHeadless(run.Saved());

        Assert.Equal(30, result.DivergedAt);
    }

    // The exit the step of tick 15 requests brings the run to tick 16, short of the recording's end.
    [Fact]
    public void AReplayWhoseGameExitsEarly_DivergesAtTheExit()
    {
        using RecordedRun run = new(Builder());
        run.Play(Steps);

        HeadlessRunResult result = Builder(() => new Reading { ExitAt = 15 }).RunHeadless(run.Saved());

        Assert.Equal(16, result.DivergedAt);
        Assert.True(result.ExitRequested);
    }

    [Fact]
    public void ARunEndedThroughTheOverlaysExit_ReplaysItsExit()
    {
        using RecordedRun run = new(Builder());
        using OverlayRig rig = new(run.Host, scheduler: run.Scheduler);
        rig.Frame();
        rig.Frame();
        rig.Open();
        rig.Press(Key.E);
        Assert.True(run.Host.ExitRequested);

        HeadlessRunResult result = Builder().RunHeadless(run.Saved());

        Assert.Null(result.DivergedAt);
        Assert.True(result.ExitRequested);
        Assert.Equal(run.Scheduler.Tick, result.Steps);
    }

    // The restarted scene fails to start, and the run plays on in the scene it was on.
    [Fact]
    public void ARunThatSurvivedAFailedRestart_ReplaysPastIt()
    {
        using RecordedRun run = new(FailingRestart());
        using OverlayRig rig = new(run.Host, scheduler: run.Scheduler);
        rig.Open();
        rig.Press(Key.R);
        Assert.StartsWith("Restart failed", rig.Overlay.Scene.Status, StringComparison.Ordinal);
        rig.Press(Key.Right);
        rig.Press(Key.Right);

        HeadlessRunResult result = FailingRestart().RunHeadless(run.Saved());

        Assert.Null(result.DivergedAt);
        Assert.Equal(3, run.Scheduler.Tick);
        Assert.Equal(3, result.Steps);
    }

    // The restart is the scene's own, which nothing survives, and the replay reproduces the crash.
    [Fact]
    public void ARunThatCrashedChangingScene_CrashesInItsReplay()
    {
        using RecordedRun run = new(FailingRestart(at: 2));
        Assert.Throws<InvalidOperationException>(() => run.Play(3));

        Assert.Throws<InvalidOperationException>(() => FailingRestart(at: 2).RunHeadless(run.Saved(crashed: true)));
    }

    // A command chosen at a finished replay's hold is the run's first live step. The saved run holds the
    // replayed steps, the command and the live steps after it.
    [Fact]
    public void ACommandAtAFinishedReplaysHold_HandsOverAndReplaysInTheSavedRun()
    {
        using RecordedRun first = new(Builder());
        first.Play(25);

        using RecordedRun second = new(Builder(), first.Saved());
        using OverlayRig rig = new(second.Host, scheduler: second.Scheduler);
        while (second.Scheduler.Replay is { Finished: false })
        {
            rig.Frame();
        }

        rig.Overlay.HoldAt("Replay matched");
        rig.OpenEntityPanel("Walker");
        rig.SelectRow("Nudge");

        Assert.Null(second.Scheduler.Replay);
        Assert.Equal(26, second.Scheduler.Tick);

        rig.Press(Key.Grave);
        rig.Frame();

        HeadlessRunResult result = AssertReplaysTheWalker(second);

        Assert.Equal(second.Scheduler.Tick, result.Steps);
    }

    // A replay finds a recorded command in a panel it builds for the purpose. Once the replayed run has
    // restarted past it, nothing of the scene the command ran in is held.
    [Fact]
    public void AReplayedCommand_KeepsNothingOfTheSceneItRanIn()
    {
        EngineBuilder builder = Builder(() => new Reading { RestartAt = 8 });
        Recording recording;
        using (RecordedRun first = new(builder))
        {
            using OverlayRig rig = new(first.Host, scheduler: first.Scheduler);
            rig.Frame();
            rig.OpenEntityPanel("Walker");
            rig.SelectRow("Nudge");
            rig.Press(Key.Grave);
            while (first.Scheduler.Tick < 10)
            {
                rig.Frame();
            }

            recording = first.Saved();
        }

        using RecordedRun replay = new(builder, recording);

        Reachability.AssertReleased(ReplayPastTheRestart(replay));
    }

    // The opening scene and the walker whose command ran in it. Nothing on this stack outlives the call
    // to keep them alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] ReplayPastTheRestart(RecordedRun replay)
    {
        Reading opening = (Reading)replay.Host.Scene;
        WeakReference[] left = [new(opening), new(opening.Walker)];
        while (replay.Scheduler.Tick < 10)
        {
            replay.Step(DeviceSnapshot.Empty);
        }

        Assert.NotSame(opening, replay.Host.Scene);

        return left;
    }

    [Fact]
    public void AShellWhoseCanvasDiffers_IsRefusedNamingTheSetting()
    {
        using RecordedRun run = new(Builder());
        run.Step(DeviceSnapshot.Empty);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => Builder().WithCanvas(100, 100).RunHeadless(run.Saved()));

        Assert.Contains("canvas", refused.Message, StringComparison.Ordinal);
        Assert.Contains("100x100", refused.Message, StringComparison.Ordinal);
    }

    // A panel command and a G move taken through the overlay replay at their ticks, inside their steps.
    [Fact]
    public void ARecordedMoveAndPanelCommand_ReplayToTheSameChecksum()
    {
        using RecordedRun run = new(Builder());
        using OverlayRig rig = new(run.Host, scheduler: run.Scheduler);

        ActThroughOverlay(rig);

        AssertReplaysTheWalker(run);
    }

    // A command from an entity's panel on the game scene's page replays at its tick in the game scene, which no
    // transition replaces. The command draws from the run's random source, which a replay that missed it diverges on.
    [Fact]
    public void ARecordedGamePanelCommand_ReplaysInTheGameScene()
    {
        int bumps = 0;
        using RecordedRun run = new(Builder().WithGame(_ => new Bumping(() => bumps++)));
        using OverlayRig rig = new(run.Host, scheduler: run.Scheduler);

        rig.Open();
        rig.SelectRow("Game");
        rig.SelectRow("Bumper");
        rig.SelectRow("Bump");
        rig.Press(Key.Grave);
        rig.Frame();

        HeadlessRunResult result = Builder().WithGame(_ => new Bumping(() => bumps++)).RunHeadless(run.Saved());

        Assert.Null(result.DivergedAt);
        Assert.Equal(2, bumps);
    }

    // A game whose first Reading starts and whose every later one fails to. The first restarts itself at that tick.
    private static EngineBuilder FailingRestart(long? at = null)
    {
        int built = 0;

        return Builder(() => new Reading { RestartAt = at, ThrowsOnStart = built++ > 0 });
    }

    // Replays the run as saved so far and asserts it ends without diverging, its walker where the run left it.
    private static HeadlessRunResult AssertReplaysTheWalker(RecordedRun run)
    {
        Vector2 recorded = run.WalkerPosition;
        Vector2 replayed = default;

        HeadlessRunResult result = Builder().RunHeadless(run.Saved(), (scene, _) => replayed = ((Reading)scene).Walker.Position);

        Assert.Null(result.DivergedAt);
        Assert.Equal(recorded, replayed);

        return result;
    }

    // A game scene whose one entity hides itself in the step of hidesAt.
    private sealed class Hiding(long? hidesAt) : Scene
    {
        protected override void OnStart() => Add(new Hider(hidesAt));
    }

    private sealed class Hider(long? hidesAt) : Entity
    {
        protected internal override void OnStep(in StepContext context)
        {
            if (context.Tick == hidesAt)
            {
                Visible = false;
            }
        }
    }

    private sealed class Bumping(Action bumped) : Scene
    {
        protected override void OnStart() => Add(new Bumper(bumped) { Name = "Bumper" });
    }

    private sealed class Bumper(Action bumped) : Entity
    {
        protected internal override void OnDebugPanel(DebugPanel panel) =>
            panel.Command("Bump", () =>
            {
                Scene.Run.Random.NextFloat();
                bumped();
            });
    }
}
