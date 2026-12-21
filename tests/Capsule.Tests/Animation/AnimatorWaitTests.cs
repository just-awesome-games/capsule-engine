using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Animation.SpriteAnimatorFixtures;

namespace Capsule.Tests.Animation;

// A routine its entity steps in OnStep, before its animator, that waits on the animator through the waits it gives.
public sealed class AnimatorWaitTests
{
    // The event "y" opens frame 1 two steps in, and the clip finishes two steps after that.
    private static readonly SpriteClip Strike = new([Frame(3), Frame(4)], [2, 2], frameEvents: [["x"], ["y"]]);

    private static readonly SpriteClip Cycle = new(
        [Frame(0), Frame(1), Frame(2)],
        [1, 1, 1],
        loop: true,
        [["a"], [], ["b"]]);

    // Each wait resumes inside the animator step that meets it, not on the routine's next step, and a routine resumed
    // there may await the same animator again.
    [Fact]
    public void ARoutine_GoesOnInTheAnimatorStepThatReachesOrFinishesItsClip()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        int step = 0;
        int reached = 0;
        int finished = 0;
        async Routine Strikes()
        {
            actor.Animator.Play(Strike);
            await actor.Animator.UntilReached("y");
            reached = step;
            await actor.Animator.UntilFinished();
            finished = step;
        }

        actor.Beats.Start(Strikes());
        int reportedY = 0;
        int finishedClip = 0;
        for (step = 1; step <= 6; step++)
        {
            run.Step();
            reportedY = reportedY == 0 && actor.Animator.Reached("y") ? step : reportedY;
            finishedClip = finishedClip == 0 && actor.Animator.IsFinished ? step : finishedClip;
        }

        Assert.Equal(reportedY, reached);
        Assert.Equal(finishedClip, finished);
        Assert.True(reached > 0 && finished > reached);
    }

    // A routine its animator resumes can step another sequence that waits there too. That one runs on to its next wait,
    // and the same wake doesn't run it past that.
    [Fact]
    public void ASequenceSteppedByAnotherInTheSameWake_HoldsAtItsNextWait()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        int resumed = 0;
        bool past = false;
        async Routine StepOther()
        {
            await actor.Animator.UntilFinished();
            actor.Other.Step();
        }

        async Routine Wake()
        {
            await actor.Animator.UntilFinished();
            resumed++;
            await Wait.Ticks(10);
            past = true;
        }

        actor.Animator.Play(Strike);
        actor.Beats.Start(StepOther());
        actor.Other.Start(Wake());
        run.Step(Strike.Duration + 1);

        Assert.True(actor.Animator.IsFinished);
        Assert.Equal(1, resumed);
        Assert.False(past);
    }

    // A report made before the await is past, though Reached still reads it, and a loop awaiting the event meets each
    // report once.
    [Fact]
    public void AnEventAwaitedInALoop_ResumesOncePerReportAfterTheAwait()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        actor.Animator.Play(Cycle);
        run.Step(3);
        Assert.True(actor.Animator.Reached("b"));
        int resumed = 0;
        async Routine AwaitB()
        {
            while (true)
            {
                await actor.Animator.UntilReached("b");
                resumed++;
            }
        }

        actor.Beats.Start(AwaitB());
        run.Step(2);
        Assert.Equal(0, resumed);
        run.Step(4);

        Assert.Equal(2, resumed);
    }

    // An owner that stops stepping its sequence holds the routine, though the animator it awaits finishes.
    [Fact]
    public void AHeldSequence_IsNotResumedByItsAnimator()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        bool resumed = false;
        async Routine Await()
        {
            actor.Animator.Play(Strike);
            await actor.Animator.UntilFinished();
            resumed = true;
        }

        actor.Beats.Start(Await());
        actor.Holding = true;
        run.Step(6);
        Assert.False(resumed);

        actor.Holding = false;
        run.Step();

        Assert.True(resumed);
    }

    // Every wait on the animator is checked before any routine runs. One replaying the clip hides its finish from no other.
    [Fact]
    public void ARoutineReplayingTheClip_LeavesAnotherToResumeOnTheSameFinish()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        int replayed = 0;
        int other = 0;
        int step = 0;
        async Routine Replay()
        {
            await actor.Animator.UntilFinished();
            actor.Animator.Play(Strike, restart: true);
            replayed = step;
        }

        async Routine Other()
        {
            await actor.Animator.UntilFinished();
            other = step;
        }

        actor.Animator.Play(Strike);
        actor.Beats.Start(Replay());
        actor.Other.Start(Other());
        for (step = 1; step <= 6 && replayed == 0; step++)
        {
            run.Step();
        }

        Assert.True(replayed > 0);
        Assert.Equal(replayed, other);
    }

    // A finish made where the animator doesn't step reaches the routine through its sequence's next step instead.
    [Fact]
    public void AFinishOutsideTheAnimatorsStep_ResumesOnTheSequencesNextStep()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        actor.Fade.Play(FadeIn);
        bool resumed = false;
        async Routine AwaitFade()
        {
            await actor.Fade.UntilFinished();
            resumed = true;
        }

        actor.Beats.Start(AwaitFade());
        run.Step();
        actor.Fade.Finish();
        run.Step();

        Assert.True(resumed);
    }

    // A stopped routine is dropped from the animator it waited on, and a new one waiting there resumes alone.
    [Fact]
    public void AStoppedRoutine_NeverResumes()
    {
        Actor actor = new();
        using SimulationHost run = SceneFixtures.Simulate(actor);
        List<string> resumed = [];
        async Routine Await(string name)
        {
            await actor.Animator.UntilFinished();
            resumed.Add(name);
        }

        actor.Animator.Play(Strike);
        actor.Beats.Start(Await("stopped"));
        run.Step();
        actor.Beats.Stop();
        actor.Beats.Start(Await("started"));
        run.Step(5);

        Assert.Equal(["started"], resumed);
    }

    private static readonly AnimationLibrary Fading = AnimationFixtures.Library(
        [AnimationFixtures.Clip("In", 20, loop: false, [AnimationFixtures.Track(0, AnimationProperty.Channel, (0, [0f], AnimationFixtures.Linear), (20, [1f], AnimationFixtures.Linear))])],
        channels: ["Alpha"]);

    private static AnimationClip FadeIn => Fading.Clips[0];

    // An entity with a sprite animator and an animator, whose sequences step before either unless it holds them.
    internal sealed class Actor : Entity
    {
        internal SpriteAnimator Animator { get; }

        internal Animator Fade { get; }

        internal Sequence Beats { get; }

        internal Sequence Other { get; }

        internal bool Holding { get; set; }

        internal Actor()
            : base(Vector2.Zero)
        {
            SpriteRenderer renderer = Add(new SpriteRenderer(Frame(9)));
            Animator = Add(new SpriteAnimator(renderer));
            Fade = Add(new Animator(Fading));
            Beats = CreateSequence();
            Other = CreateSequence();
        }

        protected internal override void OnStep(in StepContext context)
        {
            if (!Holding)
            {
                Beats.Step();
                Other.Step();
            }
        }
    }
}
