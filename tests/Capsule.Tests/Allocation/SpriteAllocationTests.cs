using System.Numerics;
using Capsule.Animation;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Rendering;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Allocation;

public sealed class SpriteAllocationTests
{
    // A looping attack at a fractional speed: events raised and polled, and a box that enters, exits
    // and re-registers on every pass.
    [Fact]
    public void AnAnimatorRaisingEventsAndTogglingABox_AllocatesNothingOnceWarm()
    {
        SpriteBoxTests.Fighter fighter = new();
        SimulationHost run = SceneFixtures.Simulate(fighter, SpriteBoxTests.Target.InReach());
        BoxCollider2D box = fighter.Renderer.Box("hurt");
        box.Detects = new("enemy");
        box.ReportsContacts = true;
        int contacts = 0;
        box.ContactEntered += _ => contacts++;

        Sprite bare = SpriteBoxTests.Frame(2, null);
        Sprite hitting = SpriteBoxTests.Frame(0, new SpriteMarks(boxes: [new("hurt", Rect.FromEdges(0f, 0f, 8f, 8f))]));
        fighter.Animator.Speed = 1.5f;
        fighter.Animator.Play(new SpriteClip([bare, hitting, bare], [2, 2, 3], loop: true, [["windup"], ["swing", "hit"], []]));

        int reached = 0;
        long bytes = StepMeasurement.Bytes(
            _ =>
            {
                run.Step();
                reached += fighter.Animator.Reached("hit") ? 1 : 0;
            },
            warmup: 100,
            measured: 1000);

        Assert.Equal(0, bytes);
        Assert.True(reached > 0 && contacts > 0);
    }

    // A Play reports into the buffer the next step makes readable, and the two buffers alternate.
    [Fact]
    public void APlayReportingAnEventOnEitherBuffer_AllocatesNothingAfterConstruction()
    {
        SpriteBoxTests.Fighter fighter = new();
        SimulationHost run = SceneFixtures.Simulate(fighter, SpriteBoxTests.Target.InReach());
        Sprite bare = SpriteBoxTests.Frame(2, null);
        SpriteClip silent = new([bare, bare], [1, 1], loop: true);
        SpriteClip loud = new([bare, bare], [1, 1], loop: true, [["a"], ["b"]]);
        // Silent plays warm both buffers. The measured plays report.
        long bytes = StepMeasurement.Bytes(
            play =>
            {
                fighter.Animator.Play(play < 4 ? silent : loud, restart: true);
                run.Step();
            },
            warmup: 4,
            measured: 4);

        Assert.Equal(0, bytes);
    }

    // A renderer that changes its look as it plays swaps one variant for another, each built ahead, and
    // drops back to its own frame between them.
    [Fact]
    public void ARendererSwappingBetweenVariantsAndNone_AllocatesNothingAfterTheFirst()
    {
        Sprite held = SceneFixtures.Frame(0);
        SpriteVariant?[] looks = [new([held], [SceneFixtures.Frame(1)]), null, new([held], [SceneFixtures.Frame(2)])];
        SpriteRenderer renderer = new(held);

        long bytes = StepMeasurement.Bytes(swap => renderer.Variant = looks[swap % 3], warmup: 1, measured: 9);

        Assert.Equal(0, bytes);
        Assert.Same(looks[0], renderer.Variant);
    }

    // A gauge writes its fill every step, from each edge in turn, and draws the cut frame.
    [Fact]
    public void AFillWrittenAndDrawnEveryStep_AllocatesNothingOnceWarm()
    {
        SpriteRenderer renderer = new(SceneFixtures.Frame(16, 8));
        EntityHierarchyFixtures.Node gauge = new(Vector2.Zero);
        gauge.Add(renderer);
        SimulationHost run = SceneFixtures.Simulate(gauge);

        long bytes = StepMeasurement.Bytes(
            step =>
            {
                renderer.FillOrigin = (FillOrigin)(step % 6);
                renderer.FillAmount = step % 10 / 10f;
                run.Step();
                _ = run.Simulation.View;
            },
            warmup: 10,
            measured: 100);

        Assert.Equal(0, bytes);
    }
}
