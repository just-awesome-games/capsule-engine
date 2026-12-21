using System.Numerics;
using Capsule.Animation;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Animation;

public sealed class AnimationLibraryBuilderTests
{
    // Keys sort by tick whatever order they came in, a hold keeps its value and a key moves on toward the next by its
    // ease, a loop's last key moves toward its first, and a reset hands back the channel's rest.
    [Fact]
    public void ALibraryMadeInCode_PlaysItsKeysAndEvents_AsACompiledOneDoes()
    {
        AnimationLibrary.Builder builder = new AnimationLibrary.Builder().Channel("Glow", rest: 0.5f);
        builder.Clip("Pulse", 8, loop: true)
            .Key("Glow", 4, 2f, Ease.InQuad)
            .Hold("Glow", 0, 1f)
            .Event(4, "Peak");
        AnimationLibrary library = builder.Build();
        Animator animator = new(library);
        float glow = float.NaN;
        animator.Bind("Glow", value => glow = value);
        using SimulationHost run = SceneFixtures.Simulate(new SceneFixtures.Holder(Vector2.Zero, animator));

        animator.Play(library.Clip("Pulse"));
        List<(float Glow, bool Peak)> steps = [];
        for (int step = 0; step < 9; step++)
        {
            run.Step();
            steps.Add((glow, animator.Reached("Peak")));
        }

        animator.Reset();

        Assert.Equal(
            [(1f, false), (1f, false), (1f, false), (1f, false), (2f, true), (1.9375f, false), (1.75f, false), (1.4375f, false), (1f, false)],
            steps);
        Assert.Equal(0.5f, glow);
    }

    // Each mistake throws at the call that makes it, before a library exists to misplay it.
    [Fact]
    public void TheBuilder_RefusesWhatCouldNotPlay_AtTheCallThatWritesIt()
    {
        AnimationLibrary.Builder builder = new AnimationLibrary.Builder().Channel("Glow");
        AnimationClip.Builder once = builder.Clip("Once", 4).Hold("Glow", 0, 0f).Hold("Glow", 4, 1f);
        AnimationClip.Builder loop = builder.Clip("Loop", 4, loop: true).Hold("Glow", 3, 1f);

        Assert.Throws<ArgumentException>(() => once.Hold("Glw", 1, 0f));
        Assert.Throws<ArgumentException>(() => once.Key("Glow", 0, 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => loop.Hold("Glow", 4, 0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => once.Event(5, "Late"));
        Assert.Throws<ArgumentException>(() => builder.Channel("Glow"));
        Assert.Throws<ArgumentException>(() => builder.Clip("Once", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Clip("Instant", 0));
        Assert.Throws<ArgumentException>(() => builder.Build().Clip("Twice"));
    }
}
