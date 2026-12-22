using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Runtime;
using Capsule.Runtime.DevTools.Overlay;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using static Capsule.Tests.DevTools.OverlayFixtures;
using static Capsule.Tests.DevTools.OverlayRig;
using HookScene = Capsule.Tests.Scenes.SceneFixtures.HookScene;

namespace Capsule.Tests.DevTools;

// What the overlay's rows do to the run. A failed row logs to the process-wide sink.
[Collection(LogSinkCollection.Name)]
public sealed class OverlayRunTests
{
    private static readonly InputAction SharedAction = new("shared");
    private static readonly InputAction LetterAction = new("letter");
    private static readonly InputAction RightAction = new("right");

    [Fact]
    public void Step_RunsOneTickThroughTheInputPathWithoutTheOverlaysKeysAndRepeatsOnAHeldKey()
    {
        using OverlayRig rig = new(
            RecordingHost(SharedAction, LetterAction, RightAction),
            scheduler: CreateScheduler(new InputConfiguration().Bind(LetterAction, Key.Z).Bind(RightAction, Key.Right)));
        List<RecordedStep> recorded = rig.Recording.Recorded;

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.Right, Key.Z));

        RecordedStep step = Assert.Single(recorded);
        Assert.True(step.First.Held || step.Second.Held);
        Assert.False(step.Third.Held);
        Assert.Equal(1, rig.Scheduler.StepsThisFrame);
        Assert.Equal(1f, rig.Scheduler.InterpolationAlpha);
        Assert.True(rig.Scheduler.Held);

        for (int frame = 0; frame < DebugOverlay.RepeatDelayFrames - 1; frame++)
        {
            rig.Frame(DeviceSnapshot.Of(Key.Right));
        }

        Assert.Single(recorded);

        rig.Frame(DeviceSnapshot.Of(Key.Right));
        Assert.Equal(2, recorded.Count);

        for (int frame = 0; frame < DebugOverlay.RepeatIntervalFrames - 1; frame++)
        {
            rig.Frame(DeviceSnapshot.Of(Key.Right));
        }

        Assert.Equal(2, recorded.Count);

        rig.Frame(DeviceSnapshot.Of(Key.Right));
        Assert.Equal(3, rig.Scheduler.Tick);
    }

    [Fact]
    public void AHeldDirection_RepeatsPastTheDelay()
    {
        using OverlayRig rig = new(CreateHost());

        rig.Open();

        // The press moves one row and the repeat lands on the frame the delay is met.
        for (int frame = 0; frame <= DebugOverlay.RepeatDelayFrames; frame++)
        {
            rig.Frame(DeviceSnapshot.Of(Key.Down));
        }

        Assert.Equal(2, rig.Overlay.Focus);

        for (int frame = 0; frame < DebugOverlay.RepeatIntervalFrames; frame++)
        {
            rig.Frame(DeviceSnapshot.Of(Key.Down));
        }

        Assert.Equal(3, rig.Overlay.Focus);
    }

    [Fact]
    public void Restart_ReplacesTheSceneInExactlyOneTickAndStaysHeld()
    {
        using OverlayRig rig = new(CreateHost());
        Scene before = rig.Host.Scene;

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.R));

        Assert.NotSame(before, rig.Host.Scene);
        Assert.IsType<ReadoutScene>(rig.Host.Scene);
        Assert.Equal(1, rig.Scheduler.Tick);
        Assert.True(rig.Scheduler.Held);
        Assert.Equal(["ReadoutScene", "tick 1", ""], rig.Overlay.Scene.Readout());
    }

    // The end of the failed restart's step can fail as well, as a missing clip does. No scene change failed there, and
    // the run ends with both.
    [Fact]
    public void AFailedRestart_WhoseStepCannotEnd_EndsTheRun()
    {
        int built = 0;
        using OverlayRig rig = new(new SceneHost(
            SceneTransition.ToScene(typeof(HookScene), null),
            (in SceneTransition _) => new HookScene(start: built++ == 0 ? null : static _ => throw new InvalidOperationException("no start")),
            new Run(stepHertz: 10)));
        rig.Scheduler.StepCompleted = static () => throw new FileNotFoundException("no clip");
        rig.Open();

        AggregateException failure = Assert.Throws<AggregateException>(() => rig.Frame(DeviceSnapshot.Of(Key.R)));

        Assert.Equal(["no start", "no clip"], failure.InnerExceptions.Select(static inner => inner.Message));
    }

    [Fact]
    public void RestartWhileTheRunHasAlreadyRequestedExit_ShowsTheRefusalAndKeepsTheHold()
    {
        Log.UseSink(null);
        using OverlayRig rig = new(new SceneHost(
            SceneTransition.ToScene(typeof(HookScene), null),
            static (in SceneTransition _) => new HookScene(start: static scene => scene.Run.RequestExit()),
            new Run(stepHertz: 10)));

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.R));

        Assert.StartsWith("Restart failed", rig.Overlay.Scene.Status, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), rig.Overlay.Scene.Status, StringComparison.Ordinal);
        Assert.True(rig.Scheduler.Held);
        Assert.True(rig.Overlay.IsOpen);
        Assert.Equal(0, rig.Scheduler.Tick);
    }

    [Fact]
    public void RestartWhileATransitionIsAlreadyPending_ShowsTheRefusalAndDoesNotStep()
    {
        using OverlayRig rig = new(new SceneHost(
            SceneTransition.ToScene(typeof(HookScene), null),
            static (in SceneTransition target) => target.SceneType == typeof(HookScene)
                ? new HookScene(start: static scene => scene.Run.RequestScene<PlainScene>())
                : new PlainScene(),
            new Run(stepHertz: 10)));
        Scene before = rig.Host.Scene;

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.R));

        Assert.NotEmpty(rig.Overlay.Scene.Status);
        Assert.Same(before, rig.Host.Scene);
        Assert.True(rig.Scheduler.Held);
        Assert.Equal(0, rig.Scheduler.Tick);
    }

    // The failure is shown on one line and the run stays on its scene, whose step took the tick.
    [Fact]
    public void ALoadWhoseStartFails_ShowsTheFailureKeepsTheSceneAndStillSteps()
    {
        Log.UseSink(null);
        using OverlayRig rig = new(CreateHost(), CreateRegistry());
        ReadoutScene before = Assert.IsType<ReadoutScene>(rig.Host.Scene);

        rig.Open();
        rig.Press(Key.L);
        rig.Press(Key.Down);
        Assert.Equal("PayloadScene", rig.Focused());

        rig.Frame(DeviceSnapshot.Of(Key.Enter));

        Assert.StartsWith("Load failed", rig.Overlay.Scene.Status, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), rig.Overlay.Scene.Status, StringComparison.Ordinal);
        Assert.DoesNotContain("Second line", rig.Overlay.Scene.Status, StringComparison.Ordinal);
        Assert.Same(before, rig.Host.Scene);
        Assert.False(before.Stopped);
        Assert.True(rig.Scheduler.Held);
        Assert.Equal(["ReadoutScene", "tick 1", ""], rig.Overlay.Scene.Readout());

        rig.Frame();
        rig.Frame(DeviceSnapshot.Of(Key.Right));

        Assert.Equal(2, rig.Scheduler.Tick);
        Assert.Equal(2, before.Steps);
        Assert.Equal(string.Empty, rig.Overlay.Scene.Status);
    }

    // The overlay's world layer is placed on the game's, never through the overlay scene's own camera.
    // A debug draw channel fills that layer. The undrawn-world warning must not fire for it.
    [Fact]
    public void AnEnabledDebugDrawChannel_LogsNoUndrawnWorldWarning()
    {
        CollectingLogSink sink = new();
        Log.UseSink(sink);
        try
        {
            using OverlayRig rig = Framing(new FramedScene());

            rig.Open();
            rig.Press(Key.Right);
            rig.Overlay.ToggleChannel("Origins");
            rig.Frame();

            Assert.NotEqual(0, rig.Overlay.View.Lines.Length);
            Assert.DoesNotContain(sink.Entries, entry => entry.Message.Contains("ViewportSize", StringComparison.Ordinal));
        }
        finally
        {
            Log.UseSink(null);
        }
    }

    [Fact]
    public void Exit_TearsDownTheRunAndTheNextHeldAdvanceReportsIt()
    {
        using OverlayRig rig = new(CreateHost());

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.Up));
        Assert.Equal("Exit", rig.Focused());

        rig.Frame(DeviceSnapshot.Of(Key.Enter));

        Assert.True(rig.Host.ExitRequested);
        Assert.True(rig.Scheduler.Held);

        Assert.True(rig.Scheduler.Advance(StepSeconds, rig.Overlay.Intercept(DeviceSnapshot.Empty), rig.Host));

        // Nothing of the overlay is read once the run is gone.
        rig.Overlay.Update(renderer: null);
        Assert.True(rig.Overlay.IsOpen);
    }

    [Fact]
    public void AStepThatExhaustsTheDriver_EndsTheRunOnTheNextHeldAdvance()
    {
        SceneHost host = CreateHost();
        using OverlayRig rig = new(host, scheduler: new FixedStepScheduler(StepSeconds, 5, new InputState(new InputConfiguration()), new InputScript().Build(), host));

        rig.Open();
        rig.Frame(DeviceSnapshot.Of(Key.Right));

        Assert.Equal(0, rig.Scheduler.Tick);
        Assert.True(rig.Scheduler.Held);

        Assert.True(rig.Scheduler.Advance(StepSeconds, rig.Overlay.Intercept(DeviceSnapshot.Empty), host));
    }
}
