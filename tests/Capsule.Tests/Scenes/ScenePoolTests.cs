using System.Numerics;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Scenes;

[Collection(LogSinkCollection.Name)]
public sealed class ScenePoolTests : IDisposable
{
    private static readonly TextureHandle ShotTexture = new("pooled/shot", ".png");
    private static readonly TextureHandle SparkTexture = new("pooled/spark", ".png");

    // Each scene holds two guns declaring seven shots between them, then any entities a row adds. A collector
    // re-enters the running collection, which keeps its limit for the gun after it.
    public static TheoryData<Func<Scene>, int> Limits => new()
    {
        { () => Armed(new LimitedScene(4)), 4 },
        { () => Armed(new LimitedScene(6, 3)), 3 },
        { () => Armed(new LimitedScene(20)), 7 },
        { () => Armed(new LimitedScene(4), new Gun(int.MaxValue)), 4 },
        { () => Armed(new LimitedScene(4) { DeclaresFirst = 9 }), 4 },
        {
            () =>
            {
                LimitedScene scene = new(4);
                return Armed(scene, new Collector(scene), new Gun(capacity: 9));
            },
            4
        },
    };

    public void Dispose() => Log.UseSink(null);

    // Reading the preloads twice leaves the pool at the sum, not twice it.
    [Fact]
    public void Declarations_BuildOneScenePoolAtTheSumOfTheirCapacitiesAndPreloadIt()
    {
        Scene scene = new();
        scene.Add(new Gun(capacity: 2));
        scene.Add(new Gun(capacity: 5));

        scene.CollectPreloads();
        AssetCollection preloads = scene.CollectPreloads();

        EntityPool<Shot> pool = scene.Pool<Shot>();
        Assert.Same(pool, scene.Pool<Shot>());
        Assert.Equal(7, pool.Available);
        Assert.True(preloads.Contains(ShotTexture));
    }

    [Theory]
    [MemberData(nameof(Limits))]
    public void ASceneLimit_CapsTheSumOfDeclarations_AndTheSmallestWins(Func<Scene> armed, int capacity)
    {
        Scene scene = armed();

        scene.CollectPreloads();

        Assert.Equal(capacity, scene.Pool<Shot>().Capacity);
    }

    [Fact]
    public void ALimitFromAnEntity_Throws()
    {
        Scene scene = new();
        scene.Add(new Limiter());

        Assert.Throws<InvalidOperationException>(() => scene.CollectPreloads());
    }

    [Fact]
    public void ALimitWithNoDeclaration_BuildsNoPool()
    {
        Scene scene = new LimitedScene(4);

        scene.CollectPreloads();

        Assert.Empty(scene.Pools.All);
    }

    // Each of the two idle shots declares three sparks.
    [Fact]
    public void AnEntityIdleInAForwardedPool_SizesTheScenePoolItDeclares()
    {
        Scene scene = new();
        scene.Add(new Launcher());
        scene.CollectPreloads();

        Assert.Equal(6, scene.Pool<Spark>().Capacity);
    }

    // An echo declares the pool that holds it, whether taken into the scene or idle. Five is the Echoer's
    // one beside the echoes' four, which every echo declares and the taken one reaches twice.
    [Fact]
    public void PooledEntitiesDeclaringTheirOwnPool_AddTheirCapacityOnceBesideOtherDeclarations()
    {
        Scene scene = new();
        scene.Add(new Echoer());
        scene.Add(scene.Pool<Echo>().Take());

        using SimulationHost host = new(scene);

        Assert.Equal(5, scene.Pool<Echo>().Capacity);
    }

    [Fact]
    public void APoolGrownAfterItWasCollected_HasItsNewEntitiesDeclare()
    {
        Scene scene = new ChainScene();

        scene.CollectPreloads();

        Assert.Equal(2, scene.Pool<ChainB>().Capacity);
        Assert.Equal(2, scene.Pool<ChainC>().Capacity);
    }

    [Fact]
    public void PoolsDeclaringEachOther_SettleWithTheBackDeclarationCountedOnce()
    {
        Scene scene = new CycleScene();

        scene.CollectPreloads();

        Assert.Equal(2, scene.Pool<CycleA>().Capacity);
        Assert.Equal(2, scene.Pool<CycleB>().Capacity);
    }

    // The first read fails after reaching the spark, and the second reaches both entities.
    [Fact]
    public void AFailedCollection_LeavesTheNextOneReachingEveryEntity()
    {
        Scene scene = new();
        scene.Add(new Spark());
        scene.Add(new FailsOnce());

        Assert.Throws<InvalidOperationException>(() => scene.CollectPreloads());
        AssetCollection preloads = scene.CollectPreloads();

        Assert.True(preloads.Contains(SparkTexture));
        Assert.True(preloads.Contains(ShotTexture));
    }

