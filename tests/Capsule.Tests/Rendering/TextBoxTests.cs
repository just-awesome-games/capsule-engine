using System.Numerics;
using Capsule.Rendering;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Rendering;

// A run of text laid out in a box: what wraps, where a line sits between the box's edges, what a
// visible count reveals, and the box the whole thing occupies.
public sealed class TextBoxTests
{
    // 'A' advances 5, 'B' advances 6 and kerns -2 behind 'A', and the space advances 4. "AB AB"
    // measures FontFixtures.TwoWordsWidth and breaks into two lines of FontFixtures.WordWidth at any
    // box from that width up to one under the whole run.
    private const string TwoWords = "AB AB";

    [Theory]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(15)]
    [InlineData(21)]
    public void AWrappedRun_BreaksAtTheLastSpaceThatFitsAndDropsIt(int boxWidth)
    {
        // 9 is the narrowest box a word fits in, and up to 12 the space behind the second word is
        // itself what overflows: the break falls on it rather than on the word after it.
        Assert.Equal(
            new Vector2(FontFixtures.WordWidth, 2 * FontFixtures.LineHeight),
            FontFixtures.Font().Measure(TwoWords, boxWidth));
    }

    // Many of these scales lose the last bit of the box's width when it is scaled and divided back into font pixels.
    [Fact]
    public void ARunAsWideAsItsBox_StaysOnOneLineAtAnyScale()
    {
        Vector2 box = new(FontFixtures.TwoWordsWidth, 0f);
        for (int percent = 50; percent <= 150; percent++)
        {
            Vector2 scale = new(percent / 100f);
            TextIntent intent = Text(TwoWords) with { Scale = scale, Size = box * scale, Wrap = TextWrap.Word };
            Label label = new(FontFixtures.Font(), TwoWords) { Size = box, Wrap = TextWrap.Word };
            _ = new SceneFixtures.Holder(Vector2.Zero, label) { Scale = scale };

            Assert.Equal(FontFixtures.LineHeight * scale.Y, intent.Bounds.Size.Y);
            Assert.Equal(1, label.LineCount);
        }
    }

    [Fact]
    public void ABoxTooNarrowForAWord_BreaksInsideIt()
    {
        // One pixel under the width a word needs. Every glyph takes a line of its own.
        Assert.Equal(
            new Vector2(FontFixtures.B.XAdvance, 4 * FontFixtures.LineHeight),
            FontFixtures.Font().Measure(TwoWords, FontFixtures.WordWidth - 1));
    }

    // No space to break at. The word breaks at the character. 'B' alone needs the 6 the first box
    // has, and a box narrower than one glyph still gives that glyph a line of its own.
    [Theory]
    [InlineData(6)]
    [InlineData(1)]
    public void AWordWiderThanTheBox_BreaksAtTheCharacter(int boxWidth)
    {
        Assert.Equal(
            new Vector2(FontFixtures.B.XAdvance, 2 * FontFixtures.LineHeight),
            FontFixtures.Font().Measure("AB", boxWidth));
    }

    [Fact]
    public void AnUnwrappedRun_MeasuresTheSameWhateverWidthIsOffered()
    {
        BitmapFont font = FontFixtures.Font();

        Assert.Equal(font.Measure(TwoWords), font.Measure(TwoWords, 0));
    }

    [Theory]
    [InlineData(HorizontalAlignment.Left, 1f, 1f)]
    [InlineData(HorizontalAlignment.Center, 6f, 8f)]
    [InlineData(HorizontalAlignment.Right, 12f, 16f)]
    public void EachLine_ShiftsToItsAlignmentInsideTheBox(HorizontalAlignment alignment, float first, float second)
    {
        // Two lines of 9 and 5 font pixels in a box of 20, each measured from the box's left edge;
        // 'A' carries a one-pixel bearing on top of wherever its pen lands.
        TextIntent intent = Text("AB\nA") with { Size = new Vector2(20f, 0f), HorizontalAlignment = alignment };

        FrameView view = new();
        view.Add(intent);

        ReadOnlySpan<SpriteIntent> drawn = view.Sprites;
        float left = intent.Bounds.Left;

        Assert.Equal(3, drawn.Length);
        Assert.Equal(first, drawn[0].Position.X - left);
        Assert.Equal(second, drawn[2].Position.X - left);
    }

    [Theory]
    [InlineData(HorizontalAlignment.Left, VerticalAlignment.Top, 1f, 2f)]
    [InlineData(HorizontalAlignment.Center, VerticalAlignment.Middle, 18f, 12f)]
    [InlineData(HorizontalAlignment.Right, VerticalAlignment.Bottom, 36f, 22f)]
    public void AnAlignment_MovesTheTextAndNeverTheBox(
        HorizontalAlignment horizontal,
        VerticalAlignment vertical,
        float x,
        float y)
    {
        // One line of 5 by 10 in a box of 40 by 30, the pivot left at its top-left corner. 'A' carries
        // a one-pixel bearing on X and sits two font pixels below its line's top edge. The line's own
        // shift is whole font pixels. The centred half-pixel floors.
        TextIntent aligned = Text("A") with
        {
            Size = new Vector2(40f, 30f),
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical,
        };

        FrameView view = new();
        view.Add(aligned);

        Assert.Equal(Rect.FromEdges(0f, 0f, 40f, 30f), aligned.Bounds);
        Assert.Equal(new Vector2(x, y), view.Sprites[0].Position);
    }

    [Fact]
    public void ASizelessRun_RunsRightFromItsPositionUntilThePivotSaysOtherwise()
    {
        // The box is the text itself. There is nothing for the alignment to move the run inside of:
        // right-aligned text still starts at the position, and only the pivot puts its end there.
        TextIntent rightAligned = Text("AB") with { HorizontalAlignment = HorizontalAlignment.Right };

        Assert.Equal(Rect.FromEdges(0f, 0f, FontFixtures.WordWidth, FontFixtures.LineHeight), rightAligned.Bounds);
        Assert.Equal(
            Rect.FromEdges(-FontFixtures.WordWidth, 0f, 0f, FontFixtures.LineHeight),
            (rightAligned with { Pivot = Pivot.TopRight }).Bounds);
    }

    [Fact]
    public void AVisibleCount_DrawsThatManyCodepointsOfTheFullLayout()
    {
        FrameView view = new();
        view.Add(Text("AB\nA") with { VisibleCharacters = 2 });

        // The newline spends the third codepoint. Three reveals no more than two.
        FrameView andTheBreak = new();
        andTheBreak.Add(Text("AB\nA") with { VisibleCharacters = 3 });

        Assert.Equal(2, view.Sprites.Length);
        Assert.Equal(2, andTheBreak.Sprites.Length);
    }

    [Fact]
    public void AVisibleCountOfNone_DrawsNothingAndSubmitsNothing()
    {
        FrameView view = new();
        view.Add(Text("AB") with { VisibleCharacters = 0 });

        Assert.Equal(new RenderMetrics(Submitted: 0, Visible: 0), view.Metrics);
    }

    [Fact]
    public void ARevealedRun_NeverReflowsWhatIsAlreadyShown()
    {
        TextIntent whole = Text(TwoWords) with
        {
            Size = new Vector2(15f, 0f),
            Wrap = TextWrap.Word,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        FrameView all = new();
        all.Add(whole);

        FrameView partial = new();
        partial.Add(whole with { VisibleCharacters = 2 });

        Assert.Equal(all.Sprites[0].Position, partial.Sprites[0].Position);
        Assert.Equal(all.Sprites[1].Position, partial.Sprites[1].Position);
    }

    [Fact]
    public void ARunThatDrawsNothing_OccupiesNoBox()
    {
        Assert.True(Text("").Bounds.IsEmpty);
        Assert.True((Text("A") with { Font = null }).Bounds.IsEmpty);
    }

    // A run given its box on both axes and sitting at its top never reads its own extent. The
    // layout that skips measuring it has to place every glyph where a measured one does.
    [Fact]
    public void ASizedTopAlignedRun_PlacesItsGlyphsWhereAMeasuredRunDoes()
    {
        TextIntent measured = Text(TwoWords);
        TextIntent sized = measured with
        {
            Size = new Vector2(FontFixtures.TwoWordsWidth, FontFixtures.LineHeight),
        };

        FrameView byMeasure = new();
        byMeasure.Add(measured);

        FrameView byBox = new();
        byBox.Add(sized);

        Assert.Equal(measured.Bounds, sized.Bounds);
        Assert.Equal(byMeasure.Sprites.Length, byBox.Sprites.Length);

        for (int glyph = 0; glyph < byMeasure.Sprites.Length; glyph++)
        {
            Assert.Equal(byMeasure.Sprites[glyph].Position, byBox.Sprites[glyph].Position);
        }
    }

    private static TextIntent Text(string text) =>
        new(FontFixtures.Font(), text, Vector2.Zero, Vector2.Zero, Vector2.One, ColorRgba.White);
}
