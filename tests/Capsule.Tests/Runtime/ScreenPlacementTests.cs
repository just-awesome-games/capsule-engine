using System.Numerics;
using Capsule.Rendering;
using Capsule.Runtime;

using static Capsule.Tests.Runtime.FrameLayoutFixtures;

namespace Capsule.Tests.Runtime;

// Where the screen layer lands in the window, and the inverse of that placement, which is what turns a
// sampled mouse position into the canvas position the simulation reads.
public sealed class ScreenPlacementTests
{
    private static readonly Vector2 Canvas = new(320f, 180f);

    [Fact]
    public void WithNoRenderSurface_TheCanvasTakesItsOwnCentredFitOfTheWindow()
    {
        // Twice the canvas on X and three times on Y: the binding axis is X, and the bars are on Y.
        ScreenPlacement placement = FrameLayout.Placement(Canvas, 640, 540);

        Assert.Equal(2f, placement.Scale);
        Assert.Equal(new Vector2(0f, 90f), placement.Origin);
        Assert.Equal(Vector2.Zero, placement.ToCanvas(new Vector2(0f, 90f)));
        Assert.Equal(new Vector2(160f, 90f), placement.ToCanvas(new Vector2(320f, 270f)));
    }

    /// <summary>A route the host takes to place the screen layer in the window.</summary>
    public enum Entry
    {
        Window,
        DeclaredLayout,
        UndeclaredLayout,
    }

    // A window or canvas with no area places nothing, through the window fit and through the layout
    // settled before a frame draws, with or without a declared resolution.
    [Theory]
    [InlineData(Entry.Window, 320f, 0)]
    [InlineData(Entry.Window, 0f, 640)]
    [InlineData(Entry.DeclaredLayout, 320f, 0)]
    [InlineData(Entry.UndeclaredLayout, 320f, 0)]
    public void AWindowOrCanvasWithNoArea_PlacesNothingThroughEitherEntryPoint(Entry entry, float canvasWidth, int windowWidth)
    {
        Vector2 canvas = new(canvasWidth, canvasWidth == 0f ? 0f : 180f);
        ScreenPlacement placement = entry switch
        {
            Entry.Window => FrameLayout.Placement(canvas, windowWidth, 540),
            Entry.DeclaredLayout => Layout((320, 180), View(canvas), windowWidth, 720).Layer,
            _ => Layout(null, View(canvas), windowWidth, 720).Layer,
        };

        Assert.Equal(0f, placement.Scale);
    }

    // A declared surface fills the window edge to edge on its binding axis at the fractional scale,
    // whatever its sampling, with bars only on the other axis. 256 by 224 binds on the height of a
    // 1280 by 720 window, at 720 / 224 rather than the 3 a whole scale would leave it at.
    [Fact]
    public void TheRenderSurface_FillsTheBindingAxisEdgeToEdge()
    {
        ScreenPlacement placement = FrameLayout.Placement(new Vector2(256f, 224f), 1280, 720);

        Assert.Equal(720f, MathF.Round(224 * placement.Scale));
        Assert.Equal(new Vector2(228f, 0f), placement.Origin);
    }

    // A bar of an odd number of pixels has no whole-pixel centre, and a present origin on a half pixel
    // puts every texel boundary of a point-sampled blit on a pixel centre. 1904 by 1041 fits 320 by
    // 180 at 1041 / 180, leaving a pillar total of 53 pixels.
    [Fact]
    public void TheRenderSurface_IsPresentedOnWholePixelsWhateverTheBarsArePlacedOn()
    {
        ScreenPlacement placement = FrameLayout.Placement(new Vector2(320f, 180f), 1904, 1041);

        Assert.Equal(MathF.Truncate(placement.Origin.X), placement.Origin.X);
        Assert.Equal(MathF.Truncate(placement.Origin.Y), placement.Origin.Y);
    }

