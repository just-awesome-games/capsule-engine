using System.Numerics;
using Capsule.Assets;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Allocation;

public sealed class ReparentAllocationTests
{
    private const int Period = 60;

    // The first step builds the scene's first frame. The first reparent lands well after it.
    private const int WarmupSteps = 3;

    // The first scene runs every code path. The second starts with empty collections and is measured from its fourth step.
    [Fact]
    public void AReparentEverySecond_AllocatesNothing_FromTheFirstOne()
    {
        _ = Run(new Launcher());
        Launcher launcher = new();
        long bytes = Run(launcher);

        Assert.True(launcher.Launches >= 10);
        Assert.Equal(0, bytes);
    }

    // More leaves and returns than the root list has room for dead entries, all inside one step. The traveller holds a
    // child, and each write then also checks its tree for what only the screen applies.
    [Fact]
    public void ALeaveAndReturnBurstInOneStep_AllocatesNothing()
    {
        _ = RunBurst();

        Assert.Equal(0, RunBurst());
    }

    // Each start moves a peer and gives the ones still waiting new places, which orders the wait again.
    [Fact]
    public void AStartThatMovesAPeer_AllocatesNothing()
    {
        _ = RunStarts();

        Assert.Equal(0, RunStarts());
    }

    private static long RunStarts()
    {
        EntityPool<Mover> movers = new(static () => new Mover(), capacity: 8);
        SceneFixtures.HookScene scene = new(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(1000f, 1000f)));
        scene.Add(new SceneFixtures.PoolForwarder<Mover>(movers));
        int steps = 0;
        scene.Add(new SceneFixtures.Watcher(_ =>
        {
            if (++steps <= WarmupSteps)
            {
                return;
            }

            // Half the pool leaves room for the places the moved peers left.
            Mover? last = null;
            while (movers.Active < 4)
            {
                last = scene.Add(movers.Take().After(last));
            }
        }));
        using SimulationHost host = new(scene);

        return Measure(host, Period);
    }

    private static long RunBurst()
    {
        Entity parent = new EntityHierarchyFixtures.Node(Vector2.Zero);
        Entity traveller = new EntityHierarchyFixtures.Node(Vector2.Zero);
        _ = new Entity(traveller, Vector2.Zero);
        int steps = 0;
        SceneFixtures.HookScene scene = new(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(1000f, 1000f)));
        scene.Add(parent);
        scene.Add(traveller);
        scene.Add(new EntityHierarchyFixtures.Node(Vector2.Zero));
        scene.Add(new SceneFixtures.Watcher(_ =>
        {
            int cycles = ++steps <= WarmupSteps ? 1 : 16;
            for (int cycle = 0; cycle < cycles; cycle++)
            {
                traveller.Parent = parent;
                traveller.Parent = null;
            }
        }));
        using SimulationHost host = new(scene);

        return Measure(host, Period);
    }

    private static long Run(Launcher launcher)
    {
        SceneFixtures.HookScene scene = new(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(1000f, 1000f)));
        scene.Add(launcher);
        scene.Add(new SceneFixtures.Watcher(_ => launcher.Cycle()));
        using SimulationHost host = new(scene);

        return Measure(host, Period * 10);
    }

    // The bytes of every step after the warm-up, each with the frame built after it.
    private static long Measure(SimulationHost host, int steps) => StepMeasurement.Bytes(host, WarmupSteps, steps - WarmupSteps);

    // Starts once, and takes the peer added before it as a child.
    private sealed class Mover() : Entity(Vector2.Zero)
    {
        private Mover? _peer;

        internal Mover After(Mover? peer)
        {
            _peer = peer;
            return this;
        }

        protected internal override void OnStart()
        {
            if (_peer is not null)
            {
                _peer.Parent = this;
            }
        }
    }

    private sealed class Shot : Entity
    {
        internal Shot()
            : base(Vector2.Zero)
        {
            Add(new BoxCollider2D(new Vector2(4f, 4f)));
            Add(new SpriteRenderer(SceneFixtures.Frame(4, 4)));
        }
    }

    private sealed class Launcher() : Entity(new Vector2(50f, 50f))
    {
        private readonly EntityPool<Shot> _shots = new(static () => new Shot(), capacity: 1);
        private Shot? _shot;
        private int _steps;

        internal int Launches { get; private set; }

        protected internal override void CollectAssets(AssetCollection assets) => _shots.CollectAssets(assets);

        internal void Cycle()
        {
            _steps++;
            if (_shot is null)
            {
                _shot = _shots.Take();
                _shot.Parent = this;
                return;
            }

            if (_steps % Period == 0)
            {
                _shot.Parent = null;
                Launches++;
            }
            else if (_steps % Period == Period / 2)
            {
                _shot.Parent = this;
            }
        }
    }
}
