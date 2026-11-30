using System.Numerics;
using System.Reflection;
using Capsule.Animation;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Runtime;
using Capsule.Scenes;
using Capsule.Tests.Allocation;
using static Capsule.Tests.Scenes.SceneFixtures;

namespace Capsule.Tests.Scenes;

public sealed class SceneStepOrderTests
{
    [Fact]
    public void PositionsAreRetained_BeforeAnythingMoves()
    {
        SceneFixtures.Drifter drifter = new(new Vector2(5, 5));
        SimulationHost run = new(Simulation(new SceneFixtures.HookScene(), drifter));

        run.Step();

        Assert.Equal(new Vector2(5, 5), drifter.PreviousTransform.Position);
        Assert.Equal(new Vector2(6, 5), drifter.Position);

        run.Step();

        Assert.Equal(new Vector2(6, 5), drifter.PreviousTransform.Position);
        Assert.Equal(new Vector2(7, 5), drifter.Position);
    }

    [Fact]
    public void TheScenesStepRunsFirst_ThenEachEntityWithItsComponents_ThenEveryLateStepInThatSameOrder()
    {
        List<string> log = [];
        SceneFixtures.Recorder first = new("first", log);
        first.Add(new SceneFixtures.RecordingComponent("first.component", log));
        SceneFixtures.Recorder second = new("second", log);

        void Early(Scene scene, in StepContext context) => log.Add("scene");
        void Late(Scene scene, in StepContext context) => log.Add("scene.late");

        SceneSimulation simulation = Simulation(
            new SceneFixtures.HookScene(step: Early, lateStep: Late),
            first,
            second);
        log.Clear();

        simulation.Step(SceneFixtures.Step());

        string[] expected =
        [
            "scene",
            "first",
            "first.component",
            "second",
            "first.late",
            "first.component.late",
            "second.late",
            "scene.late",
        ];
        Assert.Equal(expected, log);
    }

    // An entity skips its component walk only while none of its components steps.
    [Fact]
    public void AGameComponent_AddedBesideASteplessRenderer_StepsFromTheNextStep()
    {
        List<string> log = [];
        SceneFixtures.Recorder holder = new("holder", log);
        holder.Add(new SpriteRenderer(SceneFixtures.Frame(1, 1)));
        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(), holder);
        simulation.Step(SceneFixtures.Step(0));

        holder.Add(new SceneFixtures.RecordingComponent("game", log));
        log.Clear();
        simulation.Step(SceneFixtures.Step(1));