    // A hook between two reaches of one pooled shot collects another scene that forwards the same pool. That
    // scene's shot declares its sparks, and the running collection still counts its own shot once.
    [Fact]
    public void ACollectionInsideAHook_ReachesWhatTheRunningOneReached_WhichStillDeclaresOnce()
    {
        EntityPool<SparkingShot> shots = new(() => new SparkingShot(), capacity: 1);
        Scene inner = new();
        inner.Add(new Forwarder(shots));
        Scene outer = new();
        outer.Add(new Forwarder(shots));
        outer.Add(new Collector(inner));
        outer.Add(new Forwarder(shots));

        outer.CollectPreloads();

        Assert.Equal(3, inner.Pool<Spark>().Capacity);
        Assert.Equal(3, outer.Pool<Spark>().Capacity);
    }

    // One scene's collection re-enters it through the other scene's hook, and the lone scene's through its own.
    // Each re-entry finds the collector the running collection reached, and the read ends.
    [Fact]
    public void ACollectionReenteringARunningScene_SkipsWhatThatSceneReached()
    {
        Scene first = new();
        Scene second = new();
        Scene lone = new();
        first.Add(new Collector(second));
        second.Add(new Collector(first));
        lone.Add(new Collector(lone));

        first.CollectPreloads();
        lone.CollectPreloads();
    }

    private static Scene Armed(Scene scene, params Entity[] more)
    {
        scene.Add(new Gun(capacity: 2));
        scene.Add(new Gun(capacity: 5));
        foreach (Entity entity in more)
        {
            scene.Add(entity);
        }

        return scene;
    }

    private sealed class Limiter() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.PoolLimit<Shot>(capacity: 4);
    }

    private sealed class LimitedScene(params int[] limits) : Scene
    {
        // How many shots the scene itself declares, ahead of its limits.
        internal int DeclaresFirst { get; init; }

        protected internal override void CollectAssets(AssetCollection assets)
        {
            if (DeclaresFirst > 0)
            {
                assets.Pool<Shot>(DeclaresFirst);
            }

            foreach (int limit in limits)
            {
                assets.PoolLimit<Shot>(limit);
            }
        }
    }

    // Declares B before A. A grows B after the collection first walked B.
    private sealed class ChainScene : Scene
    {
        protected internal override void CollectAssets(AssetCollection assets)
        {
            assets.Pool<ChainB>(capacity: 1);
            assets.Pool<ChainA>(capacity: 1);
        }
    }

    private sealed class ChainA() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<ChainB>(capacity: 1);
    }

    private sealed class ChainB() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<ChainC>(capacity: 1);
    }

    private sealed class ChainC() : Entity(Vector2.Zero);

    private sealed class CycleScene : Scene
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<CycleA>(capacity: 1);
    }

    private sealed class CycleA() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<CycleB>(capacity: 1);
    }

    private sealed class CycleB() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<CycleA>(capacity: 1);
    }

    private sealed class Gun(int capacity) : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<Shot>(capacity);
    }

    private sealed class FailsOnce() : Entity(Vector2.Zero)
    {
        private bool _failed;

        protected internal override void CollectAssets(AssetCollection assets)
        {
            if (!_failed)
            {
                _failed = true;
                throw new InvalidOperationException("The first collection fails here.");
            }

            assets.Add(ShotTexture);
        }
    }

    private sealed class Forwarder(EntityPool<SparkingShot> shots) : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => shots.CollectAssets(assets);
    }

    private sealed class Collector(Scene other) : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => other.CollectPreloads();
    }

    // Holds its own pool of shots that each burst into sparks from the scene's pool.
    private sealed class Launcher() : Entity(Vector2.Zero)
    {
        private readonly EntityPool<SparkingShot> _shots = new(() => new SparkingShot(), capacity: 2);

        protected internal override void CollectAssets(AssetCollection assets) => _shots.CollectAssets(assets);
    }

    private sealed class SparkingShot() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<Spark>(capacity: 3);
    }

    private sealed class Echoer() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<Echo>(capacity: 1);
    }

    // Each echo declares the pool of its own type that holds it.
    private sealed class Echo() : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<Echo>(capacity: 4);
    }

    private sealed class Shot : Entity
    {
        public Shot()
            : base(Vector2.Zero) => Add(new SpriteRenderer(new Sprite(ShotTexture, new TextureRegion(0, 0, 1, 1))));
    }

    private sealed class Spark : Entity
    {
        public Spark()
            : base(Vector2.Zero) => Add(new SpriteRenderer(new Sprite(SparkTexture, new TextureRegion(0, 0, 1, 1))));
    }
}
