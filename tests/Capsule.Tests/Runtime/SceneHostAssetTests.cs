using System.Numerics;
using Capsule.Assets;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using static Capsule.Tests.Runtime.SceneHostFixtures;
using static Capsule.Tests.Scenes.SceneFixtures;

namespace Capsule.Tests.Runtime;

public sealed class SceneHostAssetTests
{
    private static readonly TextureHandle First = new("first", ".png");

    private static readonly TextureHandle Shared = new("shared", ".png");

    private static readonly TextureHandle Nested = new("nested/second", ".png");

    [Fact]
    public void ATransition_PreparesTheIncomingScenesAssetsBeforeStoppingTheOutgoingScene()
    {
        List<string> order = [];

        Scene Resolve(in SceneTransition target) => target.SceneType == typeof(MenuTextures)
            ? new MenuTextures(order)
            : new ArenaTextures();

        using SceneHost host = new(ToScene<MenuTextures>(), Resolve, new Run());
        host.PrepareAssets = assets => order.Add("prepare:" + Names(assets.Textures));

        host.Step(Step(0));

        Assert.IsType<ArenaTextures>(host.Scene);
        Assert.Equal(["prepare:nested/second,shared", "menu.stop"], order);
    }

    [Fact]
    public void TheOpeningSceneATransitionAndARestart_PrepareWhatTheirPayloadDeclares()
    {
        using SceneHost host = new(ToScene<DeclaresFromPayload>(new Tag("north")), (in SceneTransition _) => new DeclaresFromPayload(), new Run());
        List<string> prepared = [];
        host.PrepareAssets = assets => prepared.Add(Names(assets.Textures));

        host.PrepareInitialAssets();
        host.Run.RequestScene<DeclaresFromPayload>(new Tag("south"));
        host.Step(Step(0));
        host.Run.RequestRestart();
        host.Step(Step(1));

        Assert.Equal(["north", "south", "south"], prepared);
        Assert.Equal(["south"], ((DeclaresFromPayload)host.Scene).Collected);
    }

    [Fact]
    public void ATransitionWhoseAssetsCannotBePrepared_ReleasesTheResolvedSceneAndKeepsTheCurrentOne()
    {
        List<string> lifecycle = [];
        RejectedArenaTextures? resolved = null;

        Scene Resolve(in SceneTransition target)
        {
            if (target.SceneType == typeof(MenuTextures))
            {
                return new MenuTextures([]);
            }

            resolved = new RejectedArenaTextures(lifecycle);
            return resolved;
        }

        using SceneHost host = new(ToScene<MenuTextures>(), Resolve, new Run());
        host.PrepareAssets = static assets =>
        {
            if (assets.Textures.Count > 0)
            {
                throw new InvalidDataException("decode failed");
            }
        };

        Assert.Throws<InvalidDataException>(() => host.Step(Step(0)));

        Assert.IsType<MenuTextures>(host.Scene);
        Assert.NotNull(resolved);
        Assert.Empty(resolved.Entities.ToArray());
        Assert.Null(resolved.Entity.SceneOrNull);
        Assert.Empty(lifecycle);
    }

    [Fact]
    public void TheInitialScene_PreparesOnceWhatItHeldBeforeItStarted()
    {
        using SceneHost host = new(ToScene<AddsOnStart>(), (in SceneTransition _) => new AddsOnStart(), new Run());
        List<string> prepared = [];
        host.PrepareAssets = assets => prepared.Add(Names(assets.Textures));

        host.PrepareInitialAssets();
        host.PrepareInitialAssets();

        Assert.Equal(["first"], prepared);
    }

    [Fact]
    public void AnInitialSceneWhoseAssetsCannotBeCollected_IsReleasedAndTheFailurePropagates()
    {
        List<string> lifecycle = [];
        RejectedInitialScene scene = new(lifecycle);

        Assert.Throws<InvalidDataException>(() => new SceneHost(ToScene<RejectedInitialScene>(), (in SceneTransition _) => scene, new Run()));

        Assert.Empty(scene.Entities.ToArray());
        Assert.Null(scene.Entity.SceneOrNull);
        Assert.Empty(lifecycle);
    }

    [Fact]
    public void DisposingTheHost_ReleasesItsSceneAssets()
    {
        SceneHost host = new(ToScene<HookScene>(), (in SceneTransition _) => new HookScene(), new Run());
        List<int> preparedCounts = [];
        host.PrepareAssets = assets => preparedCounts.Add(assets.Textures.Count);

        host.Dispose();

        Assert.Equal([0], preparedCounts);
    }

