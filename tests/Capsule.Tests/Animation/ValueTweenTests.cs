using System.Numerics;
using Capsule.Animation;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Animation.SpriteAnimatorFixtures;

namespace Capsule.Tests.Animation;

public sealed class ValueTweenTests
{
    // A run started during a step, as a press starts one, shows its first tick on that step, and one started after
    // the tween's late step shows it on the next. Either way the target lands on the run's last tick with Finished.
    [Theory]
    [InlineData(false, new[] { 2f, 4f, 6f, 8f, 8f })]
    [InlineData(true, new[] { 0f, 2f, 4f, 6f, 8f })]
    public void ARunStartedInAStep_ShowsItsFirstTickOnTheEarliestLateStepAfterIt(bool afterTheTween, float[] values)
    {
        List<float> set = [];
        ValueTween<float> tween = new(set.Add);
        int finished = 0;
        tween.Finished += () => finished++;
        bool started = false;
        void StartOnce()
        {
            if (!started)
            {
                started = true;
                tween.To(8f, 4);
            }
        }

        using SimulationHost run = afterTheTween ? Stepped(tween, new LateDriver(StartOnce)) : Stepped(new Driver(StartOnce), tween);

        Assert.Equal(values, ValuesOver(run, tween, 5));
        Assert.Equal([2f, 4f, 6f, 8f], set);
        Assert.Equal(1, finished);
        Assert.False(tween.IsRunning);
    }

    // A second run eases from where the first stands, and the replaced run raises nothing.
    [Fact]
    public void ARunReplacedMidway_EasesFromWhereItStands()
    {
        (ValueTween<float> tween, List<float> set, SimulationHost run) = Tweening();
        int finished = 0;
        tween.Finished += () => finished++;
        tween.To(8f, 4);
        run.Step(2);

        tween.To(0f, 2);

        Assert.Equal([2f, 0f, 0f], ValuesOver(run, tween, 3));
        Assert.Equal([2f, 4f, 2f, 0f], set);
        Assert.Equal(1, finished);
    }

    // The curve shapes the way between the ends, and the last tick lands on the target exactly.
    [Fact]
    public void AnEasedRun_FollowsItsCurveAndEndsOnTheTarget()
    {
        (ValueTween<float> tween, _, SimulationHost run) = Tweening();
        tween.Set(1f);

        tween.To(3f, 4, Ease.InQuad);

        Assert.Equal([1f + (2f / 16f), 1.5f, 1f + (2f * 9f / 16f), 3f], ValuesOver(run, tween, 4));
    }

    // A run a Finished handler starts follows on the next step with no tick repeated or skipped.
    [Fact]
    public void ARunStartedOnFinished_FollowsWithNoGap()
    {
        (ValueTween<float> tween, _, SimulationHost run) = Tweening();
        tween.Finished += () =>
        {
            if (tween.Value == 4f)
            {
                tween.To(0f, 2);
            }
        };

        tween.To(4f, 2);

        Assert.Equal([2f, 4f, 2f, 0f, 0f], ValuesOver(run, tween, 5));
    }

    // A setter that starts the next run on hearing the target still lets the finished run raise Finished.
    [Fact]
    public void ASetterStartingTheNextRun_StillHearsTheFinish()
    {
        ValueTween<float>? tween = null;
        tween = new(value =>
        {
            if (value == 4f)
            {
                tween!.To(0f, 2);
            }
        });
        int finished = 0;
        tween.Finished += () => finished++;
        using SimulationHost run = Stepped(tween);

        tween.To(4f, 2);
        run.Step(2);

        Assert.Equal(1, finished);
        Assert.True(tween.IsRunning);
    }

    // Set snaps at once, stopping the run without a finish, and the setter hears it even when it repeats the value.
    [Fact]
    public void Set_StopsTheRunAndHandsTheValueOverAtOnce()
    {
        (ValueTween<float> tween, List<float> set, SimulationHost run) = Tweening();
        int finished = 0;
        tween.Finished += () => finished++;
        tween.To(8f, 4);
        run.Step();

        tween.Set(2f);
        tween.Set(2f);
        run.Step(4);

        Assert.Equal([2f, 2f, 2f], set);
        Assert.False(tween.IsRunning);
        Assert.Equal(0, finished);
    }

    // A pooled entity rejoining a scene does not resume a run it left with.
    [Fact]
    public void Removal_StopsTheRunWhereItStands()
    {
        (ValueTween<float> tween, List<float> set, SimulationHost run) = Tweening();
        tween.To(8f, 4);
        run.Step();
        Entity entity = tween.Entity!;

        run.Simulation.Scene.Remove(entity);
        run.Step();
        run.Simulation.Scene.Add(entity);
        run.Step(4);

        Assert.Equal([2f], set);
        Assert.False(tween.IsRunning);
    }

    [Fact]
    public void ATypeWithNoBlend_IsRefusedAtConstruction() =>
        Assert.Throws<NotSupportedException>(() => new ValueTween<int>(_ => { }));

    // A tween runs in the late step, and with no run left costs its entity no step. A run its Finished
    // starts carries straight on.
    [Fact]
    public void ATween_LateStepsItsEntityOnlyWhileARunHasTicksToSpend()
    {
        List<float> set = [];
        ValueTween<float> tween = new(set.Add);
        SceneFixtures.Holder holder = new(Vector2.Zero, tween);
        using SimulationHost run = SceneFixtures.Simulate(holder);
        bool chained = false;
        tween.Finished += () =>
        {
            if (!chained)
            {
                chained = true;
                tween.To(4f, 2);
            }
        };

        Assert.False(holder.LateSteps);
        tween.To(2f, 2);
        Assert.True(holder.LateSteps);
        run.Step(2);
        Assert.True(holder.LateSteps);
        run.Step(2);

        Assert.Equal([1f, 2f, 3f, 4f], set);
        Assert.False(holder.LateSteps);
        Assert.False(holder.Steps);
    }

    private static (ValueTween<float> Tween, List<float> Set, SimulationHost Run) Tweening()
    {
        List<float> set = [];
        ValueTween<float> tween = new(set.Add);

        return (tween, set, Stepped(tween));
    }

    private static float[] ValuesOver(SimulationHost run, ValueTween<float> tween, int steps) =>
        AfterEachStep(run, steps, () => tween.Value);

    // Calls from a component's late step, after any component attached before it.
    private sealed class LateDriver(Action call) : Component
    {
        protected internal override void OnLateStep(in StepContext context) => call();
    }
}
