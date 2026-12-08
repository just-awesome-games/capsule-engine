using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Capsule.Assets;
using Capsule.Physics;

namespace Capsule.Rendering;

// What a Label's layout depends on besides the text itself. Casing is the language's rules for Case, and null for
// a text drawn as written. Box is the box width in font pixels where the
// label's X extent is positive, and -1 where the run sets its own width. Exclusions are the shapes the lines
// flow around, in font pixels from the box's top-left, and default wherever the label's settings leave them no
// effect. The array compares by reference, one compare however many shapes it holds.
internal readonly record struct LabelLayoutKey(
    int TextVersion,
    BitmapFont Font,
    int Box,
    TextWrap Wrap,
    HorizontalAlignment Alignment,
    bool Rich,
    TextCase Case,
    TextInfo? Casing,
    int FirstLine,
    int? MaxLines,
    int LineSpacing,
    ImmutableArray<Shape2D> Exclusions);

// The casing rules of the language a label last cased for, looked up once per language.
internal struct TextCasing
{
    private string? _language;
    private TextInfo? _rules;

    // The rules for language while textCase changes the text, and null while it draws as written. A null language,
    // outside a running scene, and one .NET has no rules for take the invariant rules.
    internal TextInfo? For(TextCase textCase, string? language)
    {
        if (textCase == TextCase.AsWritten)
        {
            return null;
        }

        if (_rules is null || language != _language)
        {
            _language = language;
            _rules = CultureOf(language).TextInfo;
        }

        return _rules;
    }

    private static CultureInfo CultureOf(string? language)
    {
        if (language is null)
        {
            return CultureInfo.InvariantCulture;
        }

        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}

// Where one glyph of a laid-out label sits, in font pixels from the run's origin, and the span colour it takes.
internal readonly record struct LabelGlyph(int Page, TextureRegion Region, int X, int Y, int Index, ColorRgba Tint);

// A label's laid-out run: the markup stripped, every glyph placed, and the extent measured. The buffers
// only grow, and a rebuild allocates nothing once they have held a run this long. A label asks it to Update
// each draw, and it lays the run out again only when the key changed.
internal sealed class LabelLayout
{
    private readonly record struct ColorRun(int Start, ColorRgba Color);

    // A [cue=name] tag: where its name sits in the source text, and the codepoint count before it.
    private readonly record struct Cue(int NameStart, int NameLength, int At);

    private char[] _chars = [];
    private ColorRun[] _runs = [];
    private Cue[] _cues = [];
    private ColorRgba[] _stack = [];
    private LabelGlyph[] _glyphs = [];
    private int[] _lineStarts = [];

    // The span each row leaves its line, and the shapes' extents over one row as pairs sorted by their left
    // edge. A rebuild fills both, and they only grow.
    private TextSpan[] _spans = [];
    private float[] _blocked = [];
    private TextExclusion? _exclusion;
    private int _length;
    private int _codepoints;
    private int _runCount;
    private int _cueCount;
    private int _depth;
    private int _glyphCount;

    // The whole text's line starts are walked on the first read after a rebuild. A label that never asks
    // pays nothing for them.
    private bool _linesWalked;
    private int _lineCount;
    private int _codepointCount;

    // Whether the last char put was a high surrogate still waiting for its low half, which then adds no codepoint.
    private bool _openHigh;

    private bool _built;
    private LabelLayoutKey _key;

    // True when the run has no codepoint to draw.
    internal bool IsEmpty { get; private set; }

    // The measured run in font pixels: the widest line, and the lines' total height.
    internal int Width { get; private set; }

    internal int Height { get; private set; }

    internal ReadOnlySpan<LabelGlyph> Glyphs => _glyphs.AsSpan(0, _glyphCount);

    // The lines the whole text lays out to, up to the last that draws, whatever the window.
    // text is the source the layout was last updated with.
    internal int LineCount(ReadOnlySpan<char> text)
    {
        WalkLines(text);

        return _lineCount;
    }

