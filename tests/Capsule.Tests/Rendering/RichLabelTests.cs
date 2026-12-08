using System.Numerics;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Rendering;

public sealed class RichLabelTests
{
    // Every character the markup tests write has a glyph. A literal tag shows as its own characters.
    private const string Alphabet = "[]/=#colrspiteanuABf0x ";

    [Theory]
    [InlineData("A[color=#ff0000]B[/color]A", "A<800000ff>B<808080ff>A")]
    [InlineData("[color=#ff0000]A[color=#00ff00]B[/color]A[/color]B", "<800000ff>A<008000ff>B<800000ff>A<808080ff>B")]
    [InlineData("[color=#ffffff40]A[/color]", "<80808040>A")]
    [InlineData("[color=#ff0000]AB", "<800000ff>AB")]
    [InlineData("A[[B", "A[B")]
    [InlineData("[[color=#ff0000]B", "[color=#ff0000]B")]
    [InlineData("A[AB]B", "A[AB]B")]
    [InlineData("[color=#f0]AB", "[color=#f0]AB")]
    [InlineData("A[/color]B", "A[/color]B")]
    [InlineData("[color]A", "[color]A")]
    [InlineData("[color=#ff0000]A[/color=#ff0000]B", "<800000ff>A[/color=#ff0000]B")]
    [InlineData("A[cue=x]B", "AB")]
    [InlineData("[cue]A", "[cue]A")]
    [InlineData("A[/cue]B", "A[/cue]B")]
    public void Markup_IsStrippedAndEveryColourIsTheSpanTimesTheLabelColour(string markup, string drawn)
    {
        Label label = RichLabel(markup);
        label.Color = new ColorRgba(128, 128, 128);

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal(drawn, FontFixtures.Describe(host, Font(), Alphabet, new ColorRgba(128, 128, 128)));
    }

    [Fact]
    public void VisibleCharacters_CountsNoTag()
    {
        Label label = RichLabel("[color=#ff0000]A[/color]B");
        label.VisibleCharacters = 1;

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal("<ff0000ff>A", FontFixtures.Describe(host, Font(), Alphabet, ColorRgba.White));
    }

    // The text reads "AB AB\nA\n" once stripped, wrapped after the first space. The trailing blank line is not
    // counted, and a line past the last starts at the whole text's count.
    [Fact]
    public void LineStart_CountsNoTag()
    {
        Label label = RichLabel("[color=#ff0000]AB[/color] AB\nA\n");
        label.Size = new Vector2(15f, 0f);
        label.Wrap = TextWrap.Word;

        using SimulationHost host = FontFixtures.Shown(label);

        Assert.Equal(3, label.LineCount);
        Assert.Equal([0, 3, 6, 8], Enumerable.Range(0, 4).Select(label.LineStart));

        label.FirstLine = 1;
        label.MaxLines = 1;
        label.VisibleCharacters = label.LineStart(1) + 1;
        host.Step();

        Assert.Equal("A", FontFixtures.Describe(host, Font(), Alphabet, ColorRgba.White));
    }

    [Theory]
    [InlineData("[cue=x]AB", 0)]
    [InlineData("A[color=#ff0000]B[/color][cue=x]A", 2)]
    [InlineData("A[cue=xs]B[cue=x]A[cue=x]", 2)]
    [InlineData("A[[cue=x]B", -1)]
    [InlineData("AB", -1)]
    public void CueAt_IsTheCodepointCountBeforeTheFirstCueOfThatName(string markup, int at)
    {
        Label label = RichLabel(markup);

        Assert.Equal(at, label.CueAt("x"));
    }

    [Fact]
    public void CueAt_FindsNoCueInPlainText()
    {
        Label label = new(Font(), "A[cue=x]B");

        Assert.Equal(-1, label.CueAt("x"));
    }

    // Each change alters what the base label draws. A layout cached across it would fail.
    [Theory]
    [InlineData("text")]
    [InlineData("font")]
    [InlineData("box")]
    [InlineData("wrap")]
    [InlineData("alignment")]
    [InlineData("rich")]
    [InlineData("window")]
    [InlineData("spacing")]
    public void AWarmLayout_DrawsAsAFreshLabelAfterAnythingItDependsOnChanges(string change)
    {
        Label warm = Wrapped();
        using SimulationHost host = FontFixtures.Shown(warm);
        host.Step();

        // The frame is drawn on its first read, which lays the run out.
        _ = host.Simulation.View;
        Change(warm, change);
        host.Step();

        Label fresh = Wrapped();
        Change(fresh, change);
        using SimulationHost freshHost = FontFixtures.Shown(fresh);
        freshHost.Step();

        Assert.Equal(freshHost.Simulation.View.Sprites.ToArray(), host.Simulation.View.Sprites.ToArray());

        // Each word fills most of the 15 pixel box. Every one takes a line.
        static Label Wrapped()
        {
            Label label = RichLabel("AB [color=#ff0000]BA[/color] AB");
            label.Size = new Vector2(15f, 0f);
            label.Wrap = TextWrap.Word;

            return label;
        }

        static void Change(Label label, string change)
        {
            switch (change)
            {
                case "text":
                    label.Text = "BA AB";
                    break;
                case "font":
                    label.Font = Font(FontFixtures.LineHeight + 4);
                    break;
                case "box":
                    label.Size = new Vector2(60f, 0f);
                    break;
                case "wrap":
                    label.Wrap = TextWrap.None;
                    break;
                case "alignment":
                    label.HorizontalAlignment = HorizontalAlignment.Right;
                    break;
                case "window":
                    label.FirstLine = 1;
                    break;
                case "spacing":
                    label.LineSpacing = 4;
                    break;
                default:
                    label.RichText = false;
                    break;
            }
        }
    }

    [Fact]
    public void ContentSize_IsTheTextsExtentWhateverTheBox()
    {
        Label label = RichLabel("AB");
        label.Size = new Vector2(200f, 50f);

        using SimulationHost host = FontFixtures.Shown(label);
        host.Step();

        Assert.Equal(label.Font.Measure("AB"), label.ContentSize);
    }

    private static Label RichLabel(string markup) =>
        new(Font(), markup) { RichText = true };

    private static BitmapFont Font(int lineHeight = FontFixtures.LineHeight)
    {
        Glyph[] glyphs = [FontFixtures.A, FontFixtures.B, FontFixtures.Space, .. Alphabet.Where(c => c is not (' ' or 'A' or 'B'))
            .Select((c, index) => new Glyph(c, 0, new TextureRegion(100 + (index * 4), 0, 4, 6), 0, 2, 5))];

        return new BitmapFont(lineHeight, 8, [FontFixtures.Page], glyphs, [FontFixtures.AgainstB]);
    }
}
