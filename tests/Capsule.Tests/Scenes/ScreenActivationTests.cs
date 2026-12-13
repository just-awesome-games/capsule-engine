using System.Numerics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Scenes;

public sealed class ScreenActivationTests
{
    [Fact]
    public void AChildWatchesTheSettledLayerThroughItsRootFactorAndOffset()
    {
        EntityHierarchyFixtures.Node root = new(Vector2.Zero) { ScrollFactor = new Vector2(0.5f, 1f) };
        Entity child = new(root, new Vector2(50f, 0f));
        VisibleOnScreenNotifier2D seen = child.Add(new VisibleOnScreenNotifier2D());
        using SimulationHost run = Open(root);
        Camera camera = run.Scene.Camera;
        camera.ScrollCenter = Vector2.Zero;
        camera.ShakeMovesVisibleRegion = false;
        camera.Shake(1f, 0.25f);
        camera.Teleport(new Vector2(100f, 0f));
        Assert.True(camera.GetVisibleRegion(root.ScrollFactor).IsEmpty);
        run.Step();
        Assert.True(seen.IsOnScreen);
        root.ScrollOffset = new Vector2(5f, 0f);
        run.Step();
        Assert.False(seen.IsOnScreen);
        Assert.Equal(new Vector2(45f, 0f), camera.GetVisibleRegion(root.ScrollFactor, root.ScrollOffset).Center);
        root.ScrollOffset = Vector2.Zero;
        run.Step();
        Assert.True(seen.IsOnScreen);
        child.Parent = null;
        run.Step();
        Assert.False(seen.IsOnScreen);
    }

    [Fact]
    public void AnOffScreenHoldWakesAfterSettlementAndRespectsPauseAndExplicitChildModes()
    {
        int steps = 0;
        int inherited = 0;
        int independent = 0;
        SceneFixtures.Watcher owner = new(_ => steps++) { Position = new Vector2(20f, 0f) };
        _ = new SceneFixtures.Watcher(_ => inherited++) { Parent = owner };
        _ = new SceneFixtures.Watcher(_ => independent++) { Parent = owner, StepMode = StepMode.Always };
        VisibleOnScreenNotifier2D watch = owner.Add(new VisibleOnScreenNotifier2D { PauseWhenOffScreen = true });
        using SimulationHost run = Open(owner);
        run.Step(2);
        Assert.Equal((0, 0, 2), (steps, inherited, independent));

        run.Scene.Paused = true;
        owner.Position = Vector2.Zero;
        run.Step();
        Assert.False(watch.IsOnScreen);
        run.Scene.Paused = false;
        run.Step();
        Assert.True(watch.IsOnScreen);
        Assert.Equal(0, steps);
        run.Step();
        Assert.Equal((1, 1, 5), (steps, inherited, independent));

        owner.Position = new Vector2(20f, 0f);
        run.Step(2);
        Assert.Equal(2, steps);
        owner.Remove(watch);
        run.Step();
        Assert.Equal(3, steps);
    }

    [Fact]
    public void AnyWatchedRectCanWakeAnEntityAndDetachingTheVisibleOneLetsItSleep()
    {
        int steps = 0;
        SceneFixtures.Watcher owner = new(_ => steps++);
        owner.Add(new VisibleOnScreenNotifier2D { PauseWhenOffScreen = true, Rect = new Rect(20f, 0f, 1f, 1f) });
        VisibleOnScreenNotifier2D near = owner.Add(new VisibleOnScreenNotifier2D { PauseWhenOffScreen = true });
        using SimulationHost run = Open(owner);
        run.Step(2);
        Assert.Equal(1, steps);
        owner.Remove(near);
        run.Step();
        Assert.Equal(1, steps);
        owner.Add(near);
        run.Step(2);
        Assert.Equal(2, steps);
    }

    private static SimulationHost Open(Entity root) =>
        new(SceneFixtures.Simulation(new SceneFixtures.HookScene(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(10f))), root));
}
