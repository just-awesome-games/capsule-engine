using System.Numerics;
using Capsule.Animation;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Particles;

/// <summary>
/// A <see cref="Renderer"/> that draws a fixed pool of particles simulated on the fixed step, each live one a
/// <see cref="SpriteIntent"/> when the emitter has a sprite and a <see cref="LightIntent"/> when <see cref="Light"/> is set.
/// </summary>
/// <remarks>
/// In <see cref="ParticleSpace.World"/> a particle moves on its own once spawned and does not follow the
/// entity. In <see cref="ParticleSpace.Local"/> it rides the entity's position, turn and mirror.
/// Neither space applies the entity's scale to a particle's motion or size.
/// <para>
/// The sign of the entity's world scale, <see cref="FlipX"/> and <see cref="FlipY"/> mirror each spawn: where
/// it starts, which way it launches and spins, and its frame. A particle keeps the mirror it spawned with.
/// Turning the entity round flips no particle already in the world.
/// </para>
/// <para>
/// The simulation is seeded from the run's seed, and two runs of one seed emit identical intents.
/// Particles draw in spawn order with the newest last. A spawn into a full pool replaces the live
/// particle nearest the end of its life and takes its place in that order.
/// </para>
/// </remarks>
/// <example>
/// An effect that outlives what asked for it is its own entity, removed once its last particle dies.
/// <code>
/// public sealed class SparkBurst : Entity
/// {
///     private readonly ParticleEmitter _emitter;
///
///     public SparkBurst(Vector2 position)
///         : base(position)
///     {
///         _emitter = new ParticleEmitter(Sprite.White, capacity: 8)
///         {
///             Lifetime = (0.15f, 0.35f),
///             Speed = (60f, 140f),
///             Spread = 360f,
///             Gravity = new Vector2(0f, 300f),
///             Scale = (1f, 2f),
///             ScaleOverLifetime = Curve.Linear(1f, 0f),
///             Color = Gradient.Linear(ColorRgba.Yellow, new ColorRgba(255, 255, 0, 0)),
///             Blend = BlendMode.Additive,
///             RemovesEntityWhenFinished = true,
///         };
///         Add(_emitter);
///         _emitter.Emit(6);
///     }
/// }
/// </code>
/// </example>
public sealed partial class ParticleEmitter : Renderer
{
    // The top byte is set. A particle stream then never collides with a stream a game mints from its own
    // small integer domain.
    private const ulong ParticleStreamBase = 0xFF00_0000_0000_0000UL;

    private readonly Particle[] _particles;
    // A particle's frames: a clip's, whose timing FrameMode reads, or still pictures, which play as a looping clip a
    // step a frame. Both are null on an emitter built from its capacity alone, which draws only its lights.
    private readonly SpriteClip? _clip;
    private readonly Sprite[]? _pictures;
    private readonly float _boundsRadius;

    // Built with the emitter and seeded as it starts. An emitter built ahead for a pool then starts without allocating.
    private readonly RandomSource _random = new();
    private ulong _particleStream;

    // Live particles fill the front of the pool in spawn order.
    private int _alive;
    private bool _prewarmed;
    private bool _prewarming;

    // Whether a particle that died as it spawned is bursting. Two emitters bursting into each other end here.
    private bool _bursting;
    private bool _started;

    // Set from joining a scene to leaving it. A queued add can give the entity its scene before this.
    private bool _inScene;

    // Whether a particle has spawned in this life. A burst finishes only after it has.
    private bool _spawned;

    // Whether the last Emitting write in a scene this life was false. It leaves the emitter nothing to wait for.
    private bool _stopped;
    private bool _emitting = true;

    // Where the entity stood at the last step, as motion in a late step reaches the scene's previous transform before
    // this emitter steps. Valid while _measured, and until a teleport moves the entity.
    private Transform2D _measuredFrom;
    private bool _measured;
    private int _measuredTeleports;

    // The frame the next particle takes under FrameMode.InOrderAtSpawn, from the first in each life.
    private int _nextFrame;
    private float _rateAccumulator;
    private float _distanceAccumulator;

    // How far the noise field has drifted at its Scroll since the emitter joined the scene.
    private Vector2 _noiseDrift;

    // An Emit before OnStart has no transform or random source yet, and one out of a scene has no stream
    // for its next life. OnStart or the next join spawns each waiting call in order, at its own point. A
    // call spawns at least one particle, and a pool holds as many calls as particles. A call past that
    // joins the last.
    private readonly PendingEmit[] _pending;
    private int _pendingCalls;