    // Under integer scaling the surface takes the largest whole scale its resolution fits the window at,
    // centred on whole pixels. An axis the fit holds is barred. The axis it grows takes every surface
    // pixel the window has room for at that scale, up to four times the held axis, and a camera of
    // another aspect than the resolution grows the same way. A window smaller than the resolution, or
    // a resolution already past four times its held axis, is laid out as it is without the setting.
    [Theory]
    [InlineData(ViewportFit.Letterbox, 256, 224, 256f, 224f, 3440, 1440, 256, 224, 6f, 952f, 48f)]
    [InlineData(ViewportFit.Expand, 320, 180, 320f, 180f, 3440, 1440, 430, 180, 8f, 0f, 0f)]
    [InlineData(ViewportFit.Expand, 320, 180, 320f, 180f, 1000, 1000, 320, 333, 3f, 20f, 0f)]
    [InlineData(ViewportFit.Expand, 320, 180, 160f, 120f, 1400, 800, 350, 180, 4f, 0f, 40f)]
    [InlineData(ViewportFit.FixedHeight, 320, 180, 320f, 180f, 1000, 1000, 333, 180, 3f, 0f, 230f)]
    [InlineData(ViewportFit.FixedHeight, 400, 250, 400f, 250f, 5120, 1440, 1000, 250, 5f, 60f, 95f)]
    [InlineData(ViewportFit.FixedHeight, 640, 128, 128f, 128f, 1280, 256, 640, 128, 0f, 0f, 0f)]
    [InlineData(ViewportFit.Expand, 128, 640, 128f, 640f, 256, 1280, 128, 640, 0f, 0f, 0f)]
    [InlineData(ViewportFit.Letterbox, 256, 224, 256f, 224f, 200, 200, 256, 224, 0f, 0f, 0f)]
    public void UnderIntegerScaling_TheSurfaceTakesTheLargestWholeScaleThatFits(
        ViewportFit fit,
        int resolutionWidth,
        int resolutionHeight,
        float cameraWidth,
        float cameraHeight,
        int windowWidth,
        int windowHeight,
        int surfaceWidth,
        int surfaceHeight,
        float scale,
        float left,
        float top)
    {
        (int, int) resolution = (resolutionWidth, resolutionHeight);
        FrameView view = View(new Vector2(resolutionWidth, resolutionHeight), new Vector2(cameraWidth, cameraHeight), fit);

        ScreenLayout layout = Layout(resolution, view, windowWidth, windowHeight, integerScaling: true);

        if (scale == 0f)
        {
            Assert.Equal(Layout(resolution, view, windowWidth, windowHeight), layout);
            return;
        }

        Assert.Equal((surfaceWidth, surfaceHeight), layout.Surface);
        Assert.Equal(new ScreenPlacement(new Vector2(left, top), scale), layout.Present);
        Assert.Equal((1, TextureSampling.Point), FrameLayout.PresentPass(pixelPerfect: true, layout.Present.Scale));
    }

    // A pixel-perfect surface keeps one point blit at a whole scale and filters straight down below
    // 1. At a fractional scale above 1 it is point-prescaled to the next whole scale and filtered down
    // from there. Any other surface always takes one linear blit.
    [Theory]
    [InlineData(true, 1f, 1, true)]
    [InlineData(true, 0.75f, 1, false)]
    [InlineData(true, 720f / 224f, 4, false)]
    [InlineData(false, 720f / 224f, 1, false)]
    [InlineData(false, 1f, 1, false)]
    public void ThePresentPass_PrescalesAPixelPerfectSurfaceOnlyAtAFractionalScaleAboveOne(
        bool pixelPerfect,
        float scale,
        int prescale,
        bool pointBlit)
    {
        Assert.Equal((prescale, pointBlit ? TextureSampling.Point : TextureSampling.Linear), FrameLayout.PresentPass(pixelPerfect, scale));
    }

    [Fact]
    public void OnASurfaceNoLargerThanTheCanvas_TheLayerSitsAtItsCorner()
    {
        Assert.Equal(Vector2.Zero, FrameLayout.ScreenSlack(320, 180, Canvas));
    }

