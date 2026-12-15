namespace Capsule.Rendering;

// Where a partial draw keeps its share of a span as drawn: from its start, from its end, or from its middle with
// the same texels dropped at each end.
internal enum FillFrom : byte
{
    Start,
    End,
    Center,
}
