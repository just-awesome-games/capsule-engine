using System.Numerics;
using Capsule.Rendering;

namespace Capsule.Runtime.Rendering;

// Where a frame at alpha places the world. Corner is the world point at the viewport's corner, which the picture is
// placed from, on a whole surface pixel where the frame snaps. Base places the world's own layer from the camera's
// unsnapped corner, and Parallax moves a scrolled layer's corner from Base's, as ScrollLayout.Corner does. A
// pixel-perfect frame then rounds each point once against its layer's true corner, as GridPlacement describes, and
// a zoom across the step rounds at the frame's own scale.
internal readonly record struct WorldFrame(Vector2 Corner, GridPlacement Base, Vector2 Parallax)
{
    // placement moved onto the layer at factor and offset.
    internal GridPlacement Layer(in GridPlacement placement, Vector2 factor, Vector2 offset) =>
        placement with { LayerCorner = ScrollLayout.Corner(Base.LayerCorner, Parallax, factor, offset) };

    // The frame's world at alpha: world, span and fit are the frame's own, laid out at alpha.
    internal static WorldFrame Resolve(FrameView view, float alpha, in Rect world, Vector2 span, in Letterbox fit)
    {
        Vector2 corner = new(world.Left, world.Top);
        float grid = view.PixelPerfect ? fit.Scale : 0f;
        Vector2 frame = grid > 0f ? PixelGrid.OnGrid(corner, grid) : corner;

        return new WorldFrame(
            frame,
            new GridPlacement(corner, frame, fit.Scale, grid, alpha),
            ScrollLayout.Parallax(corner, span, view.Camera.ScrollCenter));
    }
}

// Where a drawn frame's world landed in the window. Frame is where the frame placed the world and each scrolled
// layer, Fit where its rect landed on the surface, and Present where the surface landed in the window.
internal readonly record struct WorldPlacement(WorldFrame Frame, Letterbox Fit, ScreenPlacement Present)
{
    internal float PixelsPerUnit => Fit.Scale * Present.Scale;

    // The window pixel the world rect's top-left corner landed on.
    private Vector2 Corner => Present.Origin + (new Vector2(Fit.X, Fit.Y) * Present.Scale);

    // The world point drawn under a window pixel. A pixel off the world's region extrapolates.
    internal Vector2 ToWorld(Vector2 window) => Frame.Base.PointAt((window - Corner) / Present.Scale);

    // Whether a window pixel lies on the world's region, not on a bar beside it.
    internal bool Contains(Vector2 window)
    {
        Vector2 corner = Corner;
        Vector2 extent = new Vector2(Fit.Width, Fit.Height) * Present.Scale;

        return window.X >= corner.X && window.Y >= corner.Y
            && window.X < corner.X + extent.X && window.Y < corner.Y + extent.Y;
    }
}

// Where a scrolled layer's intent lands on the frame, as arithmetic over the placed world rect. A layer is
// drawn by a virtual camera whose centre is the frame's, moved by the layer's factor about the scroll centre
// and back by its offset. The frame draws a sprite at its offset from that corner, measured from the frame's
// own corner and snapped there on a pixel-perfect frame, as GridPlacement places it. The layer's grid and
// the world's coincide.
internal static class ScrollLayout
{
    // How far a factor-zero layer's corner sits from the frame's: the scroll centre less the centre of
    // the frame's world rect, which has its corner at topLeft and spans span.
    internal static Vector2 Parallax(Vector2 topLeft, Vector2 span, Vector2 scrollCenter) =>
        scrollCenter - (topLeft + (span / 2f));

    // The virtual camera's top-left corner for a layer at factor and offset, on a frame whose world rect has
    // its corner at topLeft. A factor of one and no offset give the frame's own corner, and a factor of zero
    // the corner of the frame centred on the scroll centre.
    internal static Vector2 Corner(Vector2 topLeft, Vector2 parallax, Vector2 factor, Vector2 offset = default) =>
        topLeft + (parallax * (Vector2.One - factor)) - offset;

    // The position in a layer at factor and offset that the frame draws at world point, unsnapped.
    internal static Vector2 InLayer(Vector2 world, Vector2 parallax, Vector2 factor, Vector2 offset) =>
        world + (parallax * (Vector2.One - factor)) - offset;
}