    // The codepoint index, markup excluded, of the line's first codepoint, and the text's codepoint count at
    // or past LineCount.
    internal int LineStart(ReadOnlySpan<char> text, int line)
    {
        WalkLines(text);

        return line < _lineCount ? _lineStarts[line] : _codepointCount;
    }

    // The codepoint count, markup excluded, before the first [cue=name] tag of the rich text the layout was last
    // updated with, or -1 where it has none. text is that source.
    internal int CueAt(ReadOnlySpan<char> text, ReadOnlySpan<char> name)
    {
        if (_key.Rich)
        {
            foreach (Cue cue in _cues.AsSpan(0, _cueCount))
            {
                if (text.Slice(cue.NameStart, cue.NameLength).SequenceEqual(name))
                {
                    return cue.At;
                }
            }
        }

        return -1;
    }

    internal void Update(ReadOnlySpan<char> text, in LabelLayoutKey key)
    {
        if (!_built || !key.Equals(_key))
        {
            Rebuild(text, in key);
        }
    }

    // The unwrapped run's width in font pixels, which places no glyph. A rich or cased text is shown into the
    // buffers a line walk reads. A text shown another way than the layout's leaves them out of step with it, and
    // the next read rebuilds. A label measures on a layout it never draws, and its drawn run keeps its buffers.
    internal int Natural(ReadOnlySpan<char> text, BitmapFont font, bool rich, TextCase textCase, TextInfo? casing, int firstLine, int? maxLines)
    {
        ReadOnlySpan<char> shown = Shown(text, rich, textCase, casing);
        if (rich != _key.Rich || textCase != _key.Case || !Equals(casing, _key.Casing))
        {
            _built = false;
        }

        return GlyphRun.Extent(font, shown, 0, TextWrap.Word, firstLine, maxLines, null).Width;
    }

    private void Rebuild(ReadOnlySpan<char> text, in LabelLayoutKey key)
    {
        _built = true;
        _key = key;
        _glyphCount = 0;
        _runCount = 0;
        _linesWalked = false;

        ReadOnlySpan<char> shown = Shown(text, key.Rich, key.Case, key.Casing);
        // No character lays more than one glyph. A buffer the length of the text holds every glyph a whole text lays,
        // and a window of its lines grows its buffer as it lays them.
        if (key.FirstLine == 0 && key.MaxLines is null)
        {
            Fit(ref _glyphs, shown.Length);
        }

        BitmapFont font = key.Font;
        _exclusion = key.Exclusions.IsDefaultOrEmpty || key.Box <= 0 ? null : Exclude(in key, shown.Length);

        // A left-aligned run reads its own extent off the placements. Any other alignment needs the extent
        // first, because an auto-sized box is as wide as the widest line.
        bool left = key.Alignment == HorizontalAlignment.Left;
        int given = Math.Max(key.Box, 0);
        int width = 0;
        int lines = 0;
        int box = given;

        if (!left)
        {
            (width, lines) = GlyphRun.Extent(font, shown, key.Wrap == TextWrap.Word ? given : 0, TextWrap.Word, key.FirstLine, key.MaxLines, _exclusion);
            box = key.Box >= 0 ? key.Box : width;
        }

        IsEmpty = shown.IsEmpty;

        int pitch = font.LineHeight + key.LineSpacing;
        int cursor = 0;
        // An unsized box only aligns. Wrapping at the window's width would break lines outside the window.
        TextWrap wrap = key.Box >= 0 ? key.Wrap : TextWrap.None;

        foreach (GlyphPlacement placed in new GlyphRun(font, shown, box, wrap, key.Alignment, key.FirstLine, key.MaxLines, _exclusion))
        {
            int line = placed.Line - key.FirstLine;
            if (left)
            {
                width = Math.Max(width, placed.PenX + placed.Glyph.XAdvance);
                lines = Math.Max(lines, line + 1);
            }

            Glyph glyph = placed.Glyph;
            Put(new LabelGlyph(
                glyph.Page,
                glyph.Region,
                placed.PenX + glyph.XOffset,
                (line * pitch) + glyph.YOffset,
                placed.Index,
                TintAt(placed.Index, ref cursor)));
        }

        Width = width;
        Height = lines > 0 ? (lines * font.LineHeight) + ((lines - 1) * key.LineSpacing) : 0;
    }

