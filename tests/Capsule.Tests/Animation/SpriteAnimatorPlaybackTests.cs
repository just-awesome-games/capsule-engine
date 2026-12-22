using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Animation.SpriteAnimatorFixtures;

namespace Capsule.Tests.Animation;

public sealed class SpriteAnimatorPlaybackTests
{
    [Fact]
    public void PlayingDrawsTheFirstFrameBeforeAnyStepRuns()
    {
        SpriteRenderer renderer = new(Frame(9));
        SpriteAnimator animator = new(renderer);

        animator.Play(Walk);

        Assert.Equal(Frame(0), renderer.Sprite);
        Assert.Equal(Frame(0), animator.Frame);
        Assert.Equal(0, animator.FrameIndex);
        Assert.Same(Walk, animator.Clip);
    }

    // Layers drawn over the renderer show its frame on every step, never one behind it.
    [Fact]
    public void EveryLayer_HoldsTheFrameTheAnimatorWritesIntoTheRenderer()
    {
        SpriteRenderer body = new(Frame(9));
        SpriteRenderer hat = new(Frame(3));
        SpriteRenderer scarf = new(Frame(4));
        SpriteAnimator animator = new(body, hat, scarf);
        using SimulationHost run = Stepped(body, hat, scarf, animator);

        Assert.All([hat, scarf], layer => Assert.Equal(Frame(9), layer.Sprite));

        animator.Play(Walk);
        for (int step = 0; step < 4; step++)
        {
            run.Step();
            Assert.All([body, hat, scarf], layer => Assert.Equal(animator.Frame, layer.Sprite));
        }

        Assert.Equal(Frame(1), hat.Sprite);
    }

    [Fact]
    public void AnAnimatorWithNothingToPlayLeavesTheRenderersOwnFrameAlone()
    {
        (SpriteRenderer renderer, SpriteAnimator animator, SimulationHost run) = Animating();

        run.Step(5);

        Assert.Null(animator.Clip);
        Assert.Equal(Frame(9), renderer.Sprite);
        Assert.Equal(Frame(9), animator.Frame);
    }

    // An animator that advanced on the step its clip started would retire this one-tick first frame
    // before a frame view held it. Wherever the Play came from, the hold counts from its tick. A pooled
    // entity played by another's step before it joins the scene counts from the tick it joins.
    [Theory]
    [InlineData(PlaySite.EntityStart)]
    [InlineData(PlaySite.EntityStep)]
    [InlineData(PlaySite.ComponentAfterTheAnimator)]
    [InlineData(PlaySite.BeforeJoiningMidStep)]
    public void AClipPlayedFromAnywhereDrawsItsFirstFrameForItsOwnTicks(PlaySite site)
    {
        Animated entity = site switch
        {
            PlaySite.EntityStart => new Animated(onStart: Blink),
            PlaySite.EntityStep => new Animated(onStep: Blink),
            _ => new Animated(),
        };

        if (site == PlaySite.ComponentAfterTheAnimator)
        {
            entity.Add(new Driver(() => entity.Animator.Play(Blink)));
        }

        SimulationHost run = site == PlaySite.BeforeJoiningMidStep ? SceneFixtures.Simulate(new Spawner(entity)) : SceneFixtures.Simulate(entity);

        Assert.Equal([Frame(5), Frame(6), Frame(6), Frame(6), Frame(6)], DrawnOver(run, 5));
    }

    // A finished clip holds its last frame and is still the clip playing. The state that started
    // it may keep asking for it. Re-triggering it is restart.
    [Fact]
    public void AFinishedClipIsStillPlaying_AndRestartReplaysIt()
    {
        (SpriteRenderer renderer, SpriteAnimator animator, SimulationHost run) = Animating();
        animator.Play(Land);
        run.Step(3);
        Assert.True(animator.IsFinished);

        animator.Play(Land);

        Assert.True(animator.IsFinished);
        Assert.Equal(Frame(4), renderer.Sprite);

        animator.Play(Land, restart: true);

        Assert.False(animator.IsFinished);
        Assert.Equal(0, animator.FrameIndex);
        Assert.Equal(Frame(3), renderer.Sprite);
    }

    // A one-shot effect leaves through the ordinary removal. Its last frame draws for its own ticks, the
    // pool takes it back, and the rewind replays the clip on its next life with no second Play.
    [Fact]
    public void AnAnimatorThatRemovesItsEntity_LeavesWhenTheClipFinishesAndReplaysItWhenReused()
    {
        EntityPool<Animated> pool = new(
            () =>
            {
                Animated effect = new() { Animator = { RemovesEntityWhenFinished = true } };
                effect.Animator.Play(Land);
                return effect;
            },
            capacity: 1);
        Animated first = pool.Take();
        SimulationHost run = SceneFixtures.Simulate(first);
        Scene scene = run.Simulation.Scene;

        Assert.Equal([Frame(3), Frame(4)], DrawnOver(run, 2));

        run.Step();

        Assert.Empty(run.Simulation.View.Sprites.ToArray());
        Assert.Empty(scene.Entities.ToArray());
        Assert.Equal(1, pool.Available);

        scene.Add(pool.Take());

        Assert.Equal([Frame(3), Frame(4)], DrawnOver(run, 2));
        Assert.Same(first, scene.Entities[0]);
    }

