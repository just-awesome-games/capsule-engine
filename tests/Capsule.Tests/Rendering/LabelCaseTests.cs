using System.Globalization;
using Capsule.Input;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Rendering;

public sealed class LabelCaseTests
{
    [Theory]
    [InlineData(TextCase.AsWritten, "aB")]
    [InlineData(TextCase.Upper, "AB")]
    [InlineData(TextCase.Lower, "ab")]
    public void Case_ChangesWhatDraws_AndLeavesTheTextAsWritten(TextCase textCase, string drawn)
    {
        Label label = new(FontFixtures.AlphabetFont(), "aB") { Case = textCase };

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal(drawn, FontFixtures.Describe(host, FontFixtures.AlphabetFont(), FontFixtures.Alphabet));
        Assert.Equal("aB", label.Text);
    }

    [Fact]
    public void ACasedLabel_MeasuresAsItsCasedText()
    {
        Label cased = new(FontFixtures.AlphabetFont(), "ab") { Case = TextCase.Upper };
        Label written = new(FontFixtures.AlphabetFont(), "AB");

        using SimulationHost host = FontFixtures.Shown(cased);
        using SimulationHost other = FontFixtures.Shown(written);

        Assert.Equal(written.ContentSize, cased.ContentSize);
    }

    [Fact]
    public void ARichTextsTags_KeepTheirOwnCase()
    {
        Label label = new(FontFixtures.AlphabetFont(), "[color=#ff0000]a[/color]b") { RichText = true, Case = TextCase.Upper };

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal("AB", FontFixtures.Describe(host, FontFixtures.AlphabetFont(), FontFixtures.Alphabet));
        Assert.Equal(new ColorRgba(255, 0, 0), host.Simulation.View.Sprites[0].Color);
    }

    [Theory]
    [InlineData(null, "I")]
    [InlineData("tr", "İ")]
    public void EachCharacter_TakesTheActiveLanguagesRules(string? language, string drawn)
    {
        Label label = new(FontFixtures.AlphabetFont(), "i") { Case = TextCase.Upper };

        using SimulationHost host = FontFixtures.Shown(label, new Run { Language = language });
        host.Step();

        Assert.Equal(drawn, FontFixtures.Describe(host, FontFixtures.AlphabetFont(), FontFixtures.Alphabet));
    }

    // A culture's first casing call loads its rules, which takes milliseconds. Resolved as the language applies, they
    // cost a boot or a language change, never the first cased label to lay out during play.
    [Fact]
    public void ALanguagesCasingRules_ResolveAsTheLanguageApplies()
    {
        Run run = new() { Language = "tr" };

        Assert.Equal("tr", run.Casing.CultureName);
    }

    [Fact]
    public void AButtonsName_TakesTheCase()
    {
        Label label = new(FontFixtures.AlphabetFont()) { Case = TextCase.Upper };
        label.SetText(Key.LeftShift);

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal("LEFT SHIFT", FontFixtures.Describe(host, FontFixtures.AlphabetFont(), FontFixtures.Alphabet));
    }

    [Fact]
    public void ACaseSetAfterTheFirstDraw_DrawsOnTheNext()
    {
        Label label = new(FontFixtures.AlphabetFont(), "aB");

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();
        label.Case = TextCase.Lower;
        host.Step();

        Assert.Equal("ab", FontFixtures.Describe(host, FontFixtures.AlphabetFont(), FontFixtures.Alphabet));
    }

    // "AB AB" is 53 pixels wide and "ab ab" 49. The 50-pixel box wraps only the capitals. A width measured in
    // another case between the layout and its line count shares the layout's buffers, and the count must still
    // read the laid-out case.
    [Fact]
    public void AMeasureInAnotherCase_LeavesTheLinesTheLaidOutCasesOwn()
    {
        TextInfo casing = CultureInfo.InvariantCulture.TextInfo;
        BitmapFont font = FontFixtures.AlphabetFont();
        LabelLayout layout = new();
        LabelLayoutKey upper = new(1, font, 50, TextWrap.Word, HorizontalAlignment.Left, false, TextCase.Upper, casing, 0, null, 0, default);

        layout.Update("ab ab", in upper);
        _ = layout.Natural("ab ab", font, false, TextCase.Lower, casing, 0, null);
        layout.Update("ab ab", in upper);

        Assert.Equal(2, layout.LineCount("ab ab"));
    }
}