    // Walks the whole text's lines, with the box and wrap the glyphs were laid out under, and no window.
    private void WalkLines(ReadOnlySpan<char> text)
    {
        if (_linesWalked)
        {
            return;
        }

        _linesWalked = true;
        _lineCount = 0;

        ReadOnlySpan<char> shown = _key.Rich || _key.Case != TextCase.AsWritten ? _chars.AsSpan(0, _length) : text;
        int box = Math.Max(_key.Box, 0);
        GlyphRun run = new(_key.Font, shown, box, _key.Wrap, HorizontalAlignment.Left, 0, null, _exclusion);

        int count = 0;
        while (run.MoveNextLine(out int start, out bool draws))
        {
            if (count == _lineStarts.Length)
            {
                Array.Resize(ref _lineStarts, Math.Max(8, count * 2));
            }

            _lineStarts[count++] = start;
            if (draws)
            {
                _lineCount = count;
            }
        }

        run.MoveNextLine(out _codepointCount, out _);
    }

    // The span each row leaves its line, down to the lowest shape or one page under MaxLines. Every row past
    // them spans the box. Without MaxLines the rows stop once more of them have room than the text has chars.
    // Each such row holds at least one char, and the text ends above the next.
    private TextExclusion Exclude(in LabelLayoutKey key, int chars)
    {
        ImmutableArray<Shape2D> shapes = key.Exclusions;
        int height = key.Font.LineHeight;
        int pitch = height + key.LineSpacing;

        float lowest = 0f;
        foreach (Shape2D shape in shapes)
        {
            lowest = MathF.Max(lowest, shape.Bounds.Max.Y);
        }

        int rows = (int)Math.Min(Math.Ceiling((double)lowest / pitch), key.MaxLines ?? int.MaxValue);

        if (_blocked.Length < shapes.Length * 2)
        {
            _blocked = new float[shapes.Length * 2];
        }

        int count = 0;
        int open = 0;
        while (count < rows && (key.MaxLines is not null || open <= chars))
        {
            float top = count * (float)pitch;
            TextSpan span = Row(shapes, key.Box, top, top + height);
            if (count == _spans.Length)
            {
                Array.Resize(ref _spans, Math.Max(8, count * 2));
            }

            _spans[count++] = span;
            open += span.Width > 0 ? 1 : 0;
        }

        return new TextExclusion(_spans, count, key.MaxLines ?? 0);
    }

    // The widest span the shapes leave a box-wide row from top to bottom, the left on a tie. The span is chosen
    // on the shapes' own edges, and only the chosen one is rounded inward.
    private TextSpan Row(ImmutableArray<Shape2D> shapes, int box, float top, float bottom)
    {
        Span<float> blocked = _blocked;
        int count = 0;
        foreach (Shape2D shape in shapes)
        {
            if (!(shape.Bounds.Min.Y < bottom && shape.Bounds.Max.Y > top))
            {
                continue;
            }

            Extent(in shape, top, bottom, out float left, out float right);
            if (!(left < box && right > 0f))
            {
                continue;
            }

            // An insertion keeps the extents sorted by their left edge. A label holds a handful of shapes.
            int at = count++;
            for (; at > 0 && blocked[(at - 1) * 2] > left; at--)
            {
                blocked[at * 2] = blocked[(at - 1) * 2];
                blocked[(at * 2) + 1] = blocked[((at - 1) * 2) + 1];
            }

            blocked[at * 2] = left;
            blocked[(at * 2) + 1] = right;
        }

        if (count == 0)
        {
            return new TextSpan(0, box);
        }

        float start = 0f;
        float end = 0f;
        float cursor = 0f;
        for (int index = 0; index <= count; index++)
        {
            float edge = index < count ? MathF.Min(blocked[index * 2], box) : box;
            if (edge - cursor > end - start)
            {
                start = cursor;
                end = edge;
            }

            if (index < count)
            {
                cursor = MathF.Max(cursor, blocked[(index * 2) + 1]);
            }
        }

        int from = (int)MathF.Ceiling(start);

        return new TextSpan(from, Math.Max((int)MathF.Floor(end) - from, 0));
    }