        Assert.Equal(["holder", "game", "holder.late", "game.late"], log);
    }

    // Whether a component steps reads its class, which finds a game subclass's hooks. A type that answers for
    // itself answers for its subclasses too, and would skip their hooks.
    [Fact]
    public void EveryEngineComponentAnsweringWhetherItSteps_IsSealed()
    {
        const BindingFlags Member = BindingFlags.Instance | BindingFlags.NonPublic;
        Type[] answering =
        [
            .. new[] { typeof(Component).Assembly, typeof(WindowHost).Assembly }
                .SelectMany(assembly => assembly.GetTypes())
                .Where(type => type.IsSubclassOf(typeof(Component)) && type.GetProperty("Steps", Member)!.DeclaringType == type),
        ];

        Assert.Contains(typeof(KinematicBody2D), answering);
        Assert.All(answering, type => Assert.True(type.IsSealed, type.Name));
    }

    // An entity that does nothing is never visited. One that starts stepping where the walk has yet to reach
    // steps in its tree place this step, and one the walk has passed takes this step's late step.
    [Fact]
    public void AnEntityStartingToStepMidStep_StepsFromTheFirstWalkThatReachesItsTreePlace()
    {
        List<string> log = [];
        Idle behind = new();
        Idle ahead = new();
        Adder adder = new(() =>
        {
            behind.Add(new SceneFixtures.RecordingComponent("behind", log));
            ahead.Add(new SceneFixtures.RecordingComponent("ahead", log));
        });
        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(), behind, adder, ahead);

        simulation.Step(SceneFixtures.Step(0));

        Assert.Equal(["ahead", "behind.late", "ahead.late"], log);
        log.Clear();
        simulation.Step(SceneFixtures.Step(1));
        Assert.Equal(["behind", "ahead", "behind.late", "ahead.late"], log);
    }

    // Each walk visits only the entities with its hook, in tree order. One that starts to late step during
    // the step walk takes its late step in that same step, wherever it stands.
    [Fact]
    public void EachWalkVisitsOnlyItsOwnHooks_InTreeOrder()
    {
        List<string> log = [];
        Holder early = new(Vector2.Zero, new StepOnly("early", log));
        Holder late = new(Vector2.Zero, new LateOnly("late", log));
        Idle starter = new();
        Adder adder = new(() => starter.Add(new LateOnly("starter", log)));
        SceneSimulation simulation = Simulation(new HookScene(), starter, late, adder, early);

        simulation.Step(SceneFixtures.Step(0));

        Assert.Equal(["early", "starter.late", "late.late"], log);
        log.Clear();
        simulation.Step(SceneFixtures.Step(1));
        Assert.Equal(["early", "starter.late", "late.late"], log);
        Assert.False(early.Marked(Entity.StepMarks.LateListed));
        Assert.False(late.Marked(Entity.StepMarks.Listed));
        Assert.False(starter.Marked(Entity.StepMarks.Listed));
        Assert.True(starter.Marked(Entity.StepMarks.LateListed));
    }

    // An entity that leaves a scene before that scene walks again steps in the next scene it joins.
    [Fact]
    public void AnEntityMovedToAnotherSceneBetweenWalks_StepsThere()
    {
        List<string> log = [];
        SceneFixtures.HookScene first = new();
        SceneFixtures.HookScene second = new();
        SceneSimulation firstRun = Simulation(first);
        SceneSimulation secondRun = Simulation(second);
        SceneFixtures.Recorder mover = new("mover", log);

        first.Add(mover);
        first.Remove(mover);
        second.Add(mover);
        log.Clear();
        firstRun.Step(SceneFixtures.Step(0));
        secondRun.Step(SceneFixtures.Step(0));

        Assert.Equal(["mover", "mover.late"], log);
    }

    // A parent write moves the subtree in tree order, and the walks follow it.
    [Fact]
    public void AStepperMovedUnderAnotherParent_StepsInItsNewTreePlace()
    {
        List<string> log = [];
        SceneFixtures.Recorder first = new("first", log);
        SceneFixtures.Recorder second = new("second", log);
        SceneFixtures.Recorder moved = new("moved", log) { Parent = first };
        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(), first, second);
        log.Clear();

        simulation.Step(SceneFixtures.Step(0));
        moved.Parent = second;
        simulation.Step(SceneFixtures.Step(1));

        Assert.Equal(
            ["first", "moved", "second", "first.late", "moved.late", "second.late", "first", "second", "moved", "first.late", "second.late", "moved.late"],
            log);
    }

    [Fact]
    public void TheLateStepReadsThisStepsPositions_WhereTheStepReadsTheOneBeforeIt()
    {
        SceneFixtures.Drifter drifter = new(new Vector2(5, 5));
        Vector2 seenEarly = Vector2.Zero;
        Vector2 seenLate = Vector2.Zero;

        void Early(Scene scene, in StepContext context) => seenEarly = drifter.Position;
        void Late(Scene scene, in StepContext context) => seenLate = drifter.Position;

        SimulationHost run = new(Simulation(
            new SceneFixtures.HookScene(step: Early, lateStep: Late),
            drifter));

        run.Step();
        run.Step();

        Assert.Equal(new Vector2(6, 5), seenEarly);
        Assert.Equal(new Vector2(7, 5), seenLate);
    }

    [Fact]
    public void AnAddOrRemoveIssuedByTheLateStep_LandsAtTheEndOfTheStepLikeAnyOther()
    {
        List<string> log = [];
        SceneFixtures.Recorder leaving = new("leaving", log);
        SceneFixtures.Drifter joining = new(new Vector2(3, 3));
        int heldDuringTheLateStep = 0;

        void Late(Scene scene, in StepContext context)
        {
            if (context.Tick != 0)
            {
                return;
            }

            scene.Add(joining);
            scene.Remove(leaving);
            heldDuringTheLateStep = scene.Entities.Length;
        }

        SimulationHost run = new(Simulation(new SceneFixtures.HookScene(lateStep: Late), leaving));
        log.Clear();

        run.Step();

        string[] expected = ["leaving", "leaving.late", "leaving-"];
        Assert.Equal(1, heldDuringTheLateStep);
        Assert.Equal(expected, log);
        Assert.Same(joining, Assert.Single(run.Scene.Entities.ToArray()));

        Assert.Equal(new Vector2(3, 3), joining.Position);

        run.Step();

        Assert.Equal(new Vector2(4, 3), joining.Position);
    }

    [Fact]
    public void ALifecycleHookRemovingAnAlreadyQueuedEntity_DetachesItExactlyOnce()
    {
        List<string> log = [];
        SceneFixtures.Recorder leaving = new("leaving", log);

        SceneFixtures.Meddler meddler = new(scene => scene.Remove(leaving));

        void Hook(Scene scene, in StepContext context)
        {
            scene.Remove(leaving);
            scene.Add(meddler);
        }

        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(step: Hook), leaving);
        log.Clear();

        simulation.Step(SceneFixtures.Step());

        string[] expected = ["leaving", "leaving.late", "leaving-"];
        Assert.Equal(expected, log);
        Assert.Same(meddler, Assert.Single(simulation.Scene.Entities.ToArray()));
    }

    [Fact]
    public void AnEntityAddedByALifecycleHook_JoinsInTheSameDrainAndUpdatesNextStep()
    {
        SceneFixtures.Drifter grandchild = new(new Vector2(9, 9));
        SceneFixtures.Meddler meddler = new(scene => scene.Add(grandchild));

        void Hook(Scene scene, in StepContext context)
        {
            if (context.Tick == 0)
            {
                scene.Add(meddler);
            }
        }

        SimulationHost run = new(Simulation(new SceneFixtures.HookScene(step: Hook)));

        run.Step();

        Entity[] expected = [meddler, grandchild];
        Assert.Equal(expected, run.Scene.Entities.ToArray());

        Assert.Equal(new Vector2(9, 9), grandchild.Position);

        run.Step();

        Assert.Equal(new Vector2(10, 9), grandchild.Position);
    }

    // Spawn and despawn in one step: the drain attaches it and then detaches it. Its hooks run
    // in pairs rather than the remove being refused for an entity the scene does not yet hold.
    [Fact]
    public void AnEntityAddedAndRemovedInOneStep_AttachesThenDetachesInTheSameDrain()
    {
        List<string> log = [];
        SceneFixtures.Recorder fleeting = new("fleeting", log);

        void Hook(Scene scene, in StepContext context)
        {
            scene.Add(fleeting);
            scene.Remove(fleeting);
        }

        SceneSimulation simulation = Simulation(new SceneFixtures.HookScene(step: Hook));

        simulation.Step(SceneFixtures.Step());

        Assert.Equal(["fleeting+", "fleeting-"], log);
        Assert.Empty(simulation.Scene.Entities.ToArray());
        Assert.Null(fleeting.SceneOrNull);
    }

    // A routine has no step context. It moves by the length its scene reads for the step it runs in.
    [Fact]
    public void StepSeconds_IsZeroBeforeTheFirstStep_ThenTheLengthOfTheStepRunning()
    {
        Sequence beats = new();
        List<float> read = [];

        async Routine Read(Scene scene)
        {
            while (true)
            {
                await Wait.Ticks(1);
                read.Add(scene.StepSeconds);
            }
        }

        SceneFixtures.HookScene scene = new(step: (Scene _, in StepContext _) => beats.Step());
        SceneSimulation simulation = Simulation(scene);
        float before = scene.StepSeconds;
        beats.Start(Read(scene));

        simulation.Step(SceneFixtures.Step(0, seconds: 1.0 / 30.0));
        simulation.Step(SceneFixtures.Step(1, seconds: 1.0 / 60.0));

        Assert.Equal(0f, before);
        Assert.Equal([(float)(1.0 / 30.0), (float)(1.0 / 60.0)], read);
    }

    private sealed class Idle() : Entity(Vector2.Zero);

    private sealed class StepOnly(string name, List<string> log) : Component
    {
        protected internal override void OnStep(in StepContext context) => log.Add(name);
    }

    private sealed class LateOnly(string name, List<string> log) : Component
    {
        protected internal override void OnLateStep(in StepContext context) => log.Add(name + ".late");
    }

    // Runs `add` in its first step.
    private sealed class Adder(Action add) : Entity(Vector2.Zero)
    {
        private bool _added;

        protected internal override void OnStep(in StepContext context)
        {
            if (!_added)
            {
                _added = true;
                add();
            }
        }
    }
}
