using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Physics;
using Capsule.Scenes;

namespace Capsule.Particles;

public sealed partial class ParticleEmitter
{
    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        float dt = context.DeltaSeconds;

        Transform2D current = RenderTransform;
        Entity entity = Entity!;
        Transform2D previous = _measured && _measuredTeleports == entity.Teleports ? _measuredFrom : PreviousRenderTransform;
        _measuredFrom = current;
        _measuredTeleports = entity.Teleports;
        _measured = true;

        if (!_prewarmed)
        {
            _prewarmed = true;

            if (PrewarmSeconds > 0f && Emitting && dt > 0f)
            {
                Prewarm(dt, current);
            }
        }

        Step(dt, previous, current);

        if (RemovesEntityWhenFinished && IsFinished)
        {
            Entity!.Scene.Remove(Entity);
        }
    }

    // Ages, integrates and spawns one tick, real or prewarmed. A prewarm's stride does the same for several at once.
    private void Step(float dt, in Transform2D previous, in Transform2D current)
    {
        _hasBounds = false;
        bool local = Space == ParticleSpace.Local;
        Transform2D turn = Turn(current);
        Vector2 gravityStep = GravityStep(turn, dt);
        float drag = Drag(dt);

        bool kills = KillZone.HasValue;
        Shape2D zone = KillZone.GetValueOrDefault();
        Transform2D zoneFrame = kills ? ZoneFrame(current) : default;

        // The noise field is read in lattice cells.
        ParticleNoise noise = Noise;
        bool swirls = noise.Strength > 0f;
        float perCell = swirls ? 1f / noise.Size : 0f;
        Vector2 noiseDrift = _noiseDrift;
        _noiseDrift += noise.Scroll * dt;
        uint noiseChannel = (uint)_particleStream;

        ParticleCollision collision = Collision;
        CollisionWorld2D? world = null;
        CollisionFilter filter = default;
        if (collision.Mask is { } mask)
        {
            world = Entity!.Scene.Physics.World;
            filter = Collider2D.ResolveFilter(world, mask);
        }

        SubEmission burst = _prewarming ? default : EmitOnDeath;
        Vector2[]? deaths = burst.Into is null ? null : _deaths;
        int died = 0;
        Transform2D deathFrame = local ? Frame(current) : Transform2D.Identity;
        _boundsScale = 0f;

        // Survivors move down over the dead in order, one run of them at a time. Draw order never
        // changes between steps.
        // A particle spawned this step, such as by the entity's own OnStep, first draws as spawned.
        int step = Entity!.Scene.StepsBegun;
        int live = 0;
        int run = 0;
        for (int index = 0; index < _alive; index++)
        {
            ref Particle particle = ref _particles[index];
            if (particle.SpawnStep == step)
            {
                Survive(particle);
                continue;
            }

            ParticleDeath death = ParticleDeath.Expiry;
            particle.Age++;
            if (particle.Age < particle.Lifetime)
            {
                particle.PreviousPosition = particle.Position;
                particle.PreviousRotation = particle.Rotation;
                particle.Velocity += gravityStep;
                particle.Velocity *= drag;
                particle.Position += particle.Velocity * dt;
                particle.Rotation += particle.AngularVelocity;

                if (swirls)
                {
                    particle.Position += Swirl(noiseChannel, (particle.PreviousPosition - noiseDrift) * perCell, noise.Strength * dt);
                }

                if (world is not null && Collide(world, filter, collision, particle.PreviousPosition, ref particle.Position, ref particle.Velocity))
                {
                    death = ParticleDeath.Collision;
                }
                else if (kills && zone.Contains(zoneFrame.InverseTransformPoint(particle.Position)))
                {
                    death = ParticleDeath.KillZone;
                }
                else
                {
                    Survive(particle);
                    continue;
                }
            }

            // Expired or killed, it leaves the live set the same way.
            if (deaths is not null && burst.Answers(death))
            {
                deaths[died++] = local ? deathFrame.TransformPoint(particle.Position) : particle.Position;
            }

            Array.Copy(_particles, run, _particles, live, index - run);
            live += index - run;
            run = index + 1;
        }

        Array.Copy(_particles, run, _particles, live, _alive - run);
        _alive = live + _alive - run;
        _endingOrdered = false;

        for (int index = 0; index < died; index++)
        {
            burst.Into!.BurstAt(burst.Count, deaths![index]);
        }

        Vector2 displacement = current.Position - previous.Position;
        Vector2 emitterVelocity = dt > 0f && !local ? displacement / dt : Vector2.Zero;

        int rateCount = 0;
        int distanceCount = 0;
        if (Emitting)
        {
            _rateAccumulator += Rate * dt;
            rateCount = (int)MathF.Floor(MathF.Max(0f, _rateAccumulator));
            _rateAccumulator -= rateCount;

            _distanceAccumulator += RateOverDistance * displacement.Length();
            distanceCount = (int)MathF.Floor(MathF.Max(0f, _distanceAccumulator));
            _distanceAccumulator -= distanceCount;
        }

        int owed = rateCount + distanceCount;
        if (owed > 0)
        {
            // A local particle spawns in the entity's frame, which carries the move.
            Vector2 flip = Flip;
            Vector2 offset = Offset * flip;
            Vector2 previousCentre = local ? LocalCentre(offset, current) : previous.TransformPoint(offset);
            Vector2 currentCentre = local ? previousCentre : current.TransformPoint(offset);
            Transform2D launch = Launch(turn, flip);

            for (int index = 0; index < owed; index++)
            {
                float f = (index + 0.5f) / owed;
                SpawnOne(Shape.Sample(_random), previousCentre, currentCentre, emitterVelocity, f, dt, launch);
            }
        }
    }

    // Gravity pulls a world direction. A local particle takes it in the entity's current frame.
    private Vector2 GravityStep(in Transform2D turn, float dt) =>
        Space == ParticleSpace.Local ? turn.InverseTransformPoint(Gravity * dt) : Gravity * dt;

    // The share of its velocity a particle keeps each step.
    private float Drag(float dt) => MathF.Max(0f, 1f - (Damping * dt));

    // The kill zone tests a particle in the entity's own space, through the frame that places Offset.
    private Transform2D ZoneFrame(in Transform2D current) => Space == ParticleSpace.Local
        ? new Transform2D(Vector2.Zero, 0f, Vector2.Abs(current.Scale) * Flip)
        : current.With(current.Position, current.Scale * Flip);

    private void SpawnPending()
    {
        int calls = _pendingCalls;
        _pendingCalls = 0;
        for (int call = 0; call < calls; call++)
        {
            (int count, Vector2 at) = _pending[call];
            SpawnImmediate(count, at);
        }
    }

    private void SpawnImmediate(int count, Vector2 at)
    {
        if (count <= 0)
        {
            return;
        }

        EmitShape shape = Shape;
        float spreadStart = shape.SpreadsBursts ? shape.BurstStart(_random) : 0f;

        Transform2D current = RenderTransform;
        Vector2 flip = Flip;
        Vector2 flipped = at * flip;
        Vector2 centre = Space == ParticleSpace.Local ? LocalCentre(flipped, current) : current.TransformPoint(flipped);
        Transform2D launch = Launch(Turn(current), flip);

        // An emitter that already started may join a scene that has no run yet.
        float dt = (float)(Entity!.Scene.RunOrNull?.StepSeconds ?? (1.0 / StepContext.DefaultStepHertz));

        for (int index = 0; index < count; index++)
        {
            Vector2 sample = shape.SpreadsBursts ? shape.BurstPoint(spreadStart, index, count) : shape.Sample(_random);
            SpawnOne(sample, centre, centre, Vector2.Zero, 0.5f, dt, launch);
        }
    }

    // A death burst centred on a world point, now or never. The point goes into the entity's own space unmirrored,
    // which the spawn's placement mirrors back to where it was. A zero scale axis places every point at zero on it,
    // which is where the burst centres on that axis.
    private void BurstAt(int count, Vector2 world)
    {
        if (_started && _inScene)
        {
            Vector2 at = RenderTransform.InverseTransformPoint(world);
            SpawnImmediate(count, new Vector2(float.IsFinite(at.X) ? at.X : 0f, float.IsFinite(at.Y) ? at.Y : 0f) * Flip);
        }
    }

    // Places one particle at fraction f of the centre's move, offset by its shape sample. The launch is
    // drawn in the entity's unit frame, and launch mirrors it and, in World space, turns it into the world.
    // Returns its slot, or -1 for one that died at once.
    private int SpawnOne(Vector2 sample, Vector2 previousCentre, Vector2 currentCentre, Vector2 emitterVelocity, float f, float dt, in Transform2D launch)
    {
        Vector2 localDirection = Direction == Vector2.Zero
            ? Rotate(Vector2.UnitX, float.DegreesToRadians(_random.Range(0f, 360f)))
            : Rotate(Direction / Direction.Length(), float.DegreesToRadians(_random.Range(-Spread / 2f, Spread / 2f)));
        Vector2 velocity = localDirection * _random.Range(Speed);

        // Drawn only when set. An effect without it keeps its random stream.
        if (RadialSpeed != default)
        {
            float radialSpeed = _random.Range(RadialSpeed);
            if (sample != Vector2.Zero)
            {
                velocity += Vector2.Normalize(sample) * radialSpeed;
            }
        }

        Vector2 origin;
        if (Space == ParticleSpace.Local)
        {
            origin = currentCentre + (sample * launch.Scale);
            velocity *= launch.Scale;
        }
        else
        {
            origin = DeterministicMath.Lerp(previousCentre, currentCentre, f) + launch.TransformPoint(sample);
            velocity = launch.TransformPoint(velocity) + (InheritVelocity * emitterVelocity);
        }

        float lifetimeSeconds = _random.Range(Lifetime);
        int lifetimeTicks = LifetimeTicks(lifetimeSeconds, dt);

        float rotationDegrees = _random.Range(Rotation);
        float angularVelocityDegreesPerSecond = _random.Range(AngularVelocity);
        float scale = _random.Range(Scale);

        int frameCount = Frames.Length;
        int spriteIndex = 0;
        if (frameCount > 1 && FrameMode == FrameMode.RandomAtSpawn)
        {
            spriteIndex = _random.Range(0, frameCount);
        }
        else if (FrameMode == FrameMode.InOrderAtSpawn && frameCount > 0)
        {
            spriteIndex = _nextFrame;
            _nextFrame = (_nextFrame + 1) % frameCount;
        }

        // A mirror conjugates the spin, as it does a child entity's turn.
        float spin = launch.Mirrored ? -1f : 1f;

        Vector2 previous = origin - (velocity * f * dt);
        Vector2 position = origin + (velocity * (1f - f) * dt);
        _spawned = true;

        // The spawn's first part-step is a move like any other. One that meets a surface dies before it takes a
        // slot, or starts on the surface.
        if (Collision.Mask is { } mask)
        {
            CollisionWorld2D world = Entity!.Scene.Physics.World;
            if (Collide(world, Collider2D.ResolveFilter(world, mask), Collision, origin, ref position, ref velocity))
            {
                if (!_prewarming && !_bursting && EmitOnDeath.Into is { } into && EmitOnDeath.Answers(ParticleDeath.Collision))
                {
                    BurstOnce(into, position);
                }

                return -1;
            }
        }

        int slot = _alive < _particles.Length ? _alive++ : NearestEnd();
        ref Particle particle = ref _particles[slot];

        particle.Velocity = velocity;
        particle.Rotation = spin * float.DegreesToRadians(rotationDegrees);
        particle.PreviousRotation = particle.Rotation;
        particle.AngularVelocity = spin * float.DegreesToRadians(angularVelocityDegreesPerSecond) * dt;
        particle.Age = 0;
        particle.Lifetime = lifetimeTicks;
        particle.Scale = scale;
        _boundsScale = MathF.Max(_boundsScale, MathF.Abs(scale));
        particle.SpriteIndex = spriteIndex;
        particle.FlipX = launch.Scale.X < 0f;
        particle.FlipY = launch.Scale.Y < 0f;
        particle.Position = position;
        particle.PreviousPosition = previous;
        // A prewarmed particle counts as spawned the step before. Later prewarm ticks then age it.
        particle.SpawnStep = (Entity!.SceneOrNull?.StepsBegun ?? 0) - (_prewarming ? 1 : 0);

        ExtendBounds(particle.PreviousPosition, particle.Position);

        return slot;
    }

    // A clip that ends takes its particle with it.
    private int LifetimeTicks(float seconds, float dt)
    {
        int ticks = Math.Max(1, (int)MathF.Ceiling(seconds / MathF.Max(dt, 1e-6f)));

        return FrameMode == FrameMode.Clip && _clip is { Loop: false } clip ? Math.Min(ticks, clip.Duration) : ticks;
    }

    // Bursts for a particle that died as it spawned. Any that this sets off in turn dies without one.
    private void BurstOnce(ParticleEmitter into, Vector2 position)
    {
        _bursting = true;
        try
        {
            into.BurstAt(EmitOnDeath.Count, position);
        }
        finally
        {
            _bursting = false;
        }
    }

    // Keeps a particle that lives on through this step in its bounds.
    private void Survive(in Particle particle)
    {
        ExtendBounds(particle.PreviousPosition, particle.Position);
        _boundsScale = MathF.Max(_boundsScale, MathF.Abs(particle.Scale));
    }

    private void ExtendBounds(Vector2 previous, Vector2 current)
    {
        Vector2 lower = Vector2.Min(previous, current);
        Vector2 upper = Vector2.Max(previous, current);

        _boundsMin = _hasBounds ? Vector2.Min(_boundsMin, lower) : lower;
        _boundsMax = _hasBounds ? Vector2.Max(_boundsMax, upper) : upper;
        _hasBounds = true;
    }

    // A spawn into a full pool replaces the particle nearest the end of its life, the greatest
    // Age / Lifetime, and the first of equals. It is the least visible loss, and a spawn is never silently
    // swallowed. Once every particle is new, the first makes way.
    private int NearestEnd()
    {
        if (!_endingOrdered)
        {
            _endingOrdered = true;
            _ending.Clear();
            for (int index = 0; index < _particles.Length; index++)
            {
                ref Particle particle = ref _particles[index];
                if (particle.Age > 0)
                {
                    _ending.Enqueue(index, (-(float)particle.Age / particle.Lifetime, index));
                }
            }
        }

        return _ending.TryDequeue(out int nearest, out _) ? nearest : 0;
    }

    private Vector2 Flip => new(FlipX ? -1f : 1f, FlipY ? -1f : 1f);

    // What mirrors and turns a spawn. A local particle takes only the flip, since the entity's frame carries the rest.
    private Transform2D Launch(in Transform2D turn, Vector2 flip) =>
        Space == ParticleSpace.Local ? turn.With(Vector2.Zero, flip) : turn.With(Vector2.Zero, turn.Scale * flip);

    // The transform's position, turn and mirror at unit size: the frame a local particle moves in.
    private static Transform2D Frame(in Transform2D transform) => transform.With(transform.Position, Mirror(transform.Scale));

    // The transform's turn and mirror at unit size about the origin: the frame a launch is drawn in.
    private static Transform2D Turn(in Transform2D transform) => transform.With(Vector2.Zero, Mirror(transform.Scale));

    // Casts a particle's move from a point to where it now stands, and reports whether it dies. A hit ends the
    // move: a kill dies on the surface, and a bounce stands a skin off it with its velocity turned. It and Swirl
    // stay out of line. An emitter without either feature then steps its particles in a tight loop.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Collide(CollisionWorld2D world, CollisionFilter filter, in ParticleCollision collision, Vector2 from, ref Vector2 position, ref Vector2 velocity)
    {
        if (!world.SegmentCast(from, position, filter, out RayHit2D hit))
        {
            return false;
        }

        if (collision.Kills)
        {
            position = hit.Point;

            return true;
        }

        // The skin keeps the next step's ray from starting inside the surface.
        position = hit.Point + (hit.Normal * CollisionTolerance.ContactSkin);
        float into = Vector2.Dot(velocity, hit.Normal);
        if (into < 0f)
        {
            Vector2 normal = hit.Normal * into;
            velocity = ((velocity - normal) * (1f - collision.Friction)) - (normal * collision.Bounciness);
        }

        return false;
    }

    // The noise field's push over one step at a point in lattice cells: the curl of the field's value, which flows
    // round its hills and never into a sink.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector2 Swirl(uint channel, Vector2 cell, float reach)
    {
        Vector2 slope = ValueNoise.Slope(channel, cell);

        return new Vector2(slope.Y, -slope.X) * reach;
    }

    private static Vector2 Mirror(Vector2 scale) => new(scale.X < 0f ? -1f : 1f, scale.Y < 0f ? -1f : 1f);

    // The shape centre in the unit frame. A local particle there lands where a world spawn would.
    private static Vector2 LocalCentre(Vector2 at, in Transform2D transform) => at * Vector2.Abs(transform.Scale);

    private static Vector2 Rotate(Vector2 v, float radians)
    {
        float cos = DeterministicMath.Cos(radians);
        float sin = DeterministicMath.Sin(radians);

        return new Vector2((v.X * cos) - (v.Y * sin), (v.X * sin) + (v.Y * cos));
    }
}
