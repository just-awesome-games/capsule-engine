using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Animation.AnimationFixtures;
using static Capsule.Tests.Animation.SpriteAnimatorFixtures;

namespace Capsule.Tests.Animation;

public sealed class AnimatorTests
{
    // Target 1, the library's one part.
    private const int Arm = 1;

    private static readonly float[] Origin = [0f, 0f];

    // A part binds by the name its code gave it, which the scene numbers when another entity already holds it.
    [Fact]
    public void APart_BindsByTheNameItsCodeGaveIt_WhateverNumberTheSceneAdds()
    {
        AnimationLibrary library = Library([Clip("Reach", 1, loop: false, [Track(Arm, AnimationProperty.Position, (0, [4f, 0f], Step))])], parts: ["Arm"]);
        Rig first = new();
        Rig second = new();
        using SimulationHost run = SceneFixtures.Simulate(first, second);

        Animator animator = second.Add(new Animator(library));
        animator.Play(library.Clips[0]);

        Assert.NotEqual("Arm", second.Arm.Name);
        Assert.Equal(new Vector2(4f, 0f), second.Arm.Position);
        Assert.Equal(Vector2.Zero, first.Arm.Position);
    }

    // The search for parts stops beneath an entity with its own animator, whose parts are its own.
    [Fact]
    public void APartBeneathAnotherAnimator_IsMissing()
    {
        AnimationLibrary library = Library([Clip("Reach", 1, loop: false, [Track(Arm, AnimationProperty.Position, (0, [4f, 0f], Step))])], parts: ["Arm"]);
        Rig rig = new();
        Entity inner = new(rig) { Name = "Inner" };
        rig.Arm.Parent = inner;
        inner.Add(new Animator(Library([Clip("Idle", 1, loop: false, [])])));

        InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => rig.Add(new Animator(library)));