    // The world points this step's particles died at, built with EmitOnDeath. The bursts wait for the pool to
    // compact: one that comes back into this emitter through another's death at spawn then lands after the survivors.
    private Vector2[]? _deaths;

    // The slots of a full pool's aged particles, nearest the end of life first. The first spawn to replace one since
    // they last aged orders them all, and each after it takes the next without a scan.
    private readonly PriorityQueue<int, (float NegatedAge, int Slot)> _ending;
    private bool _endingOrdered;

    // The box over every live particle's previous and current position, inflated only when Bounds is
    // read. Each step rebuilds it and every spawn extends it.
    private bool _hasBounds;
    private Vector2 _boundsMin;
    private Vector2 _boundsMax;

    // The largest scale magnitude of any live particle. A particle keeps its spawn scale when Scale changes. Each step
    // rebuilds it over the survivors and every spawn grows it.
    private float _boundsScale;

    /// <summary>The pool's fixed size, set at construction.</summary>
    public int Capacity { get; }

    /// <summary>Where live particles are kept, <see cref="ParticleSpace.World"/> by default and fixed at construction.</summary>
    /// <exception cref="InvalidOperationException">The space is <see cref="ParticleSpace.Local"/> on an emitter with a <see cref="Collision"/>.</exception>
    public ParticleSpace Space
    {
        get;
        init
        {
            RequireCollidable(value, Collision);
            field = value;
        }
    }

    /// <summary>The point in the entity's own space the emit shape is centred on, placed as <see cref="SpriteRenderer.Offset"/> is. Zero by default.</summary>
    public Vector2 Offset { get; set; }

    /// <summary>Where a particle starts, about <see cref="Offset"/>. <see cref="EmitShape.Point"/> by default.</summary>
    public EmitShape Shape { get; set; }

    /// <summary>
    /// The launch cone's centre line in the entity's own space, <see cref="Vector2.UnitX"/> by default.
    /// Zero launches uniformly over the full circle.
    /// </summary>
    /// <remarks>
    /// Any non-zero length works. The entity's world rotation and the sign of its world scale turn and
    /// mirror the direction at spawn.
    /// </remarks>
    public Vector2 Direction { get; set; } = Vector2.UnitX;

    /// <summary>The cone's full width about <see cref="Direction"/>, in degrees, drawn uniformly. Zero launches along <see cref="Direction"/>.</summary>
    public float Spread
    {
        get;
        set => field = Guard.InRange(value, 0f, 360f, nameof(value));
    }

    /// <summary>The launch speed, in units per second along the drawn direction. Zero by default.</summary>
    public FloatRange Speed { get; set; }

    /// <summary>
    /// Speed added at launch along the line from the shape's centre to the spawn point, in units per
    /// second with negative inward, zero by default.
    /// </summary>
    /// <remarks>A particle spawned on the shape's centre gets none.</remarks>
    public FloatRange RadialSpeed { get; set; }

    /// <summary>
    /// Seconds a particle lives, one by default. The drawn value rounds up to whole steps at spawn, one
    /// step at least.
    /// </summary>
    /// <remarks>Under <see cref="FrameMode.Clip"/> a non-looping clip ends a particle sooner if it runs out first.</remarks>
    public FloatRange Lifetime { get; set; } = new(1f, 1f);

