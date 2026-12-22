using System.Numerics;
using Capsule.Input;
using Capsule.Physics;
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

    // Every add lands ahead of the next removal, whichever hook asked. What a removal hook adds and removes again
    // leaves in the drain, and what it parents under a root still to leave goes with that root.
    [Fact]
    public void WhatARemovalHookAdds_LandsBeforeTheNextRemoval()
    {
        Drifter spark = new();
        Drifter leavingLater = new();
        Drifter orphan = new();
        Leaver leaver = new();
        leaver.OnLeave = () =>
        {
            leaver.Scene.Add(spark);
            leaver.Scene.Remove(spark);
            orphan.Parent = leavingLater;
        };
        using SceneSimulation simulation = Simulation(RemovingOnTheFirstStep(leaver, leavingLater), leaver, leavingLater);

        simulation.Step(Step());

        Assert.Null(spark.SceneOrNull);
        Assert.Null(orphan.SceneOrNull);
        Assert.Empty(simulation.Scene.Entities.ToArray());
    }

    // An ancestor's removal returns the entity to its pool, and a hook takes it again in the same drain. The removal
    // asked of its earlier life leaves the new one alone, and a removal asked of the new life takes it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEntityReusedInTheDrainThatReturnedIt_IsRemovedOnlyByItsNewLife(bool removedAgain)
    {
        EntityPool<Leaver> pool = new(static () => new Leaver(), capacity: 1);
        Leaver pooled = pool.Take();
        Leaver carrier = new();
        Drifter holder = new();
        pooled.Parent = carrier;
        carrier.OnLeave = () =>
        {
            pool.Take().Parent = holder;
            if (removedAgain)
            {
                carrier.Scene.Remove(pooled);
            }
        };
        using SceneSimulation simulation = Simulation(RemovingOnTheFirstStep(carrier, pooled), carrier, holder);

        simulation.Step(Step());
        simulation.Step(Step(1));

        Assert.Equal(removedAgain ? 1 : 0, pool.Available);
        Assert.Same(removedAgain ? null : holder, pooled.Parent);
        Assert.Same(removedAgain ? null : simulation.Scene, pooled.SceneOrNull);
    }

    [Fact]
    public void TwoRunsWithTheSameInput_EndInIdenticalEntityPositionsAndSprites()
    {
        using SceneSimulation first = new(StageWorkload.Compose(StageWorkload.Build()));
        using SceneSimulation second = new(StageWorkload.Compose(StageWorkload.Build()));

        InputState input1 = new(new InputConfiguration());
        InputState input2 = new(new InputConfiguration());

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

    // A component removing its entity ends the join or the start there. The components after it meet no hook that
    // expects a scene, and the scene starts.
    [Theory]
    [InlineData(false, "root-")]
    [InlineData(true, "later+", "root+", "root-", "later-")]
    public void AComponentThatRemovesItsEntity_LeavesTheComponentsAfterItUnjoinedOrUnstarted(bool atStart, params string[] expected)
    {
        List<string> log = [];
        Recorder root = new("root", log, logsStart: false);
        root.Add(new QuittingComponent(atStart));
        root.Add(new RecordingComponent("later", log, Logs.Join | Logs.Start | Logs.Leave));
        root.Add(new BoxCollider2D(new Vector2(8f, 8f)));
        Scene scene = new();
        scene.Add(root);

        using SceneSimulation simulation = new(scene);

        Assert.Null(root.SceneOrNull);
        Assert.Equal(expected, log);
    }

    // Adding the entity back makes another join, which runs to its end or to the hook that throws. The one it was taken
    // from goes no further.
    [Theory]
    [InlineData(false, "root-", "later+", "root+")]
    [InlineData(true, "root-")]
    public void AComponentThatAddsItsEntityBack_JoinsItOnce(bool refused, params string[] expected)
    {
        List<string> log = [];
        Recorder root = new("root", log, logsStart: false);
        root.Add(new QuittingComponent(atStart: false, returns: true));
        if (refused)
        {
            root.Add(new Refusing());
        }

        root.Add(new RecordingComponent("later", log, Logs.Join));
        Scene scene = new();
        scene.Add(root);

        using SceneSimulation simulation = new(scene);

        Assert.Equal(expected, log);
    }

    private static HookScene RemovingOnTheFirstStep(params Entity[] leaving) => new(step: (Scene scene, in StepContext context) =>
    {
        if (context.Tick == 0)
        {
            Array.ForEach(leaving, scene.Remove);
        }
    });

    private sealed class QuittingComponent(bool atStart, bool returns = false) : Component
    {
        private bool _quit;

        protected internal override void OnAddedToScene() => Quit(!atStart);

        protected internal override void OnStart() => Quit(atStart);

        private void Quit(bool now)
        {
            if (!now || _quit)
            {
                return;
            }

            _quit = true;
            Scene scene = Entity!.Scene;
            scene.Remove(Entity);
            if (returns)
            {
                _ = Record.Exception(() => scene.Add(Entity));
            }
        }
    }

    private sealed class Refusing : Component
    {
        protected internal override void OnAddedToScene() => throw new InvalidOperationException("refused");
    }
}