        Assert.Contains("\"Arm\"", missing.Message, StringComparison.Ordinal);
    }

    // Two animators may share an entity, but never a property.
    [Fact]
    public void TwoAnimatorsKeyingOneProperty_AreRefused_AndOnesKeyingOthers_AreNot()
    {
        AnimationLibrary reach = Library([Clip("Reach", 1, loop: false, [Track(Arm, AnimationProperty.Position, (0, [4f, 0f], Step))])], parts: ["Arm"]);
        AnimationLibrary turn = Library([Clip("Turn", 1, loop: false, [Track(Arm, AnimationProperty.Rotation, (0, [1f], Step))])], parts: ["Arm"]);
        Rig rig = new();
        rig.Add(new Animator(reach));
        rig.Add(new Animator(turn));

        Assert.Throws<InvalidOperationException>(() => rig.Add(new Animator(reach)));
    }

    [Fact]
    public void AClipOfAnotherLibrary_IsRefused()
    {
        AnimationLibrary library = Library([Clip("Idle", 4, loop: true, [])]);
        AnimationLibrary other = Library([Clip("Idle", 4, loop: true, [])]);
        Animator animator = new Rig().Add(new Animator(library));

        Assert.Throws<ArgumentException>(() => animator.Play(other.Clips[0]));
    }

    // A clip of D ticks finishes on the step that shows tick D, and the next clip played from the awaiting routine shows
    // its first tick on that same step. Chained clips take exactly their durations.
    [Fact]
    public void ChainedClips_EachTakeExactlyTheirDuration()
    {
        AnimationLibrary library = Library([Clip("Rise", 3, loop: false, []), Clip("Fall", 3, loop: false, [])]);
        Rig rig = new();
        Sequence beats = rig.Beats;
        Animator animator = rig.Add(new Animator(library));
        using SimulationHost run = SceneFixtures.Simulate(rig);
        bool done = false;
        async Routine Chain()
        {
            animator.Play(library.Clips[0]);
            await animator.UntilFinished();
            animator.Play(library.Clips[1]);
            await animator.UntilFinished();
            done = true;
        }

        beats.Start(Chain());
        (int Tick, bool Done)[] seen = AfterEachStep(run, 7, () => (animator.Tick, done));

        Assert.Equal([(0, false), (1, false), (2, false), (0, false), (1, false), (2, false), (3, true)], seen);
    }

    // A step at speed reports every event it crosses. A finish reports what it skips, and raises Finished, on the next
    // step, paused or not. A play reports the events of the tick it lands on, the last included.
    [Fact]
    public void EveryCrossedEvent_Reports_WhetherASpedStepAFinishOrAPlayReachedIt()
    {
        AnimationLibrary library = Library([Clip("Swing", 6, loop: false, [], (1, "a"), (2, "b"), (4, "c"), (6, "d"))]);
        Animator sped = new Rig().Add(new Animator(library));
        Animator finishing = new Rig().Add(new Animator(library));
        Animator landing = new Rig().Add(new Animator(library));
        using SimulationHost run = SceneFixtures.Simulate(sped.Entity!, finishing.Entity!, landing.Entity!);
        int finishedCount = 0;
        finishing.Finished += () => finishedCount++;
        sped.Play(library.Clips[0]);
        finishing.Play(library.Clips[0]);
        run.Step();

        sped.Speed = 4f;
        finishing.Paused = true;
        finishing.Finish();
        landing.Play(library.Clips[0], atTick: 6);
        bool raisedInside = finishedCount > 0 || finishing.Reached("a");
        run.Step();

        Assert.True(sped.Reached("a") && sped.Reached("b") && sped.Reached("c") && !sped.Reached("d"));
        Assert.False(raisedInside);
        Assert.True(finishing.Reached("a") && finishing.Reached("b") && finishing.Reached("c") && finishing.Reached("d"));
        Assert.Equal(1, finishedCount);
        Assert.True(landing.Reached("d") && !landing.Reached("c"));
    }

    // Linear keys blend exactly, an eased key follows its curve, a looping clip's last key moves toward its first,
    // reached at the clip's end, and a stepped key holds.
    [Fact]
    public void KeysBlendBetweenEachOther_AlongTheirEase()
    {
        AnimationLibrary library = Library(
            [
                Clip("Linear", 10, loop: false, [Track(0, AnimationProperty.Channel, (0, [0f], Linear), (10, [10f], Linear))]),
                Clip("Eased", 4, loop: false, [Track(0, AnimationProperty.Channel, (0, [0f], Eased(Ease.InOutSine)), (4, [1f], Linear))]),
                Clip("Wrap", 10, loop: true, [Track(0, AnimationProperty.Channel, (0, [0f], Linear), (5, [10f], Linear))]),
                Clip("Held", 10, loop: false, [Track(0, AnimationProperty.Channel, (0, [2f], Step), (5, [10f], Linear))]),
            ],
            channels: ["Glow"]);
        Rig rig = new();
        Animator animator = rig.Add(new Animator(library));
        float glow = float.NaN;
        animator.Bind("Glow", value => glow = value);
        float t = 2f / 5f;

        Assert.Equal(5f, At(library.Clips[0], 5));
        Assert.Equal(Easing.Apply(Ease.InOutSine, 0.25f), At(library.Clips[1], 1));
        Assert.Equal((10f * (1f - t)) + (0f * t), At(library.Clips[2], 7));
        Assert.Equal(2f, At(library.Clips[3], 4));

        float At(AnimationClip clip, int tick)
        {
            animator.Play(clip, tick);
            return glow;
        }
    }

    // Game code may move a property between the animator's writes, and the next key that changes it moves it back. A
    // play writes what its clip keys whatever game code did, and holds what it doesn't key.
    [Fact]
    public void GameCodeMovesAPropertyBetweenKeys_AndAPlayHoldsWhatItsClipDoesNotKey()
    {
        AnimationLibrary library = Library(
            [
                Clip("Step", 10, loop: false, [Track(Arm, AnimationProperty.Position, (0, [0f, 0f], Step), (6, [10f, 0f], Step))]),
                Clip("Hide", 1, loop: false, [Track(Arm, AnimationProperty.Visible, (0, [0f], Step))]),
            ],
            parts: ["Arm"]);
        Rig rig = new();
        Animator animator = rig.Add(new Animator(library));
        using SimulationHost run = SceneFixtures.Simulate(rig);
        animator.Play(library.Clips[0]);
        run.Step(3);
        rig.Arm.Position = new Vector2(3f, 3f);
        run.Step(2);
        Vector2 betweenKeys = rig.Arm.Position;
        run.Step(2);
        Vector2 atTheNextKey = rig.Arm.Position;

        animator.Play(library.Clips[1]);
        rig.Arm.Visible = true;
        animator.Play(library.Clips[1], restart: true);

        Assert.Equal(new Vector2(3f, 3f), betweenKeys);
        Assert.Equal(new Vector2(10f, 0f), atTheNextKey);
        Assert.Equal(new Vector2(10f, 0f), rig.Arm.Position);
        Assert.False(rig.Arm.Visible);
    }

    // Removal writes the rest pose back: the library's own, and what the part showed as the animator bound where it
    // declares none. A channel's setter hears its rest once the entity rejoins a scene.
    [Fact]
    public void Removal_WritesTheRestPoseBack_AndChannelsHearItOnRejoining()
    {
        AnimationLibrary library = Library(
            [
                Clip("Hide", 1, loop: false, [Track(Arm, AnimationProperty.Visible, (0, [0f], Step)), Track(Arm, AnimationProperty.Position, (0, Origin, Step)), Track(0, AnimationProperty.Channel, (0, [1f], Step))]),
                Clip("Wave", 4, loop: true, [Track(Arm, AnimationProperty.Rotation, (0, [1f], Step))]),
            ],
            parts: ["Arm"],
            channels: ["Glow"],
            rest: [(Arm, AnimationProperty.Visible, [1f]), (0, AnimationProperty.Channel, [0.25f])]);
        Rig rig = new();
        rig.Arm.Position = new Vector2(5f, 5f);
        Animator animator = rig.Add(new Animator(library));
        List<float> glow = [];
        animator.Bind("Glow", glow.Add);
        using SimulationHost run = SceneFixtures.Simulate(rig);
        animator.Play(library.Clips[0]);
        run.Step();
        animator.Play(library.Clips[1]);
        run.Step();
        bool heldHidden = !rig.Arm.Visible;

        run.Scene.Remove(rig);
        run.Step();
        float[] heardOut = [.. glow];
        run.Scene.Add(rig);
        run.Step();

        Assert.True(heldHidden);
        Assert.True(rig.Arm.Visible);
        Assert.Equal(new Vector2(5f, 5f), rig.Arm.Position);
        Assert.Equal([0.25f, 1f], heardOut);
        Assert.Equal([0.25f, 1f, 0.25f], glow);

        // A play out of a scene hands the setters its values at once.
        run.Scene.Remove(rig);
        run.Step();
        animator.Play(library.Clips[0]);
        Assert.Equal(1f, glow[^1]);
    }

    // A sprite key plays the part's own sprite animator on the clip's timeline, frame events included, and a play on that
    // sprite animator takes it back until the next sprite key.
    [Fact]
    public void ASpriteKey_PlaysThePartsSpriteAnimatorOnTheClipsTimeline()
    {
        SpriteClip walk = new([Frame(0), Frame(1), Frame(2)], [2, 2, 2], loop: true, [["step"], [], []]);
        AnimationLibrary library = Library(
            [Clip("March", 12, loop: false, [Track(Arm, AnimationProperty.Sprite, (0, [0f], Step), (4, [-1f], Step), (11, [0f], Step))])],
            parts: ["Arm"],
            frames: [Frame(7)],
            spriteClips: [walk]);
        Rig rig = new();
        SpriteRenderer renderer = rig.Arm.Add(new SpriteRenderer(Frame(9)));
        SpriteAnimator sprite = rig.Arm.Add(new SpriteAnimator(renderer));
        Animator animator = rig.Add(new Animator(library));
        using SimulationHost run = SceneFixtures.Simulate(rig);
        animator.Play(library.Clips[0]);
        List<bool> stepped = [];

        Sprite[] shown = AfterEachStep(run, 9, () =>
        {
            stepped.Add(sprite.Reached("step"));
            return renderer.Sprite;
        });
        sprite.Play(SpriteAnimatorFixtures.Land);
        run.Step(2);
        Sprite takenBack = renderer.Sprite;
        run.Step(2);

        Assert.Equal([Frame(7), Frame(7), Frame(7), Frame(7), Frame(0), Frame(0), Frame(1), Frame(1), Frame(2)], shown);
        Assert.Equal([false, false, false, false, true, false, false, false, false], stepped);
        Assert.Equal(Frame(4), takenBack);
        Assert.Equal(Frame(7), renderer.Sprite);

        // An animator leaving its entity hands the sprite back to its own clock.
        rig.Remove(animator);
        Assert.False(sprite.IsDriven);
    }

    [Fact]
    public void ADetachedAnimator_KeepsNothingOfTheClipItPlayed()
    {
        AnimationLibrary library = Library([Clip("Only", 5, loop: false, [], (5, "end"))]);
        Rig rig = new();
        Animator animator = rig.Add(new Animator(library));
        animator.Play(library.Clips[0], atTick: 5);

        rig.Remove(animator);
        Assert.Equal((null, 0, false), (animator.Clip, animator.Tick, animator.IsFinished));

        Rig other = new();
        other.Add(animator);
        using SimulationHost run = SceneFixtures.Simulate(other);
        run.Step();

        Assert.False(animator.Reached("end"));
    }

    // Every frame a driven sprite clip enters reports, at speed one and where a sped step leaves one sprite key for the
    // next. A sprite key the timeline reaches takes the sprite back from a game's play, the same value again included.
    [Fact]
    public void ADrivenSprite_ReportsEveryFrameItEnters_AndEachKeyReachedTakesItBack()
    {
        SpriteClip walk = new([Frame(0), Frame(1), Frame(2)], [1, 1, 1], loop: true, [[], ["mid"], []]);
        AnimationLibrary library = Library(
            [
                Clip("March", 6, loop: false, [Track(Arm, AnimationProperty.Sprite, (0, [-1f], Step), (2, [0f], Step))]),
                Clip("Loop", 3, loop: true, [Track(Arm, AnimationProperty.Sprite, (0, [-1f], Step))]),
            ],
            parts: ["Arm"],
            frames: [Frame(7)],
            spriteClips: [walk]);
        (Rig steady, SpriteAnimator steadySprite) = Rigged(library);
        (Rig sped, SpriteAnimator spedSprite) = Rigged(library);
        (Rig looped, SpriteAnimator loopedSprite) = Rigged(library);
        using SimulationHost run = SceneFixtures.Simulate(steady, sped, looped);
        steady.Get<Animator>().Play(library.Clips[0]);
        sped.Get<Animator>().Play(library.Clips[0]);
        looped.Get<Animator>().Play(library.Clips[1]);
        run.Step();

        sped.Get<Animator>().Speed = 2f;
        loopedSprite.Play(SpriteAnimatorFixtures.Land);
        run.Step();
        (bool Steady, bool Sped, Sprite SpedShows, bool TakenBack) second =
            (steadySprite.Reached("mid"), spedSprite.Reached("mid"), sped.Arm.Get<SpriteRenderer>().Sprite, !loopedSprite.IsDriven);
        run.Step(2);

        Assert.Equal((true, true, Frame(7), true), second);
        Assert.True(loopedSprite.IsDriven);
        Assert.Same(walk, loopedSprite.Clip);
    }

    // A loop reaching its sprite key again lands the clip afresh, however short the loop, however many passes a step
    // laps after a game's play took the sprite, and however long the loop runs.
    [Fact]
    public void ALoopReachingItsSpriteKeyAgain_LandsTheClipAfresh()
    {
        SpriteClip count = new([Frame(0), Frame(1), Frame(2), Frame(3)], [1, 1, 1, 1], loop: true, [["zero"], [], ["two"], []]);
        AnimationLibrary library = Library(
            [
                Clip("Blip", 1, loop: true, [Track(Arm, AnimationProperty.Sprite, (0, [-1f], Step))]),
                Clip("Count", 4, loop: true, [Track(Arm, AnimationProperty.Sprite, (0, [-1f], Step))]),
                Clip("Endless", int.MaxValue, loop: true, [Track(Arm, AnimationProperty.Sprite, (0, [-1f], Step))]),
            ],
            parts: ["Arm"],
            spriteClips: [count]);
        (Rig blip, SpriteAnimator blipSprite) = Rigged(library);
        (Rig lapped, SpriteAnimator lappedSprite) = Rigged(library);
        (Rig endless, SpriteAnimator endlessSprite) = Rigged(library);
        using SimulationHost run = SceneFixtures.Simulate(blip, lapped, endless);
        blip.Get<Animator>().Play(library.Clips[0]);
        lapped.Get<Animator>().Play(library.Clips[1]);
        endless.Get<Animator>().Play(library.Clips[2], atTick: int.MaxValue - 2);
        run.Step();

        lappedSprite.Play(SpriteAnimatorFixtures.Land);
        lapped.Get<Animator>().Speed = 8f;
        endless.Get<Animator>().Speed = 4f;
        run.Step();
        (bool Blip, bool Lapped, int EndlessTick, int EndlessFrame) second =
            (blipSprite.Reached("zero"), lappedSprite.Reached("two"), endless.Get<Animator>().Tick, endlessSprite.FrameIndex);
        run.Step();

        Assert.Equal((true, true, 2, 2), second);
        Assert.True(blipSprite.Reached("zero"));
    }

    private static (Rig Rig, SpriteAnimator Sprite) Rigged(AnimationLibrary library)
    {
        Rig rig = new();
        SpriteAnimator sprite = rig.Arm.Add(new SpriteAnimator(rig.Arm.Add(new SpriteRenderer(Frame(9)))));
        rig.Add(new Animator(library));

        return (rig, sprite);
    }

    // An entity with a part named Arm, and a sequence it steps before its components.
    private sealed class Rig : Entity
    {
        internal Entity Arm { get; }

        internal Sequence Beats { get; }

        internal Rig()
            : base(Vector2.Zero)
        {
            Arm = new Entity(this) { Name = "Arm" };
            Beats = CreateSequence();
        }

        protected internal override void OnStep(in StepContext context) => Beats.Step();
    }
}
