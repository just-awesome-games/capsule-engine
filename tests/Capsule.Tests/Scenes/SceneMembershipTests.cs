using System.Numerics;
using Capsule.Input;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Allocation;
using static Capsule.Tests.Scenes.SceneFixtures;

namespace Capsule.Tests.Scenes;

public sealed class SceneMembershipTests
{
    [Fact]
    public void AStartedScene_CannotBeGivenToASecondSimulation()
    {
        SceneFixtures.HookScene scene = new();
        SceneSimulation first = new(scene);

        Run run = new();
        Assert.Throws<InvalidOperationException>(() => new SceneSimulation(scene, run: run));
        Assert.Equal(1, scene.Starts);
        Assert.Same(scene, first.Scene);

        // The refusal leaves the live scene running under its own run.
        Assert.Same(first.Run, scene.Run);
        Assert.False(run.SceneStarted);
        scene.Add(new SceneFixtures.Recorder("late", []));
        first.Step(SceneFixtures.Step());
    }

    [Fact]
    public void AnEntityAlreadyInAScene_CannotBeAddedTwice()
    {
        SceneFixtures.Drifter drifter = new();
        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(), drifter);

        Assert.Throws<InvalidOperationException>(() => simulation.Scene.Add(drifter));

        // An add queued in one scene is refused by another until it lands, and the first scene still holds it.
        SceneFixtures.Drifter queued = new();
        SceneFixtures.HookScene other = new();
        Exception? refusal = null;
        using SceneSimulation first = new(new SceneFixtures.HookScene(step: (Scene scene, in StepContext _) =>
        {
            scene.Add(queued);
            refusal = Record.Exception(() => other.Add(queued));
        }));
        first.Step(Step());

        Assert.Contains("queued to join the HookScene", Assert.IsType<InvalidOperationException>(refusal).Message);
        Assert.Same(first.Scene, queued.SceneOrNull);
    }

    [Fact]
    public void ARemovalHook_ReachesTheSceneItLeaves_ThatNoLongerHoldsIt_EvenAfterANestedLeave()
    {
        SceneFixtures.Leaver leaver = new();
        SceneFixtures.RecordingComponent part = new("part", [], default);
        leaver.Add(part);
        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(), leaver);
        Scene? held = null;
        Scene? reached = null;
        Run? run = null;
        Run? partRun = null;
        int leaves = 0;
        leaver.OnLeave = () =>
        {
            // The first hook adds it back and removes it again, and reads the scene after that nested leave.
            if (leaves++ > 0)
            {
                return;
            }

            simulation.Scene.Add(leaver);
            simulation.Scene.Remove(leaver);
            held = leaver.SceneOrNull;
            reached = leaver.Scene;
            run = leaver.Run;
            partRun = part.Run;
        };

        simulation.Scene.Remove(leaver);

        Assert.Null(held);
        Assert.Same(simulation.Scene, reached);
        Assert.Same(simulation.Run, run);
        Assert.Same(simulation.Run, partRun);
        Assert.Throws<InvalidOperationException>(() => leaver.Scene);
    }

    // Indexed by value, one twin would be read as the other already queued or held.
    [Fact]
    public void MembershipIsReferenceIdentity_NeverAnEntityEqualsOverride()
    {
        List<string> log = [];
        SceneFixtures.Twin first = new("first", log);
        SceneFixtures.Twin second = new("second", log);
        SceneFixtures.HookScene scene = new(step: (Scene joined, in StepContext _) =>
        {
            joined.Add(first);
            joined.Add(second);
        });

        using SceneSimulation simulation = new(scene);
        simulation.Step(SceneFixtures.Step());

        Assert.Equal(2, scene.Entities.Length);
        Assert.Same(first, scene.Entities[0]);
        Assert.Same(second, scene.Entities[1]);

        scene.Remove(second);

        Assert.Same(first, Assert.Single(scene.Entities.ToArray()));
        Assert.Same(scene, first.Scene);
        Assert.Equal(["second-"], log);
    }

    // A removal during a step lands at the drain. Until then the entity and its subtree stay in the
    // scene and read the removal as pending. So does an entity still queued to join: one parented
    // beneath the removed root, and the child of a root added and removed in the same step.
    [Fact]
    public void ARemovalDuringAStep_IsPendingForTheSubtreeUntilTheStepEnds()
    {
        SceneFixtures.Drifter root = new();
        SceneFixtures.Drifter child = new() { Parent = root };
        SceneFixtures.Drifter latecomer = new();
        SceneFixtures.Drifter queuedRoot = new();
        SceneFixtures.Drifter queuedChild = new() { Parent = queuedRoot };
        bool removing = false;
        List<(bool Root, bool Child, Scene? ChildScene)> during = [];
        List<bool> queued = [];
        SceneFixtures.HookScene scene = new(step: (Scene stepping, in StepContext _) =>
        {
            if (removing)
            {
                stepping.Remove(root);
                during.Add((root.IsRemovalPending, child.IsRemovalPending, child.SceneOrNull));

                latecomer.Parent = root;
                stepping.Add(queuedRoot);
                stepping.Remove(queuedRoot);
                queued.Add(latecomer.IsRemovalPending);
                queued.Add(queuedChild.IsRemovalPending);
            }
        });
        scene.Add(root);
        using SceneSimulation simulation = new(scene);
        Assert.False(root.IsRemovalPending);

        removing = true;
        simulation.Step(SceneFixtures.Step());

        Assert.Equal([(true, true, scene)], during);
        Assert.Equal([true, true], queued);
        Assert.Null(queuedChild.SceneOrNull);
        Assert.False(queuedChild.IsRemovalPending);
        Assert.False(root.IsRemovalPending);
        Assert.False(child.IsRemovalPending);
        Assert.Null(child.SceneOrNull);

        scene.Add(root);

        Assert.Same(scene, child.SceneOrNull);
        Assert.False(child.IsRemovalPending);
    }

    [Fact]
    public void TwoRunsWithTheSameInput_EndInIdenticalEntityPositionsAndSprites()
    {
        using SceneSimulation first = new(StageWorkload.Compose(StageWorkload.Build()));
        using SceneSimulation second = new(StageWorkload.Compose(StageWorkload.Build()));

        InputState input1 = new(new ActionBindings());
        InputState input2 = new(new ActionBindings());

        const int Steps = 120;
        for (int step = 0; step < Steps; step++)
        {
            input1.Advance(DeviceSnapshot.Empty);
            input2.Advance(DeviceSnapshot.Empty);

            StepContext context = new(StepMeasurement.StepSeconds, input1, step);
            first.Step(context);
            context = new(StepMeasurement.StepSeconds, input2, step);
            second.Step(context);

            Entity[] entities1 = first.Scene.Entities.ToArray();
            Entity[] entities2 = second.Scene.Entities.ToArray();

            Assert.Equal(entities1.Length, entities2.Length);

            for (int i = 0; i < entities1.Length; i++)
            {
                Assert.Equal(entities1[i].Position, entities2[i].Position);
                Assert.Equal(entities1[i].PreviousTransform.Position, entities2[i].PreviousTransform.Position);
            }

            ReadOnlySpan<SpriteIntent> sprites1 = first.View.Sprites;
            ReadOnlySpan<SpriteIntent> sprites2 = second.View.Sprites;

            Assert.Equal(sprites1.Length, sprites2.Length);
            for (int i = 0; i < sprites1.Length; i++)
            {
                Assert.Equal(sprites1[i], sprites2[i]);
            }
        }
    }
}
