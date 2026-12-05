using System.Numerics;
using Capsule.Rendering;
using Capsule.Runtime.Gpu;

namespace Capsule.Runtime.Rendering;

internal sealed partial class FrameRenderer
{
    // Draws a host-owned frame over the game frame Draw recorded, in the same command buffer, with a draw
    // list and an upload of its own. Its world list comes first, placed where the last game frame's world landed so it annotates that frame's
    // sprites, then its screen layer at an integer scale of the window's pixels, into the swapchain texture
    // after any capture's download. The host's own camera is not used here, and the world list is culled
    // against nothing and placed as the game frame placed it at its alpha.
    internal void DrawOverlay(FrameView view, int scale)
    {
        if (_commands is not { } commands || _window is not { } window)
        {
            return;
        }

        int width = window.Width;
        int height = window.Height;
        (_sprites, _overlaySprites) = (_overlaySprites, _sprites);
        try
        {
            _sprites.Reset(reuse: false);
            _sprites.BeginPass(window, null);

            if (_world is { } world && (!view.Sprites.IsEmpty || !view.Polygons.IsEmpty || !view.Lines.IsEmpty))
            {
                DrawOverlayWorld(view, in world, width, height);
            }

            DrawScreen(view, alpha: 1f, null, new ScreenPlacement(Vector2.Zero, scale), width, height, surfaceFactor: 1);

            GpuCopyPass copy = commands.BeginCopyPass();
            _sprites.Upload(copy);
            copy.End();
            _sprites.Execute(commands);
        }
        finally
        {
            (_sprites, _overlaySprites) = (_overlaySprites, _sprites);
        }
    }

    // The world's region of the window is the fit inside the surface carried through the
    // surface's placement, and the viewport is narrowed to that region so nothing lands on the bars.
    // With the viewport's origin at the region's corner, the transform maps the world's top-left to
    // the origin and units to window pixels. A sprite snaps to the window's pixels from the game frame's
    // camera, and a line to the game surface's.
    private void DrawOverlayWorld(FrameView view, in WorldPlacement world, int width, int height)
    {
        Letterbox fit = world.Fit;
        ScreenPlacement present = world.Present;
        int left = (int)MathF.Round(present.Origin.X + (fit.X * present.Scale));
        int top = (int)MathF.Round(present.Origin.Y + (fit.Y * present.Scale));
        int right = Math.Min((int)MathF.Round(present.Origin.X + ((fit.X + fit.Width) * present.Scale)), width);
        int bottom = Math.Min((int)MathF.Round(present.Origin.Y + ((fit.Y + fit.Height) * present.Scale)), height);
        if (left < 0 || top < 0 || right <= left || bottom <= top)
        {
            return;
        }

        _sprites.SetViewport(left, top, right - left, bottom - top);

        float pixelsPerUnit = world.PixelsPerUnit;
        _sprites.SetTransform(WorldToSurface(world.Frame.Corner, pixelsPerUnit));
        _sprites.SetSampling(TextureSampling.Point);

        GridPlacement game = world.Frame.Base;
        Pass pass = WorldPass(world.Frame, fit.Scale);
        pass.Scale = pixelsPerUnit;
        pass.Sprites = game with { Scale = pixelsPerUnit, Grid = pixelsPerUnit };

        DrawIntents(view.Sprites, view.Polygons, view.PolygonPoints, view.TileRuns, view.Lines, default, default, default, default, ref pass);
    }
}
