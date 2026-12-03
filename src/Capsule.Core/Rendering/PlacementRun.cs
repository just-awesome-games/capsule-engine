using System.Numerics;

namespace Capsule.Rendering;

// One run of a frame's world list drawn by one placement, from FirstSprite, FirstLine, FirstLight, FirstPolygon
// and FirstLightPolygon up to the next run's indices or the end of the lists. Intent before the first run draws
// with the world, lit. An Unlit run's sprites, polygons and lines draw at their own colour in a lit frame.
//
// A run of the world's own sits at authored world positions. A renderer draws it as if by the frame's
// camera with its centre moved to ScrollCenter + (Centre - ScrollCenter) * ScrollFactor - ScrollOffset, where
// the centre is that of the world rect the frame places, interpolated and confined as the camera is. A factor
// of one and an offset of zero on an axis move with the world. A Canvas run holds a screen root sorted with the
// world: it sits in canvas pixels, placed as the screen layer is, its factor one and its offset zero.
internal readonly record struct PlacementRun(int FirstSprite, int FirstLine, Vector2 ScrollFactor, int FirstLight = 0, bool Canvas = false, int FirstPolygon = 0, bool Unlit = false, int FirstLightPolygon = 0, Vector2 ScrollOffset = default);