    /// <summary>
    /// A shape in the entity's own space where a particle dies in the step that moves it inside or onto its edge,
    /// before it draws there. Null by default, which kills none.
    /// </summary>
    /// <remarks>
    /// Each step places it as <see cref="Offset"/> is, in either <see cref="Space"/>: it follows the entity's
    /// position, turn, mirror and scale, and <see cref="FlipX"/> and <see cref="FlipY"/> mirror it, though the
    /// entity's scale still sizes no particle's motion. A particle spawned inside it draws there until its first
    /// step.
    /// </remarks>
    public Shape2D? KillZone
    {
        get;
        set
        {
            if (value is { } shape)
            {
                Shape2D.RequireBuilt(shape, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// What a particle does when its move meets something in the scene's <see cref="Scene.Collision"/> world.
    /// Collides with nothing by default.
    /// </summary>
    /// <exception cref="InvalidOperationException">The emitter's <see cref="Space"/> is <see cref="ParticleSpace.Local"/>, where particles never collide.</exception>
    public ParticleCollision Collision
    {
        get;
        set
        {
            RequireCollidable(Space, value);
            field = value;
        }
    }

    /// <summary>The swirling field every live particle drifts through. Off by default.</summary>
    /// <remarks>Under <see cref="ParticleSpace.Local"/> the field rides the entity.</remarks>
    public ParticleNoise Noise { get; set; }

    /// <summary>A burst another emitter spawns where each particle of this one dies. None by default.</summary>
    /// <remarks>
    /// A particle dies when its life runs out, in the <see cref="KillZone"/> or on a <see cref="ParticleCollision.Kill"/>,
    /// and the burst is centred on the world point it died at. <see cref="SubEmission.Cause"/> keeps it to one of the
    /// three. A <see cref="ParticleCollision.Bounce"/> is no death. <see cref="Clear"/>, a full pool's replacement,
    /// leaving the scene and the prewarm burst nothing. Two emitters may burst into each other, but a
    /// death at spawn never sets off another in the same emitter. A burst into an emitter that has not started or is
    /// out of a scene is dropped. When the burst's emitter shares this emitter's entity, this one finishes only once
    /// that one has nothing alive.
    /// </remarks>
    /// <exception cref="ArgumentException">The burst is into this emitter.</exception>
    public SubEmission EmitOnDeath
    {
        get;
        set
        {
            if (value.Into == this)
            {
                throw new ArgumentException("An emitter cannot burst into itself on death. Emit into a second emitter.", nameof(value));
            }

            if (value.Into is not null)
            {
                _deaths ??= new Vector2[Capacity];
            }

            field = value;
        }
    }

    /// <summary>Acceleration on every live particle, in units per second squared along world directions in either <see cref="Space"/>, zero by default.</summary>
    public Vector2 Gravity { get; set; }

    /// <summary>Velocity drag per second, applied as <c>velocity *= max(0, 1 - Damping * dt)</c> each step. Zero by default.</summary>
    public float Damping
    {
        get;
        set => field = Guard.NonNegative(value, nameof(value));
    }

    /// <summary>The spawn rotation about the frame's pivot, in degrees. Zero by default.</summary>
    public FloatRange Rotation { get; set; }

    /// <summary>The spin drawn at spawn, in degrees per second. Zero by default.</summary>
    public FloatRange AngularVelocity { get; set; }

    /// <summary>The spawn multiplier on the frame's texel size. One by default.</summary>
    public FloatRange Scale { get; set; } = new(1f, 1f);

    /// <summary>
    /// A factor on the spawn <see cref="Scale"/>, read at the particle's age fraction from 0 to 1.
    /// A constant one by default.
    /// </summary>
    /// <remarks>A default <see cref="Curve"/> reads zero and hides every particle.</remarks>
    public Curve ScaleOverLifetime { get; set; } = Curve.Constant(1f);

    /// <summary>The tint read at the particle's age fraction from 0 to 1. White by default.</summary>
    public Gradient Color { get; set; }

    /// <summary>
    /// How a particle plays the constructor's clip, <see cref="Particles.FrameMode.Clip"/> by default and
    /// <see cref="Particles.FrameMode.RandomAtSpawn"/> for an emitter built from pictures.
    /// </summary>
    /// <remarks>A new value reaches live particles on their next draw. A particle's life is fixed at its spawn.</remarks>
    public FrameMode FrameMode { get; set; }

    /// <summary>
    /// Whether each new particle is mirrored left to right about the entity's origin, as a negative X scale on
    /// the entity would mirror it: <see cref="Offset"/>, the <see cref="Shape"/>, <see cref="Direction"/>, its spin
    /// and its frame.
    /// </summary>
    /// <remarks><see cref="Gravity"/> is a world direction and never mirrors. A live particle keeps the mirror it spawned with.</remarks>
    public bool FlipX { get; set; }

    /// <summary>Whether each new particle is mirrored top to bottom about the entity's origin, as <see cref="FlipX"/> mirrors it left to right.</summary>
    public bool FlipY { get; set; }

    /// <summary>
    /// The fraction of the emitter's own velocity that a particle spawned by <see cref="Rate"/> or
    /// <see cref="RateOverDistance"/> inherits, zero by default.
    /// </summary>
    /// <remarks>It has no effect in <see cref="ParticleSpace.Local"/>, where particles already move with the entity.</remarks>
    public float InheritVelocity
    {
        get;
        set => field = Guard.Finite(value, nameof(value));
    }

    /// <summary>How every particle's sprite blends with what is already drawn. <see cref="BlendMode.Alpha"/> by default.</summary>
    /// <remarks>It has no effect on <see cref="Light"/>, which always adds into the frame's light.</remarks>
    public BlendMode Blend { get; set; }

    /// <summary>The light every live particle adds into the frame's light. Null by default, which adds none.</summary>
    /// <remarks>
    /// Each light takes its particle's drawn position, turn, mirror and scale, and its colour from <see cref="Color"/>.
    /// The emitter's own sprites are multiplied by the light they add unless their entity is <see cref="Entity.Unlit"/>.
    /// The screen layer is never lit, and an emitter with a light under a <see cref="UI.ScreenEntity"/> throws as it draws.
    /// </remarks>
    public ParticleLight? Light { get; set; }

    /// <summary>
    /// Whether <see cref="Rate"/> and <see cref="RateOverDistance"/> spawn, true by default.
    /// <see cref="Emit(int)"/> spawns either way.
    /// </summary>
    /// <remarks>
    /// Setting it to false while the entity is in a scene ends the emitter's run, whether or not it was on, and lets
    /// <see cref="IsFinished"/> turn true once nothing is alive. Setting it before the entity joins a scene does not.
    /// The value survives removal. A pooled emitter returns as its last life left it.
    /// </remarks>
    public bool Emitting
    {
        get => _emitting;

        set
        {
            // A write counts, not a change: a reused emitter keeps the false its last life ended with.
            _stopped = !value && _inScene;
            _emitting = value;
        }
    }

    /// <summary>Particles spawned per second while <see cref="Emitting"/>, zero by default. A fractional remainder carries to the next step.</summary>
    public float Rate
    {
        get;
        set => field = Guard.NonNegative(value, nameof(value));
    }

    /// <summary>
    /// Particles spawned per unit the entity travels in the world while <see cref="Emitting"/>, in either
    /// <see cref="Space"/>, zero by default.
    /// </summary>
    /// <remarks>A fractional remainder carries to the next step.</remarks>
    public float RateOverDistance
    {
        get;
        set => field = Guard.NonNegative(value, nameof(value));
    }

    /// <summary>
    /// Seconds of <see cref="Rate"/> emission simulated in the emitter's first step. Zero, the default,
    /// starts empty.
    /// </summary>
    /// <remarks>
    /// Read once, on the first step after the emitter joins a scene, and only while <see cref="Emitting"/>.
    /// The prewarm holds the emitter still. <see cref="RateOverDistance"/> spawns nothing during it.
    /// <para>
    /// It goes back no further than the longest life. One longer than 60 steps moves its particles in 60 strides of
    /// several, and spawns all that the steps would. A stride flies a particle as the steps would, but meets the
    /// <see cref="Noise"/>, the <see cref="KillZone"/> and a <see cref="ParticleCollision.Kill"/> once. It can pass a zone
    /// thinner than itself. A full pool may replace other particles than the steps would. Particles that
    /// <see cref="ParticleCollision.Bounce"/> prewarm every step.
    /// </para>
    /// </remarks>
    public float PrewarmSeconds
    {
        get;
        set => field = Guard.NonNegative(value, nameof(value));
    }

    /// <summary>
    /// Whether the emitter removes its entity from the scene when it finishes. False by default.
    /// </summary>
    /// <remarks>
    /// The emitter calls <see cref="Scene.Remove(Entity)"/> on its own entity in the step that finds
    /// <see cref="IsFinished"/>, and the removal lands at that step's end. A pooled entity starts
    /// unfinished when reused. The setting survives removal.
    /// <para>
    /// An emitter that spawns on its own never removes its entity while <see cref="Emitting"/>. A hold by
    /// <see cref="Scene.Freeze(int)"/> or <see cref="Scene.Paused"/> delays the removal by as many steps as
    /// the hold lasts.
    /// </para>
    /// </remarks>
    public bool RemovesEntityWhenFinished { get; set; }

    /// <summary>Creates an emitter whose particles draw one still frame for their whole life.</summary>
    /// <param name="sprite">The frame every particle draws.</param>
    /// <param name="capacity">The pool's fixed size, the most particles alive at once.</param>
    public ParticleEmitter(Sprite sprite, int capacity)
        : this(capacity, null, [sprite])
    {
    }

    /// <summary>
    /// Creates an emitter whose particles each draw one of <paramref name="pictures"/> for their whole life, picked at
    /// random at spawn unless <see cref="FrameMode"/> deals them in turn.
    /// </summary>
    /// <param name="pictures">The frames a particle picks from. A clip's frames passed here lose its timing.</param>
    /// <param name="capacity">The pool's fixed size, the most particles alive at once.</param>
    public ParticleEmitter(ReadOnlySpan<Sprite> pictures, int capacity)
        : this(capacity, null, pictures.IsEmpty
            ? throw new ArgumentException("Expected at least one picture. Pass the frames a particle picks from.", nameof(pictures))
            : pictures.ToArray()) =>
        FrameMode = FrameMode.RandomAtSpawn;

    /// <summary>Creates an emitter whose particles draw no sprite and only add their <see cref="Light"/>.</summary>
    /// <param name="capacity">The pool's fixed size, the most particles alive at once.</param>
    public ParticleEmitter(int capacity)
        : this(capacity, null, null)
    {
    }

    /// <summary>Creates an emitter whose particles draw <paramref name="clip"/>'s frames as <see cref="FrameMode"/> says.</summary>
    /// <param name="clip">The frames every particle draws, each held for its own steps by default.</param>
    /// <param name="capacity">The pool's fixed size, the most particles alive at once.</param>
    public ParticleEmitter(SpriteClip clip, int capacity)
        : this(capacity, clip ?? throw new ArgumentNullException(nameof(clip)), null)
    {
    }

    private ParticleEmitter(int capacity, SpriteClip? clip, Sprite[]? pictures)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);

        _clip = clip;
        _pictures = pictures;
        _boundsRadius = LargestReach(Frames);
        Capacity = capacity;
        _particles = new Particle[capacity];
        _pending = new PendingEmit[capacity];
        _ending = new(capacity);
    }

    /// <summary>How many particles are alive now.</summary>
    public int Alive => _alive;

    /// <summary>
    /// Whether the emitter has spawned a particle or was turned off in a scene, none is alive, and none will spawn
    /// without an <see cref="Emit(int)"/>: <see cref="Emitting"/> is false, or <see cref="Rate"/> and
    /// <see cref="RateOverDistance"/> are zero.
    /// </summary>
    /// <remarks>
    /// An emitter placed off, or waiting for an <see cref="Emit(int)"/>, stays unfinished until it spawns or is turned
    /// off in the scene. Removal from the scene clears it. A reused emitter finishes only after it spawns again or is
    /// turned off again. An <see cref="EmitOnDeath"/> emitter on the same entity must have nothing alive too.
    /// </remarks>
    public bool IsFinished =>
        (_spawned || _stopped)
        && _pendingCalls == 0
        && _alive == 0
        && (!Emitting || (Rate == 0f && RateOverDistance == 0f))
        && (EmitOnDeath.Into is not { } into || into.Entity != Entity || into.Alive == 0);

    /// <summary>
    /// The rect covering every live particle's last move, grown by the farther of the largest frame's reach and its
    /// <see cref="Light"/>'s at the largest scale. Empty with nothing alive.
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            if (!_hasBounds)
            {
                return default;
            }

            Vector2 min = _boundsMin;
            Vector2 max = _boundsMax;
            if (Space == ParticleSpace.Local)
            {
                // The local box placed through both frames covers every position a draw interpolates.
                PlaceBox(Frame(PreviousRenderTransform), Frame(RenderTransform), ref min, ref max);
            }

            return Rect.FromCorners(min, max).Grown(BoundsRadius);
        }
    }

