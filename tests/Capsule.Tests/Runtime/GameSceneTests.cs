using Capsule.Input;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Runtime;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tests.Scenes.Entities;
using Capsule.UI;
using static System.FormattableString;

namespace Capsule.Tests.Runtime;

// The game scene under the engine's host: it starts before the first scene, wraps each scene's step in its
// own through every transition and pause, stops last, and holds nothing in the world.
[Collection(LogSinkCollection.Name)]
public sealed class GameSceneTests
{
    // First is paused from its start, which holds its entity and none of the game scene's. The step of tick 1
    // asks for Second, which starts after the step and is the scene tick 2 runs. Both read the one game scene.
    [Fact]
    public void AHeadlessRun_StartsTheGameSceneFirst_WrapsEveryStepThroughATransitionAndAPause_AndStopsItLast()
    {
        List<string> events = [];
        List<Lifecycle> read = [];
        Lifecycle? game = null;

        Builder(events, run => read.Add(run.GameScene<Lifecycle>()))
            .WithGame(_ => game = new Lifecycle(events))
            .RunHeadless<First>(new InputScript().Wait(3).Build());

        Assert.Equal(
            [
                "game start", "First start",
                "game 0", "game entity 0", "First 0", "game late 0",
                "game 1", "game entity 1", "First 1", "game late 1", "Second start", "First stop",
                "game 2", "game entity 2", "Second 2", "game late 2", "Second stop",
                "game stop at 3",
            ],
            events);
        Assert.Equal(2, read.Count);
        Assert.All(read, seen => Assert.Same(game, seen));
    }

    [Fact]
    public void ASecondWithGame_Throws()
    {
        EngineBuilder builder = Builder([]).WithGame(_ => new Lifecycle([]));

        InvalidOperationException second = Assert.Throws<InvalidOperationException>(() => builder.WithGame(_ => new Lifecycle([])));

        Assert.Contains("Call WithGame once", second.Message, StringComparison.Ordinal);
    }

    // A collider throws as it joins, enabled or not. A world sprite, a light, and a screen root that sorts with the
    // world throw as the game scene's frame is built.
    [Theory]
    [InlineData(nameof(BoxCollider2D))]
    [InlineData(nameof(Collider2D.Enabled))]
    [InlineData(nameof(ColorRect))]
    [InlineData(nameof(PointLight))]
    [InlineData(nameof(ScreenEntity.SortsWithWorld))]
    public void TheGameScene_RefusesWhatBelongsInTheWorld(string held)
    {
        Run run = new();
        SceneFixtures.HookScene game = run.StartGame(static _ => new SceneFixtures.HookScene());
        using SimulationHost host = new(new SceneFixtures.Idle(), run: run);
        Entity entity = held == nameof(ScreenEntity.SortsWithWorld)
            ? new ScreenEntity(Anchor.TopLeft, default) { SortsWithWorld = true }
            : new EntityHierarchyFixtures.Node(default);
        entity.Add<Component>(held switch
        {
            nameof(BoxCollider2D) => new BoxCollider2D(new(4f, 4f)),
            nameof(Collider2D.Enabled) => new BoxCollider2D(new(4f, 4f)) { Enabled = false },
            nameof(PointLight) => new PointLight(),
            _ => new ColorRect(new(4f, 4f)),
        });

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
        {
            game.Add(entity);
            host.Step();
            _ = run.GameView;
        });

        Assert.Contains("game scene", refused.Message, StringComparison.Ordinal);
    }

    // End stops the game scene even when the current scene's stop throws.
    [Fact]
    public void EndingAHostWhoseSceneFailsToStop_StillStopsTheGameScene()
    {
        List<string> events = [];
        Run run = new();
        run.StartGame(_ => new Lifecycle(events));
        SimulationHost host = new(new FailsToStop(), run: run);

        Assert.Throws<InvalidOperationException>(host.End);

        Assert.Equal("game stop at 0", events[^1]);
    }

    [Fact]
    public void OpeningTheGameScenesTypeAsTheCurrentScene_Throws()
    {
        Run run = new();
        run.StartGame(static _ => new SceneFixtures.HookScene());

        InvalidOperationException opened = Assert.Throws<InvalidOperationException>(() => new SceneSimulation(new SceneFixtures.HookScene(), run: run));

        Assert.Contains("Run.GameScene", opened.Message, StringComparison.Ordinal);
    }

    // sceneStarts runs as each scene starts.
    private static EngineBuilder Builder(List<string> events, Action<Run>? sceneStarts = null) =>
        QuietEngine.Configure(
            [
                SceneRegistration.Plain(typeof(First), _ => new First(events, sceneStarts)),
                SceneRegistration.Plain(typeof(Second), _ => new Second(events, sceneStarts)),
            ]);

    private sealed class Lifecycle(List<string> events) : Scene
    {
        protected override void OnStart()
        {
            events.Add("game start");
            Add(new Ticker(events, "game entity"));
        }

        protected override void OnStep(in StepContext context) => events.Add(Invariant($"game {context.Tick}"));

        protected override void OnLateStep(in StepContext context) => events.Add(Invariant($"game late {context.Tick}"));

        protected override void OnStop() => events.Add(Invariant($"game stop at {Run.Tick}"));
    }

    private sealed class FailsToStop : Scene
    {
        protected override void OnStop() => throw new InvalidOperationException("FailsToStop was told to fail its stop.");
    }

    private sealed class Ticker(List<string> events, string name) : Entity
    {
        protected internal override void OnStep(in StepContext context) => events.Add(Invariant($"{name} {context.Tick}"));
    }

    private abstract class Reporting(List<string> events, Action<Run>? starts) : Scene
    {
        protected List<string> Events => events;

        protected override void OnStart()
        {
            events.Add($"{GetType().Name} start");
            starts?.Invoke(Run);
        }

        protected override void OnStep(in StepContext context) => events.Add(Invariant($"{GetType().Name} {context.Tick}"));

        protected override void OnStop() => events.Add($"{GetType().Name} stop");
    }

    private sealed class First(List<string> events, Action<Run>? starts) : Reporting(events, starts)
    {
        protected override void OnStart()
        {
            base.OnStart();
            Paused = true;
            Add(new Ticker(Events, "First entity"));
        }

        protected override void OnStep(in StepContext context)
        {
            base.OnStep(in context);
            if (context.Tick == 1)
            {
                Run.RequestScene<Second>();
            }
        }
    }

    private sealed class Second(List<string> events, Action<Run>? starts) : Reporting(events, starts);
}
