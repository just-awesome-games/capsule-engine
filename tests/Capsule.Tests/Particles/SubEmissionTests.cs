using System.Numerics;
using Capsule.Particles;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Particles.ParticleCollisionTests;
using static Capsule.Tests.Particles.ParticleFixtures;

namespace Capsule.Tests.Particles;

public sealed class SubEmissionTests
{
    public enum Death
    {
        Expiry,
        KillZone,
        Collision,
        CollisionAtSpawn,
        Bounce,
    }

    // The burst's emitter sits on a moved, mirrored entity and mirrors its own spawns. A burst lands on the death
    // point only if both mirrors and the move are undone.
    [Theory]
    [InlineData(Death.Expiry)]
    [InlineData(Death.KillZone)]
    [InlineData(Death.Collision)]
    [InlineData(Death.CollisionAtSpawn)]
    public void ADeath_BurstsTheCountCentredOnTheWorldPointItDiedAt(Death death)
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        ParticleEmitter burst = new(SceneFixtures.Frame(2, 2), capacity: 8) { FlipX = true, Lifetime = new FloatRange(1f, 1f) };
        EntityHierarchyFixtures.Node mirrored = Holding(burst, new Vector2(50f, 20f));
        mirrored.Scale = new Vector2(-2f, 1f);

        ParticleEmitter source = Dying(death);
        source.EmitOnDeath = new SubEmission(burst, count: 3);

        // The burst's emitter starts first. A death as the source starts then has somewhere to land.
        scene.Add(mirrored);
        scene.Add(Holding(source, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);

        host.Step(20);

        Vector2 expected = death is Death.Collision or Death.CollisionAtSpawn ? new Vector2(24f, 32f) : new Vector2(24f, 8f);
        Assert.Equal(0, source.Alive);
        Assert.Equal(3, burst.Alive);
        Assert.All(Drawn(host, size: 2f), intent => Assert.True(Vector2.Distance(expected, intent.Position) <= 1e-3f, $"burst at {intent.Position}"));
    }

    // The bounce lands and lies there, touching the ground again as it settles.
    [Theory]
    [InlineData(ParticleDeath.Expiry, Death.Expiry, 3)]
    [InlineData(ParticleDeath.Expiry, Death.CollisionAtSpawn, 0)]
    [InlineData(ParticleDeath.KillZone, Death.KillZone, 3)]
    [InlineData(ParticleDeath.KillZone, Death.Expiry, 0)]
    [InlineData(ParticleDeath.Collision, Death.Collision, 3)]
    [InlineData(ParticleDeath.Collision, Death.CollisionAtSpawn, 3)]
    [InlineData(ParticleDeath.Collision, Death.Expiry, 0)]
    [InlineData(ParticleDeath.Collision, Death.KillZone, 0)]
    [InlineData(ParticleDeath.Collision, Death.Bounce, 0)]
    public void ABurstForOneCause_AnswersOnlyThatDeath(ParticleDeath cause, Death death, int bursts)
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        ParticleEmitter burst = new(SceneFixtures.Frame(2, 2), capacity: 8) { Lifetime = new FloatRange(1f, 1f) };
        ParticleEmitter source = Dying(death);
        source.EmitOnDeath = new SubEmission(burst, count: 3, cause);
        scene.Add(Holding(burst, Vector2.Zero));
        scene.Add(Holding(source, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);

        host.Step(20);

        Assert.Equal(death == Death.Bounce ? 1 : 0, source.Alive);
        Assert.Equal(bursts, burst.Alive);
    }

    // A burst into an emitter out of the scene is dropped, not held for a rejoin that would place it elsewhere.
    [Fact]
    public void ClearAFullPoolsReplacementAndATargetOutOfTheScene_BurstNothing()
    {
        ParticleEmitter burst = new(SceneFixtures.Frame(2, 2), capacity: 8) { Lifetime = new FloatRange(1f, 1f) };
        ParticleEmitter source = Still(lifetime: 10f);
        source.EmitOnDeath = new SubEmission(burst, count: 1);
        EntityHierarchyFixtures.Node target = Holding(burst, Vector2.Zero);
        SceneFixtures.HookScene scene = new();
        scene.Add(Holding(source, Vector2.Zero));
        scene.Add(target);
        using SimulationHost host = new(scene);

        host.Step();
        source.Emit(1);
        host.Step();
        source.Clear();
        host.Step();
        Assert.Equal(0, burst.Alive);

        scene.Remove(target);
        source.Lifetime = new FloatRange(0.05f, 0.05f);
        source.Emit(1);
        host.Step(5);
        scene.Add(target);
        host.Step();
        Assert.Equal(0, source.Alive);
        Assert.Equal(0, burst.Alive);
    }

    [Fact]
    public void ABurstIntoItsOwnEmitter_Throws()
    {
        ParticleEmitter emitter = new(SceneFixtures.Frame(2, 2), capacity: 1);

        Assert.Throws<ArgumentException>(() => emitter.EmitOnDeath = new SubEmission(emitter, count: 1));
    }

    // The source's last particle dies long before the burst it spawned. Removing the entity then would cut the burst short.
    [Fact]
    public void AnEmitterBurstingIntoOneOnItsOwnEntity_FinishesOnlyOnceThatOneIsEmptyToo()
    {
        ParticleEmitter burst = new(SceneFixtures.Frame(2, 2), capacity: 8) { Lifetime = new FloatRange(0.5f, 0.5f) };
        ParticleEmitter source = Still(lifetime: 0.05f);
        source.RemovesEntityWhenFinished = true;
        source.EmitOnDeath = new SubEmission(burst, count: 2);
        EntityHierarchyFixtures.Node effect = Holding(source, Vector2.Zero);
        effect.Add(burst);
        SceneFixtures.HookScene scene = new();
        scene.Add(effect);
        using SimulationHost host = new(scene);

        host.Step(10);
        Assert.Equal(0, source.Alive);
        Assert.Equal(2, burst.Alive);
        Assert.NotNull(effect.SceneOrNull);

        host.Step(40);
        Assert.Null(effect.SceneOrNull);
    }

