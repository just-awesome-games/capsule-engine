using System.Diagnostics;
using Capsule.Input;
using Capsule.Runtime;

namespace Capsule.Tests.Runtime;

public sealed class FixedStepSchedulerTests
{
    private const double StepSeconds = 0.1;
    private static readonly InputAction Jump = new("Jump");

    [Fact]
    public void Advance_AccumulatesPartialFramesAndReportsInterpolation()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();

        Assert.False(scheduler.Advance(0.04, DeviceSnapshot.Empty, simulation));
        Assert.False(scheduler.Advance(0.05, DeviceSnapshot.Empty, simulation));
        Assert.Empty(simulation.Recorded);
        Assert.Equal(0.9f, scheduler.InterpolationAlpha, 5);

        Assert.False(scheduler.Advance(0.02, DeviceSnapshot.Empty, simulation));
        Assert.Single(simulation.Recorded);
        Assert.Equal(0.01, scheduler.AccumulatorSeconds, 10);
        Assert.Equal(0.1f, scheduler.InterpolationAlpha, 5);
    }

    // The spiral of death: a step costing more than the step length would otherwise queue two steps
    // next frame, then three, until every frame drains the whole backlog. Free steps catch up to the
    // bound, cheap ones until they have taken a step length of real time, and overrunning ones run
    // one a frame.
    [Theory]
    [InlineData(0.0, 5)]
    [InlineData(0.3, 4)]
    [InlineData(1.5, 1)]
    public void Advance_CatchesUpToTheBoundOrAStepLengthOfRealTimeAndNeverCarriesABacklog(double stepCost, int stepsPerFrame)
    {
        RecordingSimulation simulation = new(Jump);
        long now = 0;
        FixedStepScheduler scheduler = CreateScheduler(timestamp: () => now);
        scheduler.StepCompleted = () => now += (long)(stepCost * StepSeconds * Stopwatch.Frequency);

        for (int frame = 0; frame < 10; frame++)
        {
            simulation.Recorded.Clear();
            scheduler.Advance(StepSeconds * 6.5, DeviceSnapshot.Empty, simulation);

            Assert.Equal(stepsPerFrame, simulation.Recorded.Count);
            Assert.Equal(0, scheduler.AccumulatorSeconds);
        }

        Assert.Equal(10 * stepsPerFrame, scheduler.Tick);
    }

    [Fact]
    public void OpenRun_OwesTheFirstFrameOneStepHoweverShort()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();
        scheduler.OpenRun();

        scheduler.Advance(0, DeviceSnapshot.Empty, simulation);
        Assert.Equal(1, scheduler.StepsThisFrame);

        scheduler.Advance(0, DeviceSnapshot.Empty, simulation);
        Assert.Equal(0, scheduler.StepsThisFrame);
    }

    // A frame owed several steps stops at the one whose completion ends it, and drops the time it was owed.
    [Fact]
    public void EndFrame_DuringAStep_RunsNoFurtherStepInThatFrame()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();
        scheduler.StepCompleted = () =>
        {
            if (scheduler.Tick == 1)
            {
                scheduler.EndFrame();
            }
        };

        Assert.False(scheduler.Advance(StepSeconds * 4.5, DeviceSnapshot.Empty, simulation));

        Assert.Equal(2, simulation.Recorded.Count);
        Assert.Equal(2, scheduler.StepsThisFrame);
        Assert.Equal(0, scheduler.AccumulatorSeconds);
    }

    // A load in the first step of a frame owed three. A started scene takes its first step before that frame draws and
    // ends, and the next runs one period's steps whatever the load cost, or one step with no period. The same stall in a
    // scene that keeps playing stops only at the step budget, and the next frame catches up to the bound.
    [Theory]
    [InlineData(true, 0, 0, 1)]
    [InlineData(true, 1, 0, 1)]
    [InlineData(true, 1, 3, 3)]
    [InlineData(true, 1, 0.5, 0)]
    [InlineData(false, 1, 0, 5)]
    public void SceneStarted_StepsTheSceneOnceThenEndsItsFrameAndOwesTheNextOnePeriod(bool sceneStarts, double loadSeconds, double framePeriodSteps, int nextFrameSteps)
    {
        RecordingSimulation simulation = new(Jump);
        long now = 0;
        FixedStepScheduler scheduler = CreateScheduler(timestamp: () => now);
        scheduler.FramePeriodSeconds = framePeriodSteps * StepSeconds;
        scheduler.StepCompleted = () =>
        {
            if (scheduler.Tick == 0)
            {
                now += (long)(loadSeconds * Stopwatch.Frequency);
                if (sceneStarts)
                {
                    scheduler.SceneStarted();
                }
            }
        };

        scheduler.Advance(StepSeconds * 3, DeviceSnapshot.Empty, simulation);
        Assert.Equal(sceneStarts ? 2 : 1, scheduler.StepsThisFrame);

        scheduler.Advance(loadSeconds + StepSeconds, DeviceSnapshot.Empty, simulation);

        Assert.Equal(nextFrameSteps, scheduler.StepsThisFrame);
    }

    // Scenes that each start the next still let the frame end, under a step bound of one too.
    [Fact]
    public void SceneStarted_InAStartedScenesFirstStep_EndsTheFrame()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler(maxStepsPerFrame: 1);
        scheduler.StepCompleted = scheduler.SceneStarted;

        scheduler.Advance(StepSeconds, DeviceSnapshot.Empty, simulation);

        Assert.Equal(2, scheduler.StepsThisFrame);
        Assert.Equal(0, scheduler.AccumulatorSeconds);
    }

    // A halt on the step that starts a scene holds the run there, before the scene's first step.
    [Fact]
    public void EndFrame_OnTheStepThatStartsAScene_RunsNoOpeningStep()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();
        scheduler.StepCompleted = () =>
        {
            scheduler.SceneStarted();
            scheduler.EndFrame();
        };

        scheduler.Advance(StepSeconds, DeviceSnapshot.Empty, simulation);

        Assert.Equal(1, scheduler.StepsThisFrame);
    }

    // A held step starts a scene after a one-second load. The hold draws the scene with its first step run, the step's
    // own act not repeated. The frame that releases the hold timed the load and runs its period's three steps: the load is not caught up on, and the held step ended no frame.
    [Fact]
    public void SceneStarted_DuringAHeldStep_StepsTheSceneOnceAndOwesTheReleasingFrameOnePeriod()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();
        scheduler.FramePeriodSeconds = StepSeconds * 3;
        scheduler.StepCompleted = scheduler.SceneStarted;
        scheduler.Held = true;
        int acts = 0;
        scheduler.StepOnce(DeviceSnapshot.Empty, simulation, () => acts++);
        Assert.Equal(2, scheduler.StepsThisFrame);
        Assert.Equal(1, acts);
        scheduler.StepCompleted = null;
        scheduler.Held = false;

        scheduler.Advance(1 + StepSeconds, DeviceSnapshot.Empty, simulation);

        Assert.Equal(3, scheduler.StepsThisFrame);
    }

    // A frame cap below the step rate must not slow the simulation at any pace. A capped frame runs
    // every step its period buys past a bound of five, and steps costing half their length fit the
    // frame's time.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Advance_RunsEveryStepACappedFramesPeriodBuys(double timeScale)
    {
        RecordingSimulation simulation = new(Jump);
        long now = 0;
        FixedStepScheduler scheduler = CreateScheduler(timestamp: () => now);
        scheduler.StepCompleted = () => now += (long)(0.5 * StepSeconds * Stopwatch.Frequency);
        scheduler.FramePeriodSeconds = StepSeconds * 10;
        scheduler.TimeScale = timeScale;

        scheduler.Advance(StepSeconds * 10, DeviceSnapshot.Empty, simulation);

        Assert.Equal((int)(10 * timeScale), simulation.Recorded.Count);
    }

    [Fact]
    public void Advance_SuppliesContiguousTicksAndDerivedTime()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();

        scheduler.Advance(0.3, DeviceSnapshot.Empty, simulation);
        scheduler.Advance(0.1, DeviceSnapshot.Empty, simulation);

        Assert.Collection(
            simulation.Recorded,
            step => AssertStep(step, 0),
            step => AssertStep(step, 1),
            step => AssertStep(step, 2),
            step => AssertStep(step, 3));
        Assert.Equal(4, scheduler.Tick);
    }

    [Fact]
    public void Advance_StopsQueuedStepsImmediatelyWhenSimulationRequestsExit()
    {
        RecordingSimulation simulation = new(Jump) { ExitOnTick = 1 };
        FixedStepScheduler scheduler = CreateScheduler();

        Assert.True(scheduler.Advance(0.5, DeviceSnapshot.Empty, simulation));

        Assert.Equal(2, simulation.Recorded.Count);
        Assert.Equal(2, scheduler.Tick);
        Assert.Equal(0.3, scheduler.AccumulatorSeconds, 10);
    }

    [Fact]
    public void Advance_LatchesATapAcrossFramesThatDrainNoStep()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();

        scheduler.Advance(0.02, DeviceSnapshot.Of(Key.Space), simulation);
        scheduler.Advance(0.02, DeviceSnapshot.Empty, simulation);
        scheduler.Advance(0.06, DeviceSnapshot.Empty, simulation);
        scheduler.Advance(0.1, DeviceSnapshot.Empty, simulation);

        Assert.Collection(
            simulation.Recorded,
            first =>
            {
                Assert.True(first.First.Pressed);
                Assert.True(first.First.Held);
            },
            second =>
            {
                Assert.True(second.First.Released);
                Assert.False(second.First.Held);
            });
    }

    [Fact]
    public void Advance_ReusesOneSampleAcrossSeveralStepsWithoutRepeatingAnEdge()
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler();

        scheduler.Advance(0.3, DeviceSnapshot.Of(Key.Space), simulation);

        Assert.Collection(
            simulation.Recorded,
            first => Assert.True(first.First.Pressed),
            second => Assert.False(second.First.Pressed),
            third => Assert.False(third.First.Pressed));
        Assert.All(simulation.Recorded, step => Assert.True(step.First.Held));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.01)]
    public void Advance_RejectsInvalidElapsedTime(double elapsedSeconds)
    {
        FixedStepScheduler scheduler = CreateScheduler();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => scheduler.Advance(elapsedSeconds, DeviceSnapshot.Empty, new RecordingSimulation(Jump)));
    }

    // A frame worth exactly one step at 1x buys `scale` steps at `scale`: halves run a step every
    // second frame, multiples run several in one.
    [Theory]
    [InlineData(0.25, new[] { 0, 0, 0, 1, 0, 0, 0, 1 })]
    [InlineData(0.5, new[] { 0, 1, 0, 1, 0, 1, 0, 1 })]
    [InlineData(1.0, new[] { 1, 1, 1, 1, 1, 1, 1, 1 })]
    [InlineData(2.0, new[] { 2, 2, 2, 2, 2, 2, 2, 2 })]
    [InlineData(4.0, new[] { 4, 4, 4, 4, 4, 4, 4, 4 })]
    public void TimeScale_BuysTheFramesElapsedTimeThatManyStepsWithoutMovingTheStepLength(double scale, int[] perFrame)
    {
        RecordingSimulation simulation = new(Jump);
        FixedStepScheduler scheduler = CreateScheduler(maxStepsPerFrame: 8);
        scheduler.TimeScale = scale;

        long ticks = 0;
        foreach (int expected in perFrame)
        {
            simulation.Recorded.Clear();
            scheduler.Advance(StepSeconds, DeviceSnapshot.Empty, simulation);
            ticks += expected;

            Assert.Equal(expected, simulation.Recorded.Count);
            Assert.Equal(expected, scheduler.StepsThisFrame);
            Assert.Equal(ticks, scheduler.Tick);
            Assert.InRange(scheduler.InterpolationAlpha, 0f, 0.9999f);
            Assert.All(simulation.Recorded, static step => Assert.Equal((float)StepSeconds, step.DeltaSeconds));
        }
    }

    // The pace is the host's, never the simulation's: the same run in steps is handed the same
    // ticks and the same time whichever pace the frames arrived at.
    [Fact]
    public void TimeScale_LeavesEveryStepTheSimulationIsHandedIdentical()
    {
        RecordingSimulation fast = new(Jump);
        FixedStepScheduler atOne = CreateScheduler();
        for (int frame = 0; frame < 8; frame++)
        {
            atOne.Advance(StepSeconds, DeviceSnapshot.Empty, fast);
        }

        RecordingSimulation slow = new(Jump);
        FixedStepScheduler atQuarter = CreateScheduler();
        atQuarter.TimeScale = 0.25;
        for (int frame = 0; frame < 32; frame++)
        {
            atQuarter.Advance(StepSeconds, DeviceSnapshot.Empty, slow);
        }

        Assert.Equal(8, fast.Recorded.Count);
        Assert.Equal(fast.Recorded, slow.Recorded);
        Assert.Equal(atOne.Tick, atQuarter.Tick);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    public void TimeScale_AndTheOverlaysMultiplier_RejectANonPositiveOrNonFinitePace(double scale)
    {
        FixedStepScheduler scheduler = CreateScheduler();

        Assert.Throws<ArgumentOutOfRangeException>(() => scheduler.TimeScale = scale);
        Assert.Throws<ArgumentOutOfRangeException>(() => scheduler.OverlayTimeScale = scale);
        Assert.Equal(1, scheduler.TimeScale);
        Assert.Equal(1, scheduler.OverlayTimeScale);
    }

    [Fact]
    public void StepContext_DerivesTotalSecondsFromTheDoublePrecisionStep()
    {
        const double Sixty = 1.0 / 60.0;
        const long AnHourOfTicks = 216_000;

        StepContext context = new(Sixty, new InputState(new InputConfiguration()), AnHourOfTicks);

        Assert.Equal(AnHourOfTicks * Sixty, context.TotalSeconds);
        Assert.NotEqual(AnHourOfTicks * (double)(float)Sixty, context.TotalSeconds);
    }

    private static FixedStepScheduler CreateScheduler(int maxStepsPerFrame = 5, Func<long>? timestamp = null) =>
        new(StepSeconds, maxStepsPerFrame, new InputState(new InputConfiguration().Bind(Jump, Key.Space)), timestamp: timestamp);

    private static void AssertStep(in RecordedStep step, long tick)
    {
        Assert.Equal(tick, step.Tick);
        Assert.Equal((float)StepSeconds, step.DeltaSeconds);
        Assert.Equal(tick * StepSeconds, step.TotalSeconds);
    }
}