    // A shape's extent across the horizontal band from top to bottom, which its bounds overlap. A shape is the
    // union of its hull, a disk at each point and a strip along each edge, each within Radius of the hull. The
    // extent is exact as theirs combined.
    internal static void Extent(in Shape2D shape, float top, float bottom, out float left, out float right)
    {
        if (shape.Kind == ShapeKind2D.Box)
        {
            left = shape.Bounds.Min.X;
            right = shape.Bounds.Max.X;

            return;
        }

        left = float.PositiveInfinity;
        right = float.NegativeInfinity;

        for (int index = 0; index < shape.PointCount; index++)
        {
            Vector2 start = shape.PointAt(index);
            Disk(start, shape.Radius, top, bottom, ref left, ref right);
            if (shape.PointCount == 1)
            {
                continue;
            }

            Vector2 end = shape.PointAt((index + 1) % shape.PointCount);
            Clip(start, end, top, bottom, ref left, ref right);
            if (shape.Radius > 0f)
            {
                Vector2 edge = end - start;
                Vector2 normal = Vector2.Normalize(new Vector2(edge.Y, -edge.X)) * shape.Radius;
                Clip(start + normal, end + normal, top, bottom, ref left, ref right);
                Clip(end + normal, end - normal, top, bottom, ref left, ref right);
                Clip(end - normal, start - normal, top, bottom, ref left, ref right);
                Clip(start - normal, start + normal, top, bottom, ref left, ref right);
            }
        }
    }

    // Widens left and right by the disk's chord across the band.
    private static void Disk(Vector2 center, float radius, float top, float bottom, ref float left, ref float right)
    {
        float off = MathF.Max(MathF.Max(top - center.Y, center.Y - bottom), 0f);
        if (radius > 0f && off <= radius)
        {
            float half = MathF.Sqrt((radius * radius) - (off * off));
            left = MathF.Min(left, center.X - half);
            right = MathF.Max(right, center.X + half);
        }
    }

    // Widens left and right by the part of the edge from start to end inside the band. Each edge adds only its
    // start, and a closed outline adds every corner once.
    private static void Clip(Vector2 start, Vector2 end, float top, float bottom, ref float left, ref float right)
    {
        if (start.Y >= top && start.Y <= bottom)
        {
            left = MathF.Min(left, start.X);
            right = MathF.Max(right, start.X);
        }

        Cross(start, end, top, ref left, ref right);
        Cross(start, end, bottom, ref left, ref right);
    }

    private static void Cross(Vector2 start, Vector2 end, float y, ref float left, ref float right)
    {
        if ((start.Y < y) != (end.Y < y))
        {
            float x = start.X + ((y - start.Y) / (end.Y - start.Y) * (end.X - start.X));
            left = MathF.Min(left, x);
            right = MathF.Max(right, x);
        }
    }

    // The text as it draws. A rich text's markup is stripped into _chars, a plain one is copied there to be cased,
    // and the case applies to what _chars holds. Casing one character at a time keeps every index a tag or a line
    // start recorded. A plain text drawn as written is read in place.
    private ReadOnlySpan<char> Shown(ReadOnlySpan<char> text, bool rich, TextCase textCase, TextInfo? casing)
    {
        if (rich)
        {
            Parse(text);
        }
        else if (textCase == TextCase.AsWritten)
        {
            return text;
        }
        else
        {
            Fit(ref _chars, text.Length);
            text.CopyTo(_chars);
            _length = text.Length;
        }

        Span<char> chars = _chars.AsSpan(0, _length);
        if (casing is not null)
        {
            for (int index = 0; index < chars.Length; index++)
            {
                chars[index] = textCase == TextCase.Upper ? casing.ToUpper(chars[index]) : casing.ToLower(chars[index]);
            }
        }

        return chars;
    }

