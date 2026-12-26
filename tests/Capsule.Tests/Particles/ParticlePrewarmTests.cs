using System.Numerics;
using Capsule.Animation;
using Capsule.Particles;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Particles.ParticleCollisionTests;
using static Capsule.Tests.Particles.ParticleFixtures;

namespace Capsule.Tests.Particles;

public sealed class ParticlePrewarmTests
{
    private const int Hertz = 60;

    public enum Flight
    {
        Falling,
        InLocalSpace,
        Sparse,
        PastItsPool,
        Swirling,
        BornInAZone,
        KilledByAZone,
        KilledByTheGround,
        Bouncing,
    }

    // The twin emits from the start, stepped as long as the other prewarms. Both draw the same random stream. Each
    // particle has its own to match, and must go on to die on the same step.
    [Theory]
    [InlineData(Flight.Falling, 1f, 0f)]
    [InlineData(Flight.Falling, 1.05f, 0.05f)]
    [InlineData(Flight.Falling, 20f, 0.05f)]
    [InlineData(Flight.InLocalSpace, 20f, 0.05f)]
    [InlineData(Flight.Sparse, 20f, 0.05f)]
    [InlineData(Flight.PastItsPool, 20f, 0.05f)]
    [InlineData(Flight.Swirling, 20f, 0.05f)]
    [InlineData(Flight.BornInAZone, 20f, 0.05f)]
    [InlineData(Flight.KilledByAZone, 20f, 0.05f)]
    [InlineData(Flight.KilledByTheGround, 20f, 0.05f)]
    [InlineData(Flight.Bouncing, 20f, 0f)]
    public void APrewarm_OpensAsIfItHadEmittedAllAlong(Flight flight, float seconds, float tolerance)
    {
        using SimulationHost prewarmed = Host(flight, seconds, seconds);
        using SimulationHost twin = Host(flight, seconds, prewarm: 0f);
        prewarmed.Step();
        twin.Step((int)MathF.Ceiling(seconds * Hertz));

        for (int step = 0; step < 2 * Hertz; step++)
        {
            SpriteIntent[] expected = Drawn(twin);
            SpriteIntent[] actual = Drawn(prewarmed);
            Assert.NotEmpty(expected);
            Assert.Equal(expected.Length, actual.Length);
            for (int index = 0; index < expected.Length; index++)
            {
                ParticleEmitterTests.AssertClose(expected[index].Position, actual[index].Position, tolerance);
                ParticleEmitterTests.AssertClose(
                    expected[index].Position - expected[index].PreviousPosition,
                    actual[index].Position - actual[index].PreviousPosition,
                    MathF.Min(tolerance, 1e-3f));
                Assert.Equal(expected[index].Rotation, actual[index].Rotation, 1e-3f);
            }

            prewarmed.Step();
            twin.Step();
        }
    }

    // A particle lives no longer than a clip that ends.
    [Theory]
    [InlineData(null, 20f)]
    [InlineData(2 * Hertz, 2f)]
    public void APrewarmFarPastTheLongestLife_OpensAsOneThatLong(int? clipTicks, float longest)
    {
        using SimulationHost life = Host(Flight.Falling, life: 20f, prewarm: longest, clipTicks);
        using SimulationHost far = Host(Flight.Falling, life: 20f, prewarm: 1e6f, clipTicks);

        life.Step();
        far.Step();

        Assert.Equal(Drawn(life).Select(static drawn => drawn.Position), Drawn(far).Select(static drawn => drawn.Position));
    }

    // The noise is far wider than a flight. A stride that meets it once then matches the steps that meet it each time.
    private static SimulationHost Host(Flight flight, float life, float prewarm, int? clipTicks = null)
    {
        CollisionMask solid = new("solid");
        Scene scene = SceneFixtures.Terrain("....", "....", "####");
        SpriteClip clip = new([Tile], [clipTicks ?? 1], loop: clipTicks is null);
        ParticleEmitter emitter = new(clip, capacity: flight == Flight.PastItsPool ? 10 : 2_000)
        {
            Space = flight == Flight.InLocalSpace ? ParticleSpace.Local : ParticleSpace.World,
            Rate = flight == Flight.Sparse ? 7.3f : Hertz,
            Direction = Vector2.UnitX,
            Spread = 40f,
            Speed = new FloatRange(1f, 4f),
            Gravity = new Vector2(0f, flight is Flight.KilledByAZone or Flight.KilledByTheGround or Flight.Bouncing ? 12f : -12f),
            Noise = flight == Flight.Swirling ? new ParticleNoise(4f, 4_000f) : default,
            Damping = 2f,
            Rotation = new FloatRange(0f, 90f),
            AngularVelocity = new FloatRange(-20f, 20f),
            Lifetime = new FloatRange(flight == Flight.PastItsPool ? life : life / 2f, life),
            PrewarmSeconds = prewarm,
            KillZone = flight switch
            {
                Flight.BornInAZone => Shape2D.Box(new Vector2(-1.5f), new Vector2(3f)),
                Flight.KilledByAZone => Shape2D.Box(new Vector2(-500f, 8f), new Vector2(1000f, 1000f)),
                _ => null,
            },
            Collision = flight switch
            {
                Flight.KilledByTheGround => ParticleCollision.Kill(solid),
                Flight.Bouncing => ParticleCollision.Bounce(solid, bounce: 0.5f),
                _ => default,
            },
        };
        scene.Add(Holding(emitter, new Vector2(24f, 8f)));

        return new SimulationHost(scene);
    }
}
