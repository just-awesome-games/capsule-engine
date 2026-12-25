using System.Numerics;
using Capsule.Particles;
using Capsule.Scenes;

namespace Capsule.Tests.Particles;

// A spawn into a full pool takes the slot of the live particle nearest the end of its life.
public sealed class ParticleRecyclingTests
{
    [Fact]
    public void SpawnsIntoAFullPool_ReplaceFromTheNearestEnd_AndTheFirstOfEquals()
    {
        (_, ParticleEmitter emitter, SimulationHost host) = ParticleEmitterTests.Build(capacity: 4);
        Spawn(emitter, x: 1f, lifetime: 5f);
        Spawn(emitter, x: 2f, lifetime: 0.1f);
        Spawn(emitter, x: 3f, lifetime: 1f);
        Spawn(emitter, x: 4f, lifetime: 0.1f);
        host.Step(3);

        Spawn(emitter, x: 5f, lifetime: 5f);
        Spawn(emitter, x: 6f, lifetime: 5f);
        Spawn(emitter, x: 7f, lifetime: 5f);

        Assert.Equal([1f, 5f, 7f, 6f], Drawn(host));
    }

    [Fact]
    public void ABurstPastTheWholePool_KeepsReplacingTheFirstParticle()
    {
        (_, ParticleEmitter emitter, SimulationHost host) = ParticleEmitterTests.Build(capacity: 3);
        emitter.Emit(3);
        host.Step();

        for (int x = 1; x <= 5; x++)
        {
            Spawn(emitter, x, lifetime: 5f);
        }

        Assert.Equal([5f, 2f, 3f], Drawn(host));
    }

    // The first spawn after a step finds the order the particles have aged into, not the last step's.
    [Fact]
    public void ASpawnAfterAStep_ReplacesTheParticleNearestTheEndNow()
    {
        (_, ParticleEmitter emitter, SimulationHost host) = ParticleEmitterTests.Build(capacity: 3);
        Spawn(emitter, x: 1f, lifetime: 5f);
        Spawn(emitter, x: 2f, lifetime: 5f);
        Spawn(emitter, x: 3f, lifetime: 1f);
        host.Step();
        Spawn(emitter, x: 4f, lifetime: 0.1f);
        host.Step(3);

        Spawn(emitter, x: 5f, lifetime: 5f);

        Assert.Equal([1f, 2f, 5f], Drawn(host));
    }

    [Fact]
    public void AClearedPoolFilledAgain_ForgetsTheParticlesItHeld()
    {
        (_, ParticleEmitter emitter, SimulationHost host) = ParticleEmitterTests.Build(capacity: 3);
        emitter.Emit(3);
        host.Step();
        Spawn(emitter, x: 1f, lifetime: 5f);

        emitter.Clear();
        for (int x = 2; x <= 5; x++)
        {
            Spawn(emitter, x, lifetime: 5f);
        }

        Assert.Equal([5f, 3f, 4f], Drawn(host));
    }

    private static void Spawn(ParticleEmitter emitter, float x, float lifetime)
    {
        emitter.Lifetime = new FloatRange(lifetime, lifetime);
        emitter.Emit(1, new Vector2(x, 0f));
    }

    // Where each slot's particle stands, in slot order. The step redraws the frame.
    private static float[] Drawn(SimulationHost host)
    {
        host.Step();

        return [.. host.Simulation.View.Sprites.ToArray().Select(static intent => intent.Position.X)];
    }
}
