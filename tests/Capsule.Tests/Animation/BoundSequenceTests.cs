using System.Numerics;
using Capsule.Animation;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Animation;

// A sequence an entity or component makes with CreateSequence stops as its owner leaves the scene.
public sealed class BoundSequenceTests
{
    // The hook reads the sequence still running and undoes what it set. The stop lands after it.
    [Fact]
    public void AnEntitysSequence_StopsAfterItsRemovalHook()
    {
        Scripted scripted = new();
        SimulationHost run = SceneFixtures.Simulate(scripted);
        scripted.Beats.Start(Scripted.Forever());

        run.Simulation.Scene.Remove(scripted);

        Assert.True(scripted.RanWhenRemoved);
        Assert.False(scripted.Beats.IsRunning);
    }

    [Fact]
    public void AComponentsSequence_StopsAsItsEntityLeaves()
    {
        Holder holder = new();
        Scripting scripting = holder.Add(new Scripting());
        SimulationHost run = SceneFixtures.Simulate(holder);
        scripting.Beats.Start(Scripted.Forever());

        run.Simulation.Scene.Remove(holder);

        Assert.False(scripting.Beats.IsRunning);
    }

    // Outside a step the removal lands at once, inside the routine. The routine runs on to its next wait and stops there.
    [Fact]
    public void ARoutineRemovingItsOwnEntityOutsideAStep_StopsAtItsNextWait()
    {
        Scripted scripted = new();
        SimulationHost run = SceneFixtures.Simulate(scripted);

        scripted.Beats.Start(scripted.Leave());

        Assert.Equal(["left"], scripted.Log);
        Assert.False(scripted.Beats.IsRunning);
        Assert.Empty(run.Simulation.Scene.Entities.ToArray());
    }

    // A hook that adds its entity back outside a step attaches it at once. The new life's routines keep running, its
    // component's among them, and the component stays in the scene.
    [Fact]
    public void AnEntityRejoiningFromItsRemovalHook_KeepsItsNewLifesSequences()
    {
        Scripted scripted = new() { StartsOnJoin = true, Rejoins = true };
        SimulationHost run = SceneFixtures.Simulate(scripted);

        run.Simulation.Scene.Remove(scripted);

        Assert.Same(scripted, Assert.Single(run.Simulation.Scene.Entities.ToArray()));
        Assert.True(scripted.Beats.IsRunning);
        Assert.True(scripted.Scripting.Beats.IsRunning);
        Assert.True(scripted.Scripting.Joined);
    }

    private sealed class Scripted : Entity
    {
        private Scene? _scene;

        internal Sequence Beats { get; }

        internal Scripting Scripting { get; } = new();

        internal List<string> Log { get; } = [];

        internal bool RanWhenRemoved { get; private set; }

        internal bool StartsOnJoin { get; init; }

        internal bool Rejoins { get; set; }

        internal Scripted()
            : base(Vector2.Zero)
        {
            Beats = CreateSequence();
            Add(Scripting);
        }

        internal static async Routine Forever() => await Wait.Ticks(int.MaxValue);

        internal async Routine Leave()
        {
            Scene.Remove(this);
            Log.Add("left");
            await Wait.Ticks(1);
            Log.Add("ran on");
        }

        protected internal override void OnAddedToScene()
        {
            _scene = Scene;
            if (StartsOnJoin)
            {
                Beats.Start(Forever());
                Scripting.Beats.Start(Forever());
            }
        }

        // The entity is in no scene while this runs, and it reaches the one it left through the field.
        protected internal override void OnRemovedFromScene()
        {
            RanWhenRemoved = Beats.IsRunning;
            if (Rejoins)
            {
                Rejoins = false;
                _scene!.Add(this);
            }
        }
    }

    private sealed class Holder() : Entity(Vector2.Zero);

    private sealed class Scripting : Component
    {
        internal Sequence Beats { get; }

        internal Scripting() => Beats = CreateSequence();

        internal bool Joined => InScene;
    }
}