    // The game scene's assets join the opening scene's exchange, every prefetch and every boundary's, as the game
    // scene stands at each. A prefetched scene's boundary takes what the game scene holds by then.
    [Fact]
    public void TheGameScenesAssets_AsTheyStand_AreInEveryExchange()
    {
        Run run = new();
        HookScene game = run.StartGame(static _ => new HookScene());
        Declares shared = game.Add(new Declares(Shared));
        using SceneHost host = new(ToScene<DeclaresFromPayload>(new Tag("north")), (in SceneTransition _) => new DeclaresFromPayload(), run);
        List<string> prepared = [];
        host.PrepareAssets = assets => prepared.Add(Names(assets.Textures));
        host.PrefetchAssets = assets => prepared.Add("prefetch:" + Names(assets.Textures));

        host.PrepareInitialAssets();
        run.PrefetchScene<DeclaresFromPayload>(new Tag("south"));
        host.Step(Step(0));
        game.Add(new Declares(First));
        game.Remove(shared);
        run.RequestScene<DeclaresFromPayload>(new Tag("south"));
        host.Step(Step(1));

        Assert.Equal(["north,shared", "prefetch:shared,south", "first,south"], prepared);
    }

    private static string Names(IReadOnlyList<TextureHandle> handles) =>
        string.Join(",", handles.Select(static handle => handle.Name).Order(StringComparer.Ordinal));

    // A scene of the game scene's type is refused before the boundary exchanges any asset.
    [Fact]
    public void OpeningTheGameScenesType_IsRefusedBeforeTheExchange()
    {
        Run run = new();
        run.StartGame(static _ => new HookScene());
        using SceneHost host = new(
            ToScene<DeclaresFromPayload>(new Tag("north")),
            (in SceneTransition target) => target.SceneType == typeof(HookScene) ? new HookScene() : new DeclaresFromPayload(),
            run);
        List<string> prepared = [];
        host.PrepareAssets = assets => prepared.Add(Names(assets.Textures));

        host.PrepareInitialAssets();
        run.RequestScene<HookScene>();

        Assert.Throws<InvalidOperationException>(() => host.Step(Step(0)));
        Assert.Equal(["north"], prepared);
    }

    private sealed class Declares(TextureHandle texture) : Entity
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Add(texture);
    }

    private sealed class MenuTextures(List<string> order) : Scene
    {
        protected internal override void CollectAssets(AssetCollection assets) =>
            assets.Add([First, Shared]);

        protected override void OnStep(in StepContext context) => Run.RequestScene<ArenaTextures>();

        protected override void OnStop() => order.Add("menu.stop");
    }

    private sealed class AddsOnStart : Scene
    {
        internal AddsOnStart() => Add(new Holds(First));

        protected override void OnStart() => Add(new Holds(Nested));
    }

    private sealed class RejectedInitialScene : Scene
    {
        internal FailsToCollect Entity { get; }

        internal RejectedInitialScene(List<string> lifecycle)
        {
            Entity = new FailsToCollect(lifecycle);
            Add(Entity);
        }

        protected override void OnStart() => throw new InvalidOperationException("A rejected scene must not start.");
    }

    private sealed class FailsToCollect(List<string> lifecycle) : Entity(Vector2.Zero)
    {
        protected internal override void OnAddedToScene() => lifecycle.Add("entity+");

        protected internal override void OnRemovedFromScene() => lifecycle.Add("entity-");

        protected internal override void CollectAssets(AssetCollection assets) => throw new InvalidDataException("declaration failed");
    }

    private sealed class Holds(TextureHandle texture) : Entity(Vector2.Zero)
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Add(texture);
    }

    private sealed class ArenaTextures : Scene
    {
        protected internal override void CollectAssets(AssetCollection assets) =>
            assets.Add([Shared, Nested]);
    }

    private sealed class RejectedArenaTextures : Scene
    {
        internal LifecycleEntity Entity { get; }

        internal RejectedArenaTextures(List<string> lifecycle)
        {
            Entity = new LifecycleEntity(lifecycle);
            Entity.Add(new LifecycleComponent(lifecycle));
            Add(Entity);
        }

        protected internal override void CollectAssets(AssetCollection assets) =>
            assets.Add([Shared, Nested]);

        protected override void OnStart() => throw new InvalidOperationException("A rejected scene must not start.");

        protected override void OnStop() => throw new InvalidOperationException("A rejected scene must not stop.");
    }

    private sealed class LifecycleEntity(List<string> lifecycle) : Entity(Vector2.Zero)
    {
        protected internal override void OnAddedToScene() => lifecycle.Add("entity+");

        protected internal override void OnRemovedFromScene() => lifecycle.Add("entity-");
    }

    private sealed class LifecycleComponent(List<string> lifecycle) : Component
    {
        protected internal override void OnAddedToScene() => lifecycle.Add("component+");

        protected internal override void OnRemovedFromScene() => lifecycle.Add("component-");
    }
}
