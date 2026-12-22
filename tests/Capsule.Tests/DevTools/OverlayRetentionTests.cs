using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using static Capsule.Tests.DevTools.PanelFixtures;

namespace Capsule.Tests.DevTools;

// What the overlay holds of a scene the run has left, which is nothing. Reachability is asked of the
// scene itself, as SceneTransitionRetentionTests asks it.
public sealed class OverlayRetentionTests
{
    // The overlay closes over an entity's panel whose command it ran, and the run then leaves the scene
    // by itself. The page, the panel's rows and the pointer all named that scene.
    [Fact]
    public void AnOverlayClosedOverAPanelItRanACommandFrom_HoldsNothingOfTheSceneTheRunLeaves()
    {
        using OverlayRig rig = new(CreateHost());

        Reachability.AssertReleased(RunCommandThenLeave(rig));
    }

    // The scene left and its entities. Nothing on this stack outlives the call to keep them alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] RunCommandThenLeave(OverlayRig rig)
    {
        Scene scene = rig.Host.Scene;
        WeakReference[] left = [new(scene), .. scene.Entities.ToArray().Select(static entity => new WeakReference(entity))];
        rig.OpenEntityPanel("Lone");
        rig.SelectRow("[x] Visible");
        rig.Press(Key.Grave);

        rig.Host.Run.RequestScene<OtherScene>();
        rig.Frame();

        Assert.IsType<OtherScene>(rig.Host.Scene);

        return left;
    }

    // A held run steps, and its debug draws carry the entities that drew them. Load then leaves the scene
    // with the run still held. No later step replaces those draws before the boundary collects.
    [Fact]
    public void AnOverlayHoldingTheRunOverItsDebugDraws_HoldsNothingOfTheSceneItLoadsAway()
    {
        // Built by the factory, since a host handed the first scene keeps it.
        SceneHost host = new(
            SceneTransition.ToScene(typeof(Marked), null),
            static (in SceneTransition target) => target.SceneType == typeof(Marked) ? new Marked() : new OtherScene(),
            new Run(new RandomSource(42), stepHertz: 10));
        using OverlayRig rig = new(host);

        Reachability.AssertReleased(StepThenLoad(rig));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] StepThenLoad(OverlayRig rig)
    {
        Scene scene = rig.Host.Scene;
        WeakReference[] left = [new(scene), .. scene.Entities.ToArray().Select(static entity => new WeakReference(entity))];
        rig.Open();
        rig.Press(Key.Right);

        rig.Overlay.Load(SceneTransition.ToScene(typeof(OtherScene), null));

        Assert.IsType<OtherScene>(rig.Host.Scene);
        Assert.True(rig.Overlay.IsOpen);

        return left;
    }

    private sealed class Marked : Scene
    {
        internal Marked() => Add(new Marker());
    }

    private sealed class Marker : Entity
    {
        protected internal override void OnDebugDraw()
        {
            DebugDraw.Line("marker", Vector2.Zero, Vector2.One);
            DebugDraw.Text("marker", Vector2.Zero, "marked");
        }
    }
}