    // The farthest any live particle's sprite or light reaches from its position, at the largest scale it draws at.
    private float BoundsRadius => MathF.Max(_boundsRadius, LightReach(Light)) * _boundsScale * ScaleOverLifetime.Reach;

    private ReadOnlySpan<Sprite> Frames => _clip is not null ? _clip.Frames : _pictures;

    /// <summary>
    /// Spawns <paramref name="count"/> particles now, at <see cref="Shape"/> about <see cref="Offset"/>,
    /// placed by the entity's transform at this call.
    /// </summary>
    /// <remarks>It waits and spreads as <see cref="Emit(int, Vector2)"/> describes.</remarks>
    /// <param name="count">How many to spawn. Zero or fewer spawns nothing.</param>
    public void Emit(int count) => Emit(count, Offset);

    /// <summary>
    /// Spawns <paramref name="count"/> particles now, at <see cref="Shape"/> centred on
    /// <paramref name="at"/> in the entity's own space. On an unmoved root entity, <paramref name="at"/>
    /// is a world point.
    /// </summary>
    /// <remarks>
    /// Before the emitter has started, or while it is out of a scene, the spawn waits and is placed at the
    /// transform the entity starts or joins with. Waiting calls spawn in call order, each at its own point,
    /// up to <see cref="Capacity"/> calls. A call past that adds its count to the last waiting call and
    /// spawns at that call's point.
    /// <para>On a ring <see cref="Shape"/> the particles spread evenly round the rim from one drawn start, and on an arc evenly across it.</para>
    /// </remarks>
    /// <param name="count">How many to spawn. Zero or fewer spawns nothing.</param>
    /// <param name="at">Where the shape is centred, instead of <see cref="Offset"/>.</param>
    public void Emit(int count, Vector2 at)
    {
        if (count <= 0)
        {
            return;
        }

        if (!_started || !_inScene)
        {
            if (_pendingCalls == _pending.Length)
            {
                PendingEmit last = _pending[_pendingCalls - 1];
                _pending[_pendingCalls - 1] = last with { Count = last.Count + count };
            }
            else
            {
                _pending[_pendingCalls++] = new PendingEmit(count, at);
            }

            return;
        }

        SpawnImmediate(count, at);
    }

