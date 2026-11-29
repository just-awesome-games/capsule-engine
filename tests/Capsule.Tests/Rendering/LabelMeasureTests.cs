using System.Numerics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Rendering;

public sealed class LabelMeasureTests
{
    // A label measures another text as it would size showing it: cased by the run's language, its markup stripped,
    // and its lines spaced.
    [Theory]
    [InlineData("tr", "i", false, 0)]
    [InlineData(null, "i", false, 0)]
    [InlineData(null, "[color=#ff0000]ab[/color]", true, 0)]
    [InlineData(null, "ab\nab", false, 3)]
    public void Measure_IsTheContentSizeTheLabelWouldHaveShowingTheText(string? language, string text, bool rich, int spacing)
    {
        Label showing = Cased(text, rich, spacing);
        Label measuring = Cased("e", rich, spacing);
        using SimulationHost shown = FontFixtures.Shown(showing, new Run { Language = language });
        using SimulationHost measured = FontFixtures.Shown(measuring, new Run { Language = language });

        Assert.Equal(showing.ContentSize, measuring.Measure(text));
    }

    [Fact]
    public void Measure_LeavesTheShownTextAndItsSize()
    {
        Label label = new(FontFixtures.AlphabetFont(), "e");
        using SimulationHost host = FontFixtures.Shown(label);
        Vector2 before = label.ContentSize;

        Assert.NotEqual(before, label.Measure("ab\nab"));
        Assert.Equal("e", label.Text);
        Assert.Equal(before, label.ContentSize);
    }

    private static Label Cased(string text, bool rich, int spacing) =>
        new(FontFixtures.AlphabetFont(), text) { Case = TextCase.Upper, RichText = rich, LineSpacing = spacing };
}
