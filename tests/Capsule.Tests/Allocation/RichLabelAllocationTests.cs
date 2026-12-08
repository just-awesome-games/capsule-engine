using System.Runtime.CompilerServices;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Rendering;

namespace Capsule.Tests.Allocation;

public sealed class RichLabelAllocationTests
{
    // One label draws unchanged every step. The other is rewritten every step from a span and rebuilds
    // its layout each time. The buffers it grew on the first passes serve the rest.
    [Fact]
    public void ARichLabel_DrawsAndRebuildsItsLayoutAllocatingNothingOnceWarm()
    {
        Label steady = new(FontFixtures.Font(), "AB [color=#ff0000]A[color=#00ff00]B[/color][/color] [[A") { RichText = true };
        Label rewritten = new(FontFixtures.Font(), string.Empty) { RichText = true };

        Scene scene = new();
        scene.Add(new Rewriter(steady, rewritten));
        using SceneSimulation simulation = new(scene);

        StepSample[] samples = StepMeasurement.Measure(simulation, warmupSteps: 100, measuredSteps: 400);

        StepMeasurement.AssertNoAllocation(samples);
        Assert.True(samples[^1].Render.Visible > 0);
    }

    // A cased label rewritten every step from a span, in a language with its own casing rules, cases each
    // rebuild into the buffers it grew on the first passes.
    [Fact]
    public void ACasedLabel_RebuildsItsLayoutAllocatingNothingOnceWarm()
    {
        Label steady = new(FontFixtures.Font(), "ab [color=#ff0000]ba[/color]") { RichText = true, Case = TextCase.Upper };
        Label rewritten = new(FontFixtures.Font(), string.Empty) { Case = TextCase.Upper };

        Scene scene = new();
        scene.Add(new Rewriter(steady, rewritten));
        using SceneSimulation simulation = new(scene, null, new Run { Language = "tr" });

        StepSample[] samples = StepMeasurement.Measure(simulation, warmupSteps: 100, measuredSteps: 400);

        StepMeasurement.AssertNoAllocation(samples);
        Assert.True(samples[^1].Render.Visible > 0);
    }

    // A label shown a longer text grows each layout buffer once, to the text's length, and allocates none of the
    // smaller ones doubling up to it would.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALabelShownALongerText_GrowsItsLayoutBuffersOnce(bool rich)
    {
        const int Length = 500;
        string text = new('A', Length);
        Label label = new(FontFixtures.Font(), "A") { RichText = rich };
        using SimulationHost host = FontFixtures.Shown(label);
        _ = label.ContentSize;

        long before = StepMeasurement.Start();
        label.Text = text;
        _ = label.ContentSize;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        // A rich text strips into a character buffer of its own as well.
        long buffers = Length * (Unsafe.SizeOf<LabelGlyph>() + (rich ? sizeof(char) : 0));
        Assert.InRange(bytes, buffers, buffers + 1024);
    }

    // A window of a long text's lines grows the glyph buffer for the lines it shows, not for the whole text.
    [Fact]
    public void ALabelShowingOneLineOfALongText_GrowsItsGlyphBufferOnlyForThatLine()
    {
        const int Length = 500;
        string text = "A\n" + new string('A', Length);
        Label label = new(FontFixtures.Font(), "A") { MaxLines = 1 };
        using SimulationHost host = FontFixtures.Shown(label);
        _ = label.ContentSize;

        long before = StepMeasurement.Start();
        label.Text = text;
        _ = label.ContentSize;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(bytes < Length * Unsafe.SizeOf<LabelGlyph>() / 2, $"one shown line allocated {bytes} bytes");
    }

    private sealed class Rewriter : Entity
    {
        private readonly Label _rewritten;
        private int _step;

        internal Rewriter(Label steady, Label rewritten)
        {
            _rewritten = rewritten;
            Add(steady);
            Add(rewritten);
        }

        protected internal override void OnStep(in StepContext context) =>
            _rewritten.SetText((_step++ & 1) == 0 ? "AB [color=#00ff00]AB[/color]" : "[color=#ff00ff]B[/color] A [color=#ff0000]BA");
    }
}
