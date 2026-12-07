using System.Numerics;
using Capsule.Assets;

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

// One run of a layer's sprites and polygons drawn with one material, from FirstSprite and FirstPolygon up to
// the next run's or the end of each list. A null material is the engine's own sprite shader. Intent before the
// first run draws with it too.
internal readonly record struct MaterialRun(int FirstSprite, Material? Material, int FirstPolygon = 0);

// The canvas-pixel rect one clip level shows at the two ends of a step. The renderer interpolates between
// them as it does a sprite's position.
internal readonly record struct ClipRegion(Rect Previous, Rect Current);

// One run of a list's sprites, polygons and lines drawn under one clip, from FirstSprite, FirstPolygon and
// FirstLine up to the next run's or the end of each list. The clip is the intersection of Levels regions, one
// per nested ClipRect, held from FirstLevel in the frame's level list. Zero levels is no clip. Intent before the
// first run draws with none. A run carries where it starts in every list, since polygons interleave with the
// sprites and lines draw after them all. The levels stay apart until the renderer interpolates them, as
// intersecting first over-clips a moving inner level.
internal readonly record struct ClipRun(int FirstSprite, int FirstLine, int FirstLevel, int Levels, int FirstPolygon = 0);

// One polygon of a list as the frame stored it. Its outline is Count points at the end of the previous step,
// from FirstPoint in the frame's point list, then the same Count points now. Before is how many sprites its
// list held when it was stored, which places it among them. Color carries the running entity's tint, Flash its
// composed Entity.Flash as a sprite's does, and Bounds the rect the outline sweeps.
//
// One with no points holds a chunk of tiles in place of an outline, drawn where the polygon would be. Color is then
// the running tint, Flash the running flash and Bounds the chunk's rect.
internal readonly record struct StoredPolygon(int Before, int FirstPoint, int Count, ColorRgba Color, BlendMode Blend, ColorRgba Flash, Rect Bounds)
{
    internal bool HoldsTiles => Count == 0;

    // Where the frame's TileRuns hold the chunk of one that holds tiles.
    internal int TileRunIndex => FirstPoint;
}

// One polygon light as the frame stored it: Count points at the end of the previous step from FirstPoint in the
// frame's point list, then the same Count points now. Color carries the running entity's tint, and its RGB scaled
// by its alpha and by Intensity is added into the light.
internal readonly record struct StoredLightPolygon(int FirstPoint, int Count, ColorRgba Color, float Intensity);

// A grid of tiles a presenting host can keep on the device a chunk at a time. The view names the chunks a frame
// shows, and the host writes a chunk's sprites only when a stamp it names has changed since the host last wrote it.
internal interface ITileSource
{
    // The texture every tile is cut from.
    TextureHandle Texture { get; }

    // Writes the sprite of every drawn cell from minX, minY up to maxX, maxY, row by row from the front of
    // sprites, which holds the whole rect, and returns how many it wrote. animated is whether any of the cells
    // holds an entry whose frames change as the source steps. A frame that expands the tiles writes them the same.
    int Write(int minX, int minY, int maxX, int maxY, Span<SpriteIntent> sprites, out bool animated);
}

// One chunk of Source's cells a frame shows, ChunkSize cells a side from chunk column X and row Y, of which the
// frame reaches the cells from MinX, MinY up to MaxX, MaxY. Cells changes whenever any of its cells does, and Frames
// whenever an animated entry of the source shows another frame. A chunk holding no animated entry reads no Frames.
internal readonly record struct TileRun(ITileSource Source, int X, int Y, int Cells, int Frames, int MinX, int MinY, int MaxX, int MaxY)
{
    // A chunk is 32 cells a side, measured between two costs. Each chunk is one draw on every display frame, and 16
    // a side doubled a redrawn frame's cost. A chunk is written whole when the view first reaches it, and 64 a side
    // made those frames half again as long.
    internal const int ChunkShift = 5;
    internal const int ChunkSize = 1 << ChunkShift;
    internal const int ChunkArea = ChunkSize * ChunkSize;
}
