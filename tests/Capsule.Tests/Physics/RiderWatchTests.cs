using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

public sealed class RiderWatchTests
{
    private const string Platform = CollisionFixtures.Platform;

    // Only a body the platform's layer moves rides it. The watch reports it once as it lands and once as it
    // leaves, whichever of the two steps first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWatch_ReportsEachRiderOnceAsItBoardsAndOnceAsItLeaves(bool platformFirst)
    {
        (Slab platform, SceneSimulation simulation, List<string> seen) = Watched(out RiderWatch watch);
        Rider rider = new(new Vector2(4f, 30f), Platform) { Falls = true };
        Rider bystander = new(new Vector2(20f, 30f)) { Falls = true };
        if (platformFirst)
        {
            simulation.Scene.Add(platform);
        }

        simulation.Scene.Add(rider);
        simulation.Scene.Add(bystander);
        if (!platformFirst)
        {
            simulation.Scene.Add(platform);
        }

        CollisionFixtures.Advance(simulation, 0, 5);

        Assert.True(bystander.Mover.IsOnFloor);
        Assert.Equal(["entered"], seen);
        Assert.Equal(1, watch.Count);

        rider.Position = new Vector2(200f, 0f);
        CollisionFixtures.Advance(simulation, 5, 2);

        Assert.Equal(["entered", "exited"], seen);
        Assert.Equal(0, watch.Count);
    }

    // Each enter is paired with one exit, whether the riders or the watch go first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWatch_LetsGoOfItsRiders_AsTheColliderOrTheWatchLeaves(bool watchLeaves)
    {
        (Slab platform, SceneSimulation simulation, List<string> seen) = Watched(out RiderWatch watch);
        simulation.Scene.Add(platform);
        simulation.Scene.Add(new Rider(new Vector2(4f, 30f), Platform) { Falls = true });
        CollisionFixtures.Advance(simulation, 0, 5);

        if (watchLeaves)
        {
            simulation.Scene.Remove(platform);
        }
        else
        {
            platform.Collider.Enabled = false;
        }

        CollisionFixtures.Advance(simulation, 5, 1);

        Assert.Equal(["entered", "exited"], seen);
        Assert.Equal(0, watch.Count);
    }

    // A handler that takes its body off the platform leaves the other boarder announced all the same.
    [Fact]
    public void AnEnteredHandlerThatUnseatsItsBody_StillLetsTheWatchAnnounceTheRest()
    {
        (Slab platform, SceneSimulation simulation, List<string> seen) = Watched(out RiderWatch watch);
        List<KinematicBody2D> entered = [];
        watch.Entered += body =>
        {
            entered.Add(body);
            body.MovedBy = new CollisionMask();
        };
        Rider first = new(new Vector2(4f, 30f), Platform) { Falls = true };
        Rider second = new(new Vector2(20f, 30f), Platform) { Falls = true };
        simulation.Scene.Add(first);
        simulation.Scene.Add(second);
        simulation.Scene.Add(platform);

        CollisionFixtures.Advance(simulation, 0, 5);

        Assert.Equal([first.Mover, second.Mover], entered);
        Assert.Equal(["entered", "entered", "exited", "exited"], seen);
    }

    // The watch counts with no handler on it. A handler that detaches it mid-step ends the step, and the rider
    // still aboard is let go once and never announced again.
    [Fact]
    public void AnExitedHandlerThatDetachesTheWatch_EndsItsStep()
    {
        Scene scene = new();
        SceneSimulation simulation = new(scene);
        Slab platform = new(new Vector2(0f, 40f));
        RiderWatch watch = new(platform.Collider);
        platform.Add(watch);
        Rider leaver = new(new Vector2(4f, 30f), Platform) { Falls = true };
        scene.Add(platform);
        scene.Add(leaver);
        scene.Add(new Rider(new Vector2(20f, 30f), Platform) { Falls = true });
        CollisionFixtures.Advance(simulation, 0, 5);
        Assert.Equal(2, watch.Count);

        int exits = 0;
        watch.Entered += _ => Assert.Fail("A detached watch announced a rider.");
        watch.Exited += _ =>
        {
            if (++exits == 1)
            {
                platform.Remove(watch);
            }
        };
        leaver.Position = new Vector2(200f, 0f);
        CollisionFixtures.Advance(simulation, 5, 2);

        Assert.Equal(2, exits);
        Assert.Equal(0, watch.Count);
    }

    // A platform holding a watch over its own collider, not yet in the scene.
    private static (Slab Platform, SceneSimulation Simulation, List<string> Seen) Watched(out RiderWatch watch)
    {
        Scene scene = new();
        SceneSimulation simulation = new(scene);
        Slab platform = new(new Vector2(0f, 40f));
        List<string> seen = [];
        watch = new RiderWatch(platform.Collider);
        watch.Entered += _ => seen.Add("entered");
        watch.Exited += _ => seen.Add("exited");
        platform.Add(watch);

        return (platform, simulation, seen);
    }
}