    /// <summary>
    /// Removes every live particle, drops the fractional <see cref="Rate"/> and
    /// <see cref="RateOverDistance"/> remainders, and cancels every <see cref="Emit(int)"/> call waiting
    /// for the emitter to start or join a scene.
    /// </summary>
    public void Clear()
    {
        _alive = 0;
        _endingOrdered = false;
        _boundsScale = 0f;
        _pendingCalls = 0;
        _rateAccumulator = 0f;
        _distanceAccumulator = 0f;
        _hasBounds = false;
    }

    /// <inheritdoc/>
    protected internal override void OnAddedToScene()
    {
        base.OnAddedToScene();

        // Reserved in scene-add order, which does not depend on when the scene starts. Run is not
        // readable yet for an entity a scene document composes.
        _particleStream = Entity!.Scene.NextParticleStream();
        _inScene = true;

        // A rejoining emitter does not start again. It draws its new stream from the start, as a new emitter
        // would, and the spawn it queued while out of the scene is the first draw.
        if (_started)
        {
            _random.Reset(Entity.Scene.RunOrNull?.Random.Seed ?? _random.Seed, ParticleStreamBase ^ _particleStream);
            SpawnPending();
        }
    }

    /// <inheritdoc/>
    protected internal override void OnStart()
    {
        base.OnStart();

        _random.Reset(Run.Random.Seed, ParticleStreamBase ^ _particleStream);
        _started = true;
        SpawnPending();
    }

