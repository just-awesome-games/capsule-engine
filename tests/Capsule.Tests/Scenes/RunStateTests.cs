using Capsule.Scenes;
using static System.FormattableString;

namespace Capsule.Tests.Scenes;

// A run built by hand starts, steps and stops its game scene as the engine's host does, and every scene
// reads the one game scene as Run.GameScene.
public sealed class RunStateTests
{
    [Fact]
    public void AStartedGame_IsWhatEverySceneReads_StepsAheadOfTheScene_AndStopsAfterIt()
    {
        List<string> events = [];
        Run run = new();
        Probe probe = run.StartGame(_ => new Probe(events));

        using (SimulationHost host = new(new Reader(events), run: run))
        {
            host.Step(2);
            Assert.Same(probe, ((Reader)host.Scene).Seen);
            host.End();
            host.End();
        }

        Assert.Same(probe, run.GameScene<Scene>());
        Assert.Equal(["game start", "Reader start", "game 0", "Reader 0", "game 1", "Reader 1", "Reader stop", "game stop"], events);
    }

    [Fact]
    public void AHostDisposedWithoutEnding_DoesNotStopTheGameScene()
    {
        List<string> events = [];
        Run run = new();
        run.StartGame(_ => new Probe(events));

        using (SimulationHost host = new(new Reader(events), run: run))
        {
            host.Step();
        }

        Assert.DoesNotContain("game stop", events);
    }

    [Fact]
    public void ReadingTheGame_ThrowsWithNoneStarted_AndOnTheWrongType()
    {
        Run run = new();

        InvalidOperationException none = Assert.Throws<InvalidOperationException>(() => run.GameScene<Probe>());
        Assert.Contains("WithGame", none.Message, StringComparison.Ordinal);

        run.StartGame(_ => new Probe([]));

        InvalidOperationException wrong = Assert.Throws<InvalidOperationException>(() => run.GameScene<Other>());
        Assert.Contains(nameof(Probe), wrong.Message, StringComparison.Ordinal);
    }

    // A second game, and a game started once the first scene has.
    [Fact]
    public void StartingTheGame_ThrowsWhenTheRunCannotTakeIt()
    {
        Run run = new();
        run.StartGame(_ => new Probe([]));
        InvalidOperationException second = Assert.Throws<InvalidOperationException>(() => run.StartGame(_ => new Probe([])));
        Assert.Contains("hold every run-wide object as a member of it", second.Message, StringComparison.Ordinal);

        Run started = new();
        using SimulationHost host = new(new SceneFixtures.Idle(), run: started);
        Assert.Throws<InvalidOperationException>(() => started.StartGame(_ => new Probe([])));
    }

    private sealed class Probe(List<string> events) : Scene
    {
        protected override void OnStart() => events.Add("game start");

        protected override void OnStep(in StepContext context) => events.Add(Invariant($"game {context.Tick}"));

        protected override void OnStop() => events.Add("game stop");
    }

    private sealed class Other : Scene;

    private sealed class Reader(List<string> events) : Scene
    {
        internal Probe? Seen { get; private set; }

        protected override void OnStart()
        {
            Seen = Run.GameScene<Probe>();
            events.Add("Reader start");
        }

        protected override void OnStep(in StepContext context) => events.Add(Invariant($"Reader {context.Tick}"));

        protected override void OnStop() => events.Add("Reader stop");
    }
}
