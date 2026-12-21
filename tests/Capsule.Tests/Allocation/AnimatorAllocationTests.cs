using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Animation.AnimationFixtures;

namespace Capsule.Tests.Allocation;

public sealed class AnimatorAllocationTests(ITestOutputHelper output)
{
    // A looping clip blending a part's position and tint and a bound channel, raising an event and driving the part's
    // sprite through a clip, allocates nothing per step, wraps included.
    [Fact]
    public void PlayingAClipThatKeysEveryKindOfTrack_AllocatesNothingPerStep()
    {
        SpriteClip walk = new([SceneFixtures.Frame(0), SceneFixtures.Frame(1)], [2, 2], loop: true, [["step"], []]);
        AnimationLibrary library = Library(
            [
                Clip(
                    "Sway",
                    12,
                    loop: true,
                    [
                        Track(1, AnimationProperty.Position, (0, [0f, 0f], Eased(Ease.InOutSine)), (6, [8f, 2f], Linear)),
                        Track(1, AnimationProperty.Tint, (0, [255f, 255f, 255f, 255f], Linear), (6, [255f, 0f, 0f, 255f], Linear)),
                        Track(1, AnimationProperty.Visible, (0, [1f], Step), (9, [0f], Step)),
                        Track(1, AnimationProperty.Sprite, (0, [-1f], Step), (8, [0f], Step)),
                        Track(0, AnimationProperty.Channel, (0, [0f], Linear), (6, [1f], Linear)),
                    ],
                    (3, "beat")),
            ],
            parts: ["Body"],
            channels: ["Glow"],
            frames: [SceneFixtures.Frame(5)],
            spriteClips: [walk]);
        Entity rig = new SceneFixtures.Holder(Vector2.Zero, new Tag());
        Entity body = new(rig) { Name = "Body" };
        SpriteRenderer renderer = body.Add(new SpriteRenderer(SceneFixtures.Frame(9)));
        body.Add(new SpriteAnimator(renderer));
        Animator animator = rig.Add(new Animator(library));
        float glow = 0f;
        animator.Bind("Glow", value => glow = value);
        using SimulationHost run = SceneFixtures.Simulate(rig);
        animator.Play(library.Clips[0]);

        long bytes = StepMeasurement.Measure(run.Simulation).Sum(static sample => sample.StepBytes);

        StepMeasurement.Report(output, "an animator keying every kind of track on a loop", bytes);
        Assert.InRange(glow, 0f, 1f);
    }

    private sealed class Tag : Component;
}
