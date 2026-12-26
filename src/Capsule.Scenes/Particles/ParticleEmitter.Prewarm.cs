using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;

namespace Capsule.Particles;

public sealed partial class ParticleEmitter
{
    // The most strides a prewarm takes, a second of steps at the default rate. It bounds what a slow effect's costs.
    private const int MostPrewarmStrides = 60;

    // Prewarmed ticks hold the emitter at its current transform. The last is the real step after them.
    private void Prewarm(float dt, in Transform2D current)
    {
        // A burst asked for before this step counts as spawned in it, and no prewarm tick ages it.
        foreach (ref Particle waited in _particles.AsSpan(0, _alive))
        {
            waited.SpawnStep = Entity!.Scene.StepsBegun;
        }

        // Nothing from before the longest life is left to see. A stride answers one hit, which is too few for a bounce.
        int ticks = LifetimeTicks(MathF.Min(PrewarmSeconds, Lifetime.Max), dt) - 1;
        bool bounces = Collision is { Mask: not null, Kills: false };
        int strides = bounces ? ticks : Math.Min(ticks, MostPrewarmStrides);

        _prewarming = true;
        for (int stride = 0; stride < strides; stride++)
        {
            int span = (int)(((long)ticks * (stride + 1) / strides) - ((long)ticks * stride / strides));
            if (span == 1)
            {
                Step(dt, current, current);
            }
            else
            {
                Stride(dt, current, span);
            }
        }

        _prewarming = false;
    }

    // Carries every particle over several ticks at once, then spawns each tick's own and carries those over the rest.
    private void Stride(float dt, in Transform2D current, int ticks)
    {
        Transform2D turn = Turn(current);
        Vector2 gravityStep = GravityStep(turn, dt);
        float drag = Drag(dt);
        Transform2D zoneFrame = ZoneFrame(current);

        ParticleFlight flight = new(ticks, dt, gravityStep, drag);
        int live = 0;
        for (int index = 0; index < _alive; index++)
        {
            ref Particle particle = ref _particles[index];
            if (particle.SpawnStep == Entity!.Scene.StepsBegun || Fly(ref particle, flight, zoneFrame))
            {
                _particles[live++] = particle;
            }
        }

        _alive = live;
        _endingOrdered = false;

        Vector2 flip = Flip;
        Vector2 offset = Offset * flip;
        Vector2 centre = Space == ParticleSpace.Local ? LocalCentre(offset, current) : current.TransformPoint(offset);
        Transform2D launch = Launch(turn, flip);
        Vector2 scroll = Noise.Scroll * dt;
        float rate = Rate * dt;
        for (int left = ticks - 1; left >= 0; left--)
        {
            _noiseDrift += scroll;
            _rateAccumulator += rate;
            if (_rateAccumulator < 1f)
            {
                continue;
            }

            int owed = (int)_rateAccumulator;
            _rateAccumulator -= owed;

            // The last tick's own are all new, as after a step.
            _endingOrdered &= left > 0;
            ParticleFlight rest = new(left, dt, gravityStep, drag);
            for (int index = 0; index < owed; index++)
            {
                // Once a full pool has replaced all it held, those the stride spawned have aged and are next.
                _endingOrdered &= left == 0 || _ending.Count > 0;
                int slot = SpawnOne(Shape.Sample(_random), centre, centre, Vector2.Zero, (index + 0.5f) / owed, dt, launch);
                if (slot >= 0 && left > 0 && !Fly(ref _particles[slot], rest, zoneFrame))
                {
                    _alive--;
                    Array.Copy(_particles, slot + 1, _particles, slot, _alive - slot);
                    _endingOrdered = false;
                }
            }
        }
    }

    // Ages a particle over a flight and reports whether it lives. It meets the noise, a surface and the kill zone once.
    private bool Fly(ref Particle particle, in ParticleFlight flight, in Transform2D zoneFrame)
    {
        particle.Age += flight.Ticks;
        if (particle.Age >= particle.Lifetime)
        {
            return false;
        }

        Vector2 from = particle.Position;
        flight.Carry(ref particle.Position, ref particle.Velocity);
        particle.Rotation += particle.AngularVelocity * flight.Ticks;

        ParticleNoise noise = Noise;
        if (noise.Strength > 0f)
        {
            particle.Position += Swirl((uint)_particleStream, (from - _noiseDrift) / noise.Size, noise.Strength * flight.Seconds);
        }

        if (Collision.Mask is { } mask)
        {
            CollisionWorld2D world = Entity!.Scene.Physics.World;
            if (Collide(world, Collider2D.ResolveFilter(world, mask), Collision, from, ref particle.Position, ref particle.Velocity))
            {
                return false;
            }
        }

        return KillZone is not { } zone || !zone.Contains(zoneFrame.InverseTransformPoint(particle.Position));
    }
}