    [Fact]
    public void OnASurfaceTheCameraGrew_TheLayerStaysTheCanvasCentredInIt()
    {
        // Expand and FixedHeight draw a wider surface to reveal more world. The layer is the canvas,
        // centred on whole pixels so it lands on the grid the world already used.
        Assert.Equal(new Vector2(40f, 0f), FrameLayout.ScreenSlack(400, 180, Canvas));
        Assert.Equal(new Vector2(0f, 10f), FrameLayout.ScreenSlack(320, 201, Canvas));
    }

    [Fact]
    public void ASampledMouse_ReadsACanvasPositionThroughTheWholeTwoStepPlacement()
    {
        // The layer sits at the slack inside the surface, and the surface is presented at its own
        // placement: a window pixel unwinds both at once.
        Vector2 slack = FrameLayout.ScreenSlack(400, 180, Canvas);
        ScreenPlacement presented = FrameLayout.Placement(new Vector2(400f, 180f), 800, 360);
        ScreenPlacement layer = new(presented.Origin + (slack * presented.Scale), presented.Scale);

        Assert.Equal(2f, layer.Scale);
        Assert.Equal(new Vector2(80f, 0f), layer.Origin);
        Assert.Equal(Vector2.Zero, layer.ToCanvas(new Vector2(80f, 0f)));
        Assert.Equal(new Vector2(320f, 180f), layer.ToCanvas(new Vector2(720f, 360f)));
    }

    [Fact]
    public void AMouseOffTheLayer_ReadsOffTheCanvas()
    {
        ScreenPlacement placement = FrameLayout.Placement(Canvas, 640, 540);

        // In the bar above the layer, and past its right edge.
        Assert.Equal(new Vector2(0f, -45f), placement.ToCanvas(Vector2.Zero));
        Assert.Equal(320.5f, placement.ToCanvas(new Vector2(641f, 90f)).X);
    }

    // The host samples the mouse before the first frame draws. The placement is settled from the
    // frame view and the window up front: window pixels are never handed over as canvas pixels.
    [Fact]
    public void BeforeAFrameHasDrawn_AWindowPixelAlreadyReadsThroughTheLayersPlacement()
    {
        ScreenPlacement declared = Layout((320, 180), View(Canvas), 1280, 720).Layer;

        Assert.Equal(4f, declared.Scale);
        Assert.Equal(new Vector2(40f, 25f), declared.ToCanvas(new Vector2(160f, 100f)));

        // With no declared resolution the canvas is the configured window, which fills it at scale 1.
        Vector2 window = new(1280f, 720f);
        ScreenPlacement windowed = Layout(null, View(window, window), 1280, 720).Layer;

        Assert.Equal(1f, windowed.Scale);
        Assert.Equal(new Vector2(160f, 100f), windowed.ToCanvas(new Vector2(160f, 100f)));
    }

    // One routine resolves the surface, the slack in it and the present. The layer a pointer is
    // sampled through before the first frame is the layer that frame draws at, also under a fit that
    // grows the surface past the declared resolution on a window of another aspect.
    [Theory]
    [InlineData(ViewportFit.Letterbox, 320, 180, 3f, 0f, 1f)]
    [InlineData(ViewportFit.Expand, 320, 180, 3f, 0f, 1f)]
    [InlineData(ViewportFit.FixedHeight, 320, 180, 3f, 0f, 1f)]
    public void TheLayer_FollowsTheSurfaceTheCamerasFitAsksFor(
        ViewportFit fit,
        int surfaceWidth,
        int surfaceHeight,
        float scale,
        float originX,
        float originY)
    {
        // 960 by 542 is a hair narrower than the canvas: the two thirds of a row Expand would reveal
        // round down to none. The surface stays the canvas with a one-pixel bar.
        ScreenLayout layout = Layout((320, 180), View(Canvas, Canvas, fit), 960, 542);

        Assert.Equal((surfaceWidth, surfaceHeight), layout.Surface);
        Assert.Equal(scale, layout.Layer.Scale);
        Assert.Equal(new Vector2(originX, originY), layout.Layer.Origin);
    }

