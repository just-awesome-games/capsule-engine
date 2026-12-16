using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Rendering;
using Capsule.Tests.Scenes;
using Capsule.UI;

namespace Capsule.Tests.Allocation;

public sealed class GameSceneAllocationTests
{
    // The game scene steps around the scene's step, and its frame builds after the scene's, with a label it
    // rewrites every step.
    [Fact]
    public void AGameSceneWithAScreenLayer_AllocatesNothingPerStep()
    {
        Run run = StageWorkload.Defaults;
        run.StartGame(static _ => new Clocked());
        using SimulationHost host = new(new SceneFixtures.Idle(), run: run);

        long bytes = StepMeasurement.Bytes(step =>
        {
            host.Step();
            _ = host.Simulation.View;
            _ = run.GameView;
        });

        Assert.Equal(0, bytes);
    }

    private sealed class Clocked : Scene
    {
        protected override void OnStart() => Add(new Clock());
    }

    private sealed class Clock() : ScreenEntity(Anchor.TopRight, default)
    {
        private readonly Label _time = new(FontFixtures.Font());

        protected internal override void OnStart() => Add(_time);

        protected internal override void OnLateStep(in StepContext context)
        {
            Span<char> text = stackalloc char[20];
            _ = context.Tick.TryFormat(text, out int written);
            _time.SetText(text[..written]);
        }
    }
}