    // Strips the markup into _chars and records the colour runs and cues it asked for.
    private void Parse(ReadOnlySpan<char> source)
    {
        _runCount = 0;
        _cueCount = 0;
        _length = 0;
        _codepoints = 0;
        _depth = 0;
        _openHigh = false;
        SetColor(ColorRgba.White);
        // Markup only drops characters. A buffer the source's length holds what it strips to.
        Fit(ref _chars, source.Length);

        int at = 0;
        while (at < source.Length)
        {
            ReadOnlySpan<char> rest = source[at..];
            if (LabelMarkup.TryReadTag(rest, out MarkupTag tag, out int length) && Apply(tag, at))
            {
                at += length;

                continue;
            }

            // A tag Apply refuses draws as its own characters, read on from the char after its '[' so a tag inside it
            // still applies.
            Put(rest[0]);
            at += LabelMarkup.IsEscape(rest) ? 2 : 1;
        }
    }

    // Every tag RichText reads. A handler that returns false leaves its tag drawn as its own characters.
    // at is where the tag starts in the source.
    private bool Apply(MarkupTag tag, int at) => tag.Name switch
    {
        "color" => tag.Closing ? PopColor() : PushColor(tag.Value),
        "cue" => !tag.Closing && !tag.Value.IsEmpty && AddCue(at + "[cue=".Length, tag.Value.Length),
        _ => false,
    };

    private bool AddCue(int nameStart, int nameLength)
    {
        if (_cueCount == _cues.Length)
        {
            Array.Resize(ref _cues, Math.Max(2, _cueCount * 2));
        }

        _cues[_cueCount++] = new Cue(nameStart, nameLength, _codepoints);

        return true;
    }

    private bool PushColor(ReadOnlySpan<char> hex)
    {
        if (!ColorRgba.TryReadHex(hex, out ColorRgba color))
        {
            return false;
        }

        if (_depth == _stack.Length)
        {
            Array.Resize(ref _stack, Math.Max(4, _depth * 2));
        }

        _stack[_depth++] = color;
        SetColor(color);

        return true;
    }

    private bool PopColor()
    {
        if (_depth == 0)
        {
            return false;
        }

        _depth--;
        SetColor(_depth > 0 ? _stack[_depth - 1] : ColorRgba.White);

        return true;
    }

    private void SetColor(ColorRgba color)
    {
        // A run that would start where the last one did replaces it, and one that changes nothing is dropped.
        if (_runCount > 0 && _runs[_runCount - 1].Start == _codepoints)
        {
            _runCount--;
        }

        if (_runCount > 0 && _runs[_runCount - 1].Color == color)
        {
            return;
        }

        if (_runCount == _runs.Length)
        {
            Array.Resize(ref _runs, Math.Max(4, _runCount * 2));
        }

        _runs[_runCount++] = new ColorRun(_codepoints, color);
    }

    private ColorRgba TintAt(int index, ref int cursor)
    {
        if (_runCount == 0)
        {
            return ColorRgba.White;
        }

        while (cursor + 1 < _runCount && _runs[cursor + 1].Start <= index)
        {
            cursor++;
        }

        return _runs[cursor].Color;
    }

    // Grows a buffer to hold at least length, and to no less than double its old size. A text that grows a character at
    // a time then grows its buffer only now and then. What the buffer held is not kept.
    private static void Fit<T>(ref T[] buffer, int length)
    {
        if (buffer.Length < length)
        {
            buffer = new T[Math.Max(length, buffer.Length * 2)];
        }
    }

    private void Put(in LabelGlyph glyph)
    {
        if (_glyphCount == _glyphs.Length)
        {
            Array.Resize(ref _glyphs, Math.Max(16, _glyphs.Length * 2));
        }

        _glyphs[_glyphCount++] = glyph;
    }

    private void Put(char c)
    {
        _chars[_length++] = c;

        // A low surrogate completes the pair its high half opened, and the pair is one codepoint.
        if (char.IsLowSurrogate(c) && _openHigh)
        {
            _openHigh = false;

            return;
        }

        _codepoints++;
        _openHigh = char.IsHighSurrogate(c);
    }
}