    // The point of playing a variant at the animator's own tick: the cursor is reproduced. The
    // variant continues on the frame and the part-spent tick the outgoing clip stood on.
    [Fact]
    public void PlayingAVariantAtTheAnimatorsTickKeepsTheFrameAndTheTicksAlreadySpentOnIt()
    {
        (SpriteRenderer renderer, SpriteAnimator animator, SimulationHost run) = Animating();
        animator.Play(Walk);
        run.Step(4);
        Assert.Equal(1, animator.FrameIndex);

        animator.Play(WalkArmed, atTick: animator.Tick);

        Assert.Same(WalkArmed, animator.Clip);
        Assert.Equal(1, animator.FrameIndex);
        Assert.Equal(Frame(11), renderer.Sprite);

        // The step the variant was played for spends nothing. Frame 1 was already one tick into its
        // two, and the step after retires it.
        run.Step(2);

        Assert.Equal(2, animator.FrameIndex);
        Assert.Equal(Frame(12), renderer.Sprite);
    }

    // The variant comes from a component the entity attached after the animator. The animator
    // has already stepped and written its own frame this tick. The variant must still be drawn.
    [Fact]
    public void PlayingAVariantDrawsItOnTheStepItIsAskedFor()
    {
        Animated entity = new(onStart: Walk);
        entity.Add(new Variant(entity.Animator, WalkArmed, onTick: 2));
        SimulationHost run = SceneFixtures.Simulate(entity);

        Assert.Equal(
            [Frame(0), Frame(0), Frame(11), Frame(11), Frame(12)],
            DrawnOver(run, 5));
    }

    // Each clip's frames hold for their own ticks across the swap.
    [Fact]
    public void AChainedClip_PlaysFromItsFirstFrame_OnTheStepTheFirstFinishes()
    {
        (_, SpriteAnimator animator, SimulationHost run) = Animating();

        animator.Play(Land, then: Walk);

        Assert.Equal([Frame(3), Frame(4), Frame(0), Frame(0), Frame(1)], DrawnOver(run, 5));
        Assert.Same(Walk, animator.Clip);
    }

    // Playing the clip already playing changes nothing else, but still drops its follow-up.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherPlay_ReplacesTheChainedClip(bool sameClip)
    {
        (_, SpriteAnimator animator, SimulationHost run) = Animating();
        SpriteClip next = sameClip ? Land : Shoot;

        animator.Play(Land, then: Walk);
        animator.Play(next);
        run.Step(10);

        Assert.Same(next, animator.Clip);
        Assert.True(animator.IsFinished);
    }

    [Fact]
    public void ChainingAfterALoopingClip_Throws()
    {
        SpriteAnimator animator = new(new SpriteRenderer(Frame(9)));

        Assert.Throws<ArgumentException>(() => animator.Play(Walk, then: Land));
    }

    // Land swaps to Shoot on step 3. Shoot's frames hold four ticks and one, and it finishes on step 8, once.
    [Fact]
    public void Finished_IsRaisedOnce_OnTheStepTheLastClipOfAChainFinishes()
    {
        (_, SpriteAnimator animator, SimulationHost run) = Animating();
        int raised = 0;
        animator.Finished += () => raised++;

        animator.Play(Land, then: Shoot);

        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 1, 1, 1], AfterEachStep(run, 10, () => raised));
    }

    [Fact]
    public void APlayThatLandsFinished_RaisesNoFinished()
    {
        (_, SpriteAnimator animator, SimulationHost run) = Animating();
        bool raised = false;
        animator.Finished += () => raised = true;

        animator.Play(Land, atTick: 2);
        run.Step(3);

        Assert.True(animator.IsFinished);
        Assert.False(raised);
    }

    [Fact]
    public void AFinishedHandlerThatPlaysAnotherClip_KeepsAnEntityThatRemovesItselfWhenFinished()
    {
        Animated effect = new(onStart: Land) { Animator = { RemovesEntityWhenFinished = true } };
        effect.Animator.Finished += () => effect.Animator.Play(Walk);
        SimulationHost run = SceneFixtures.Simulate(effect);

        run.Step(4);

        Assert.Same(effect, Assert.Single(run.Simulation.Scene.Entities.ToArray()));
        Assert.Same(Walk, effect.Animator.Clip);
    }

    // An animator's clip drove the sprite to its last tick. The finish takes it back and still owes the removal.
    [Fact]
    public void FinishingADrivenClipThatHasFinished_RemovesAnEntityThatRemovesItselfWhenFinished()
    {
        AnimationLibrary library = AnimationFixtures.Library(
            [AnimationFixtures.Clip("Only", 30, loop: false, [AnimationFixtures.Track(1, AnimationProperty.Sprite, (0, [-1f], AnimationFixtures.Step))])],
            parts: ["Effect"],
            spriteClips: [Land]);
        SceneFixtures.Drifter rig = new();
        Animated effect = new() { Name = "Effect", Parent = rig, Animator = { RemovesEntityWhenFinished = true } };
        rig.Add(new Animator(library)).Play(library.Clips[0]);
        using SimulationHost run = SceneFixtures.Simulate(rig);
        run.Step(6);
        Assert.True(effect.Animator is { IsFinished: true, IsDriven: true });

        effect.Animator.Finish();
        run.Step(2);

        Assert.Null(effect.SceneOrNull);
    }

    // Plays Blink on an entity out of the scene and adds it, on its own first step.
    private sealed class Spawner(Animated spawned) : Entity(System.Numerics.Vector2.Zero)
    {
        private bool _spawned;

        protected internal override void OnStep(in StepContext context)
        {
            if (_spawned)
            {
                return;
            }

            _spawned = true;
            spawned.Animator.Play(Blink);
            Scene.Add(spawned);
        }
    }
}
