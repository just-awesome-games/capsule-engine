using System.Numerics;
using Capsule.Rendering;
using Capsule.Runtime.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.UI;
using static Capsule.Tests.Scenes.EntityHierarchyFixtures;

namespace Capsule.Tests.UI;

// A screen entity under a plain entity stands at that entity's origin, and draws in whatever space the tree's root does.
public sealed class WorldPlacedTests
{
    // The tree draws world intent a whole number of units from the point it stands on. A pixel-perfect frame then carries
    // it with that point on every frame between two steps, however the view scrolls under both. Standing still, it moves
    // with the background. An odd width centred on the point sits a whole unit left of the half, as a floored half places
    // it.
    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.3f, -0.45f)]
    public void ATreeUnderAWorldEntity_StaysWholePixelsFromItOnEveryFrameBetweenSteps(float x, float y)
    {
        const float scale = 3f;
        SceneFixtures.Drifter target = new(new Vector2(40.2f, 60.7f), new Vector2(x, y));
        ScreenEntity prompt = new(Anchor.Bottom, Vector2.Zero) { Parent = target };
        prompt.Add(new SpriteRenderer(SceneFixtures.Frame(11, 6)));
        Scene scene = new SceneFixtures.HookScene(SceneFixtures.Opens(SceneFixtures.Viewport / 2f));
        scene.Add(target);

        using SimulationHost run = new(scene);
        run.Step(3);

        FrameView view = run.Simulation.View;
        Assert.Empty(view.ScreenSprites.ToArray());
        SpriteIntent drawn = Assert.Single(view.Sprites.ToArray());

        // The view's corner moves a fraction of a pixel's worth of units across the step.
        Vector2 from = new(0.37f, 0.11f);
        Vector2 to = new(1.71f, 0.58f);
        for (float alpha = 0f; alpha <= 1f; alpha += 0.125f)
        {
            Vector2 point = Between(target.PreviousWorld.Position, target.WorldPosition, alpha);

            Assert.Equal(new Vector2(-5f, -6f) * scale, Between(drawn.PreviousPosition, drawn.Position, alpha) - point);
        }

        Vector2 Between(Vector2 previous, Vector2 current, float alpha) =>
            PixelGrid.Pixels(StepInterpolation.Interpolate(from, to, alpha), StepInterpolation.Interpolate(previous, current, alpha), scale);
    }

    // On the screen layer the canvas snaps every renderer, and the layout keeps its fractions.
    // An odd extent centres on a half unit, which a snap to whole units rounds one way or the other. Where the actor
    // stands takes no part in it, or a plate would jump a unit as its actor walks.
    [Fact]
    public void AnOddPlateCentredOnAWalkingActor_KeepsItsPlaceOnTheActor()
    {
        SceneFixtures.Drifter actor = new(new Vector2(2.3f, 40.7f), new Vector2(0.37f, 0.11f));
        ScreenEntity plate = new(Anchor.Center, Vector2.Zero) { Parent = actor, Size = new Vector2(5f, 3f) };
        Scene scene = new();
        scene.Add(actor);

        using SimulationHost run = new(scene);
        for (int step = 0; step < 200; step++)
        {
            run.Step();

            Assert.Equal(new Vector2(-2f, -1f), plate.SpaceOrigin);
            Assert.Equal(new Vector2(-2f, -1f), plate.PreviousSpaceOrigin);
        }
    }

    [Fact]
    public void ATreeUnderAPlainEntityInAScreenTree_StandsAtThatEntitysPointOnTheCanvas()
    {
        ScreenEntity root = new(Anchor.TopLeft, new Vector2(10f, 4f));
        Node point = new(new Vector2(3.5f, 2f)) { Parent = root };
        ScreenEntity laid = new(Anchor.BottomRight, Vector2.Zero) { Parent = point };
        laid.Add(new SpriteRenderer(SceneFixtures.Frame(8, 8)));

        using SimulationHost run = SceneFixtures.Simulate(new Run { Canvas = new Vector2(100f, 50f) }, root);
        run.Step();

        Assert.Equal(new Vector2(5.5f, -2f), Assert.Single(run.Simulation.View.ScreenSprites.ToArray()).Position);
    }

    // A point has nothing to span, and only the screen layer clips.
    [Fact]
    public void ASpanningAnchorOrAClip_IsRefusedWhereTheTreeStandsAtAPoint()
    {
        Node point = new(Vector2.Zero);
        ScreenEntity laid = new(Anchor.Bottom, Vector2.Zero) { Parent = point };
        ScreenEntity clipped = new(Anchor.TopLeft, Vector2.Zero);
        clipped.Add(new ClipRect());

        Assert.Throws<InvalidOperationException>(() => laid.Anchor = Anchor.BottomWide);
        Assert.Throws<InvalidOperationException>(() => new ScreenEntity(Anchor.Fill, Vector2.Zero) { Parent = point });
        Assert.Throws<InvalidOperationException>(() => laid.Add(new ClipRect()));
        Assert.Throws<InvalidOperationException>(() => clipped.Parent = laid);
    }

    // A branch leaving a screen tree for the world, by its parent or by a scene, takes no clip or scroll with it.
    [Fact]
    public void AClipOrAScrollContainer_IsRefusedWhereABranchLeavesTheScreenForTheWorld()
    {
        ScreenEntity root = new(Anchor.TopLeft, Vector2.Zero);
        Node branch = new(Vector2.Zero) { Parent = root };
        new ScreenEntity(Anchor.TopLeft, Vector2.Zero) { Parent = branch }.Add(new ClipRect());
        ScrollContainer scroll = new(Anchor.TopLeft, Vector2.Zero);
        scroll.Remove(scroll.Get<ClipRect>());

        Assert.Throws<InvalidOperationException>(() => branch.Parent = null);
        Assert.Throws<InvalidOperationException>(() => scroll.Parent = new Node(Vector2.Zero));

        Node ground = new(Vector2.Zero);
        using SimulationHost run = SceneFixtures.Simulate(new Run(), root, ground);
        Assert.Throws<InvalidOperationException>(() => branch.Parent = null);
        run.Simulation.Scene.Remove(branch);
        Assert.Throws<InvalidOperationException>(() => run.Simulation.Scene.Add(branch));
        Assert.Throws<InvalidOperationException>(() => branch.Parent = ground);
    }
}
