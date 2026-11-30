using System.Numerics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Allocation;

[Collection(StageAllocationCollection.Name)]
public sealed class StepListAllocationTests
{
    // An entity that is written, leaves and rejoins its scene over and over between steps holds one entry
    // in each of the scene's step lists. Reading the entities settles the scene's own list each time.
    [Fact]
    public void AnEntityRejoiningItsSceneBetweenSteps_AllocatesNothing()
    {
        SceneFixtures.Drifter mover = new();
        using SimulationHost run = SceneFixtures.Simulate(mover);
        Scene scene = run.Scene;
        Rejoin(scene, mover);
        run.Step();

        long before = StepMeasurement.Start();
        for (int rejoin = 0; rejoin < 64; rejoin++)
        {
            Rejoin(scene, mover);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, bytes);
    }

    private static void Rejoin(Scene scene, Entity entity)
    {
        entity.Position += Vector2.UnitX;
        scene.Remove(entity);
        scene.Add(entity);
        _ = scene.Entities;
    }
}