    // A canvas declared apart from the render resolution is not in the surface's pixels: an HD
    // interface over a low-resolution world, or the reverse, takes the canvas's own fit of the
    // window over the presented surface, and the pointer reads through that same placement. A screen
    // root sorted with the world draws on the surface where that fit falls, at the surface's resolution.
    [Fact]
    public void ACanvasApartFromTheResolution_TakesItsOwnFitOfTheWindowOverThePresentedSurface()
    {
        ScreenLayout layout = Layout((320, 180), View(new Vector2(1280f, 720f), Canvas), 1920, 1080);

        Assert.False(layout.ScreenOnSurface);
        Assert.Equal((320, 180), layout.Surface);
        Assert.Equal(6f, layout.Present.Scale);
        Assert.Equal(1.5f, layout.Layer.Scale);
        Assert.Equal(Vector2.Zero, layout.Layer.Origin);
        Assert.Equal(new Vector2(640f, 360f), layout.Layer.ToCanvas(new Vector2(960f, 540f)));
        Assert.Equal(new ScreenPlacement(Vector2.Zero, 0.25f), layout.OnSurface);
    }

    [Fact]
    public void OnASurfaceTheFitGrew_TheLayerSitsAtItsSlackInsideThePresentedSurface()
    {
        // FixedHeight on a 2:1 window spans 360 world units across the 320-pixel canvas. The
        // surface is 360 wide and the canvas sits 20 pixels into it.
        ScreenLayout layout = Layout(
            (320, 180),
            View(Canvas, Canvas, ViewportFit.FixedHeight),
            1440,
            720);

        Assert.Equal((360, 180), layout.Surface);
        Assert.Equal(new Vector2(20f, 0f), layout.OnSurface.Origin);
        Assert.Equal(1f, layout.OnSurface.Scale);
        Assert.Equal(4f, layout.Present.Scale);
        Assert.Equal(new Vector2(80f, 0f), layout.Layer.Origin);
        Assert.Equal(Vector2.Zero, layout.Layer.ToCanvas(new Vector2(80f, 0f)));
    }

    // A surface drawn a whole factor larger puts the world and the screen layer on the same
    // window pixels at every factor its limit allows, whether the present is whole (4 on 1024 by
    // 896) or fractional (1080 / 224, prescaled to 5). The factor chosen for a zoom-out is the smallest
    // allowed that reaches it, and the limit past it.
    [Theory]
    [InlineData(1024, 896, 1f, 1)]
    [InlineData(1024, 896, 1.5f, 2)]
    [InlineData(1024, 896, 3f, 4)]
    [InlineData(1024, 896, 8f, 4)]
    [InlineData(1920, 1080, 1.5f, 5)]
    public void AnEnlargedSurface_PresentsOnTheSamePixels(int outputWidth, int outputHeight, float zoomOut, int factor)
    {
        Vector2 resolution = new(256f, 224f);
        ScreenLayout layout = Layout((256, 224), View(resolution, resolution * zoomOut), outputWidth, outputHeight);
        int limit = FrameLayout.SurfaceFactorLimit(pixelPerfect: true, layout.Present.Scale);

        Assert.Equal(factor, FrameLayout.SurfaceFactor(zoomOut, limit));
        for (int allowed = 2; allowed <= limit; allowed++)
        {
            if (limit % allowed == 0)
            {
                Assert.Equal(Presented(layout, 1), Presented(layout, allowed));
            }
        }
    }

    // Where the world's corners and the screen layer's corner land in the window, as the present
    // blits them.
    private static (float Left, float Top, float Right, float Bottom, Vector2 Screen) Presented(in ScreenLayout layout, int factor)
    {
        ScreenLayout drawn = FrameLayout.Enlarge(layout, factor);
        (int prescale, TextureSampling _, float scale) = FrameLayout.PresentPass(pixelPerfect: true, layout.Present.Scale, factor);
        Letterbox world = drawn.World;
        Vector2 origin = drawn.Present.Origin;

        return (
            origin.X + (world.X * prescale * scale),
            origin.Y + (world.Y * prescale * scale),
            origin.X + ((world.X + world.Width) * prescale * scale),
            origin.Y + ((world.Y + world.Height) * prescale * scale),
            origin + (drawn.OnSurface.Origin * prescale * scale));
    }
}