    // A burst that comes back into the dying source, through a death at spawn in the emitter it burst into, lands once
    // the source's pool has closed over its dead. A full pool keeps the slot it takes.
    [Fact]
    public void ABurstBackIntoTheDyingSource_KeepsTheSlotItTakes()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        ParticleEmitter source = Still(lifetime: 0.1f);
        ParticleEmitter back = Emitter(new Vector2(0f, 6000f), ParticleCollision.Kill(new CollisionMask("solid")));
        source.EmitOnDeath = new SubEmission(back, count: 1);
        back.EmitOnDeath = new SubEmission(source, count: 1);
        scene.Add(Holding(back, new Vector2(24f, 8f)));
        scene.Add(Holding(source, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);

        host.Step(10);

        Assert.Equal(0, back.Alive);
        Assert.Equal(1, source.Alive);
        ParticleEmitterTests.AssertClose(new Vector2(24f, 32f), Assert.Single(Drawn(host)).Position, 1e-3f);
    }

    // Both emitters' particles die as they spawn, and each death bursts into the other.
    [Fact]
    public void TwoEmittersBurstingIntoEachOtherAtSpawn_End()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        ParticleEmitter first = Emitter(new Vector2(0f, 6000f), ParticleCollision.Kill(new CollisionMask("solid")));
        ParticleEmitter second = Emitter(new Vector2(0f, 6000f), ParticleCollision.Kill(new CollisionMask("solid")));
        first.EmitOnDeath = new SubEmission(second, count: 1);
        second.EmitOnDeath = new SubEmission(first, count: 1);
        scene.Add(Holding(first, new Vector2(24f, 8f)));
        scene.Add(Holding(second, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);
        host.Step();

        first.Emit(1);

        Assert.Equal(0, first.Alive);
        Assert.Equal(0, second.Alive);
    }

    // A world with no layer left refuses the mask the burst's particles collide with.
    [Fact]
    public void ABurstThatThrows_LeavesTheNextOneToLand()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        ParticleEmitter burst = Emitter(Vector2.Zero, default);
        ParticleEmitter source = Emitter(new Vector2(0f, 6000f), ParticleCollision.Kill(new CollisionMask("solid")));
        source.EmitOnDeath = new SubEmission(burst, count: 1);
        scene.Add(Holding(burst, new Vector2(24f, 8f)));
        scene.Add(Holding(source, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);
        host.Step();
        Assert.Throws<InvalidOperationException>(() =>
        {
            for (int layer = 0; layer < CollisionWorld2D.MaxLayers; layer++)
            {
                scene.Physics.World.Layer($"layer {layer}");
            }
        });
        burst.Collision = ParticleCollision.Kill(new CollisionMask("one too many"));
        Assert.Throws<InvalidOperationException>(() => source.Emit(1));

        burst.Collision = default;
        int before = burst.Alive;
        source.Emit(1);

        Assert.Equal(before + 1, burst.Alive);
    }

    // An axis scaled to zero places every point at zero on it, and the burst centres on the entity's line there.
    [Fact]
    public void ABurstIntoAnEmitterScaledFlat_CentresOnItsEntityAcrossTheFlatAxis()
    {
        ParticleEmitter burst = new(SceneFixtures.Frame(2, 2), capacity: 8) { Lifetime = new FloatRange(1f, 1f) };
        EntityHierarchyFixtures.Node flat = Holding(burst, new Vector2(50f, 20f));
        flat.Scale = new Vector2(0f, 1f);
        ParticleEmitter source = Still(lifetime: 0.05f);
        source.EmitOnDeath = new SubEmission(burst, count: 1);
        SceneFixtures.HookScene scene = new();
        scene.Add(flat);
        scene.Add(Holding(source, new Vector2(24f, 8f)));
        using SimulationHost host = new(scene);

        host.Step(10);

        Assert.Equal(1, burst.Alive);
        ParticleEmitterTests.AssertClose(new Vector2(50f, 8f), Assert.Single(Drawn(host, size: 2f)).Position, 1e-3f);
    }

    private static ParticleEmitter Dying(Death death)
    {
        CollisionMask solid = new("solid");

        return death switch
        {
            Death.Expiry => Still(lifetime: 0.1f),
            Death.KillZone => Zoned(Still(lifetime: 10f)),
            Death.Collision => Emitter(new Vector2(0f, 300f), ParticleCollision.Kill(solid)),
            Death.CollisionAtSpawn => Emitter(new Vector2(0f, 6000f), ParticleCollision.Kill(solid)),
            _ => Falling(Emitter(new Vector2(0f, 300f), ParticleCollision.Bounce(solid, bounce: 0f))),
        };
    }

    private static ParticleEmitter Falling(ParticleEmitter emitter)
    {
        emitter.Gravity = new Vector2(0f, 600f);

        return emitter;
    }

    private static ParticleEmitter Still(float lifetime)
    {
        ParticleEmitter emitter = new(Tile, capacity: 1) { Lifetime = new FloatRange(lifetime, lifetime) };
        emitter.Emit(1);

        return emitter;
    }

    // Dies on its first step, where it spawned.
    private static ParticleEmitter Zoned(ParticleEmitter emitter)
    {
        emitter.KillZone = Shape2D.Circle(Vector2.Zero, 4f);

        return emitter;
    }
}