    /// <summary>Clears every particle and the prewarm. A reused emitter starts its next life as a new one would.</summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        base.OnRemovedFromScene();

        Clear();
        _inScene = false;
        _spawned = false;
        _stopped = false;
        _measured = false;
        _nextFrame = 0;
        _prewarmed = false;
        _noiseDrift = Vector2.Zero;
    }

    /// <inheritdoc/>
    protected internal override void CollectAssets(AssetCollection assets)
    {
        ArgumentNullException.ThrowIfNull(assets);

        foreach (Sprite frame in Frames)
        {
            assets.Add(frame);
        }

        if (Light is { } light)
        {
            assets.Add(light.Sprite);
        }
    }

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Alive", Alive);
        panel.Field("Capacity", Capacity);
        panel.Field("Rate", Rate);
        panel.Toggle("Emitting", Emitting, on => Emitting = on);
        panel.Command("Emit 10", () => Emit(10));

        base.OnDebugPanel(panel);
    }

    private static void RequireCollidable(ParticleSpace space, in ParticleCollision collision)
    {
        if (space == ParticleSpace.Local && collision.Mask is not null)
        {
            throw new InvalidOperationException("A particle in Local space never collides. Use World space for an emitter with a Collision.");
        }
    }

    private struct Particle
    {
        internal Vector2 Position;
        internal Vector2 PreviousPosition;
        internal Vector2 Velocity;
        internal float Rotation;
        internal float PreviousRotation;
        internal float AngularVelocity;
        internal int Age;
        internal int Lifetime;
        internal float Scale;
        internal int SpriteIndex;
        internal bool FlipX;
        internal bool FlipY;

        // The scene's StepsBegun when this particle spawned.
        internal int SpawnStep;
    }

    // One Emit call waiting for the emitter to start or join a scene.
    private readonly record struct PendingEmit(int Count, Vector2 At);
}
