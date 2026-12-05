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
