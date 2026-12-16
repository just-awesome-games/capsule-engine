using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Animation;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Allocation;

public sealed class AnimatorWaitAllocationTests(ITestOutputHelper output)
{
    // A routine that parks on its animator and is woken there every step allocates nothing once warm.
    [Fact]
    public void ARoutineWokenByItsAnimatorEveryStep_AllocatesNothing()
    {
        AnimatorWaitTests.Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        SpriteClip ticking = new([SceneFixtures.Frame(0)], [1], loop: true, [["tick"]]);
        actor.Animator.Play(ticking);
        int ticks = 0;
        async Routine Count()
        {
            while (true)
            {
                await actor.Animator.UntilReached("tick");
                ticks++;
            }
        }

        actor.Beats.Start(Count());

        long bytes = StepMeasurement.Measure(run.Simulation).Sum(static sample => sample.StepBytes);

        StepMeasurement.Report(output, "a routine woken by its animator every step", bytes);
        Assert.True(ticks > 0);
    }

    // A pooled entity's first wait in play allocates nothing. Its animator is made ready to park routines.
    [Fact]
    public void AnAnimatorsFirstWaits_AllocateNothing_InAnOptimizedBuild()
    {
        Assert.SkipUnless(SequenceTests.Optimized, "An unoptimized build allocates each async state machine, by the compiler's design.");
        AnimatorWaitTests.Actor warm = new();
        AnimatorWaitTests.Actor fresh = new();
        using SimulationHost run = SceneFixtures.Simulate(warm, fresh);
        SpriteClip ticking = new([SceneFixtures.Frame(0)], [1], loop: true, [["tick"]]);
        warm.Animator.Play(ticking);
        fresh.Animator.Play(ticking);
        static async Routine Watch(AnimatorWaitTests.Actor actor)
        {
            for (int step = 0; step < 3; step++)
            {
                await actor.Animator.UntilReached("tick");
            }
        }

        // The warm actor's run makes the routine's pooled call, which the fresh actor's measured run reuses.
        warm.Beats.Start(Watch(warm));
        long bytes = StepMeasurement.Bytes(
            step =>
            {
                if (step == StepMeasurement.WarmupSteps)
                {
                    fresh.Beats.Start(Watch(fresh));
                }

                run.Step();
            },
            measured: 8);

        StepMeasurement.Report(output, "an animator's first waits", bytes, steps: 8);
        Assert.False(fresh.Beats.IsRunning);
    }
}
