using System.Numerics;
using Capsule.Rendering;
using Capsule.Runtime.Rendering;

namespace Capsule.Tests.Runtime;

// How a frame drawn between two fixed steps places a sprite: on a pixel-perfect frame, interpolated and rounded once
// against the camera's unsnapped corner, and otherwise interpolated as it stands. Each frame here is resolved from its
// camera as the renderer resolves it, and each sprite placed as the vertex stage places it.
public sealed class PixelPerfectMotionTests
{
    private static readonly (int Width, int Height) Surface = (320, 180);

    private static readonly Vector2 Span = new(320f, 180f);

    private static IEnumerable<float> Alphas() => Enumerable.Range(0, 241).Select(static step => step / 240f);

    // Two sprites a whole number of pixels apart are drawn that many pixels apart at every fraction of the step, as
    // the tiles of a scrolling map are, while the camera crosses pixels under them.
    [Fact]
    public void TwoSpritesAWholeNumberOfPixelsApart_ChangePixelOnTheSameFrame()
    {
        CameraView camera = new(new Vector2(160.3f, 90.2f), new Vector2(163.9f, 91.45f), Span);
        (Vector2 Previous, Vector2 Current) near = (new Vector2(40.2f, 20.6f), new Vector2(51.1f, 20.6f));
        (Vector2 Previous, Vector2 Current) far = (near.Previous + new Vector2(16f, 3f), near.Current + new Vector2(16f, 3f));

        Assert.All(Alphas(), alpha => Assert.Equal(new Vector2(16f, 3f), Drawn(camera, alpha, far) - Drawn(camera, alpha, near)));
    }

    // A sprite holding its distance from the camera's corner holds its pixel at every fraction of the step, a whole
    // number of pixels away or not, as a subject a camera follows with any offset or lag does.
    [Theory]
    [InlineData(5f)]
    [InlineData(5.45f)]
    [InlineData(-3.5f)]
    [InlineData(127.96875f)]
    public void ASpriteHoldingItsDistanceFromTheCamera_HoldsItsPixel(float apart)
    {
        CameraView camera = new(new Vector2(160.4f, 90f), new Vector2(161.86875f, 90f), Span);
        Vector2 from = camera.At(0f).Place(1f, Span).Position;
        Vector2 to = camera.At(1f).Place(1f, Span).Position;
        (Vector2 Previous, Vector2 Current) rider = (from + new Vector2(apart, 40f), to + new Vector2(apart, 40f));
        Vector2 held = Drawn(camera, 0f, rider);

        Assert.All(Alphas(), alpha => Assert.Equal(held, Drawn(camera, alpha, rider)));
    }

    // A sprite drifting one way across the view moves one way in whole pixels across consecutive steps, not only
    // within one, here walking at 1.2 pixels a step under a camera at 1.5.
    [Fact]
    public void ASpriteDriftingAcrossTheView_NeverStepsBackAcrossSteps()
    {
        float last = float.PositiveInfinity;
        for (int step = 0; step < 40; step++)
        {
            CameraView camera = new(new Vector2(160.3f + (1.5f * step), 90f), new Vector2(160.3f + (1.5f * (step + 1)), 90f), Span);
            (Vector2 Previous, Vector2 Current) walker = (new Vector2(40.37f + (1.2f * step), 20f), new Vector2(40.37f + (1.2f * (step + 1)), 20f));
            foreach (float alpha in Alphas())
            {
                float x = Drawn(camera, alpha, walker).X;
                Assert.True(x <= last, $"step {step} alpha {alpha}: drawn at {x} after {last}");
                last = x;
            }
        }
    }

    // A point still in the world is drawn within half a pixel, and the midpoint's margin, of where the camera's
    // unsnapped corner places it, at every fraction of a walk and of a dash.
    [Theory]
    [InlineData(1.46875f)]
    [InlineData(3.45703125f)]
    [InlineData(-2.3f)]
    public void AStillPoint_IsDrawnWithinHalfAPixelOfItsTruePlace(float move)
    {
        Vector2 point = new(97f, 61.25f);
        for (int step = 0; step < 16; step++)
        {
            float from = 160.3f + (step * move);
            CameraView camera = new(new Vector2(from, 90f), new Vector2(from + move, 90.375f), Span);
            Assert.All(Alphas(), alpha =>
            {
                Vector2 truly = point - camera.At(alpha).Place(1f, Span).Position;
                Vector2 off = Vector2.Abs(Drawn(camera, alpha, (point, point)) - truly);

                Assert.InRange(MathF.Max(off.X, off.Y), 0f, 0.5f + (1f / 32f));
            });
        }
    }

    // A scrolled layer rounds against its own unsnapped corner, not one snapped from the world's, and a point on it
    // is drawn within half a pixel of where that corner places it, at any factor.
    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.25f)]
    [InlineData(1.5f)]
    public void APointOnAScrolledLayer_IsDrawnWithinHalfAPixelOfItsLayersPlace(float factor)
    {
        Vector2 point = new(97f, 61.25f);
        for (int step = 0; step < 16; step++)
        {
            float from = 160.3f + (step * 1.46875f);
            CameraView camera = new(new Vector2(from, 90f), new Vector2(from + 1.46875f, 90f), Span);
            Assert.All(Alphas(), alpha =>
            {
                (WorldFrame frame, float scale) = Frame(camera, alpha, pixelPerfect: true);
                Vector2 corner = camera.At(alpha).Place(1f, Span).Position;
                GridPlacement layer = frame.Layer(frame.Base, new Vector2(factor), Vector2.Zero);
                Vector2 off = Vector2.Abs(((layer.Place(point, point) - frame.Corner) * scale) - ((point - layer.LayerCorner) * scale));

                Vector2 parallax = ScrollLayout.Parallax(corner, Span, camera.ScrollCenter);
                Assert.Equal(ScrollLayout.Corner(corner, parallax, new Vector2(factor), Vector2.Zero), layer.LayerCorner);
                Assert.InRange(MathF.Max(off.X, off.Y), 0f, 0.5f + (1f / 32f));
            });
        }
    }

    // At the step's end the frame draws what a run held at that step draws, as a capture does. The zooming camera
    // changes scale across the step, and the frame far out holds positions least finely.
    [Theory]
    [InlineData(160.3f, 163.9f, 1f, 41.3f, 52.75f)]
    [InlineData(160.3f, 158.15f, 1.25f, 41.3f, 30.6f)]
    [InlineData(9001.7f, 9004.35f, 1f, 9010.55f, 9012.2f)]
    public void AtAStepsEnd_TheFrameDrawsWhatARunHeldThereDraws(float from, float to, float zoom, float sprite, float moved)
    {
        CameraView camera = new(new Vector2(from, 90f), new Vector2(to, 90f), Span / zoom) { PreviousSize = Span };
        CameraView held = camera.At(1f) with { PreviousCenter = camera.Center, PreviousSize = camera.Size, PreviousOffset = camera.Offset };
        Vector2 end = new(moved, 30.3f);

        Assert.Equal(Drawn(held, 0.37f, (end, end)), Drawn(camera, 1f, (new Vector2(sprite, 30.3f), end)));
    }

    // A sprite moving through the step is drawn at each end exactly where that end alone puts it, where the
    // interpolated sum would miss its pixel by a float step.
    [Fact]
    public void AMovingSprite_IsDrawnAtEachEndExactly()
    {
        GridPlacement start = new(Vector2.Zero, Vector2.Zero, 1f, 1f, 0f);
        GridPlacement end = start with { Alpha = 1f };
        Vector2 previous = new(-15.475f, 0f);
        Vector2 current = new(16.53125f, 0f);

        Assert.Equal(start.Place(previous, previous), start.Place(previous, current));
        Assert.Equal(end.Place(current, current), end.Place(previous, current));
    }

    // Points on the world's pixel grid a whole number of pixels apart, across a picture from the camera's corner, round
    // alike for any corner, out far and at a fractional scale, where float noise in an unsplit subtraction would part
    // them on some frames.
    [Theory]
    [InlineData(1f)]
    [InlineData(3f)]
    [InlineData(1.25f)]
    public void GridPoints_RoundAlikeWhereverTheCameraSits(float scale)
    {
        Random random = new(7);
        for (int frame = 0; frame < 20000; frame++)
        {
            Vector2 corner = new((float)((random.NextDouble() * 12000.0) - 3000.0), (float)(random.NextDouble() * 900.0));
            Vector2 near = new(MathF.Floor(corner.X / 16f) * 16f, MathF.Floor(corner.Y / 16f) * 16f);
            Vector2 first = PixelGrid.Pixels(corner, near, scale);
            for (int tile = 1; tile < 120; tile += 3)
            {
                Vector2 at = near + new Vector2(tile * 16f);

                Assert.Equal((at - near) * scale, PixelGrid.Pixels(corner, at, scale) - first);
            }
        }
    }

    // A click anywhere on a tile's first and last drawn pixels maps back inside that tile, with the camera a half
    // pixel in and anywhere else within a pixel.
    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.46875f)]
    [InlineData(0.53125f)]
    [InlineData(0.9f)]
    public void APixelOnThePicture_MapsBackOntoTheTileDrawnThere(float into)
    {
        CameraView camera = new(new Vector2(160f + into, 90f + into), new Vector2(160f + into, 90f + into), Span);
        (WorldFrame frame, float scale) = Frame(camera, 1f, pixelPerfect: true);
        for (int tile = 0; tile < 300; tile += 16)
        {
            Vector2 at = new(tile, tile);
            Vector2 first = (frame.Base.Place(at, at) - frame.Corner) * scale;
            Vector2 last = first + new Vector2((16f * scale) - 1f);
            foreach (Vector2 click in (ReadOnlySpan<Vector2>)[first, first + new Vector2(0.99f), last, last + new Vector2(0.99f)])
            {
                Vector2 picked = frame.Base.PointAt(click);

                Assert.InRange(picked.X, at.X, at.X + 16f - 0.0001f);
                Assert.InRange(picked.Y, at.Y, at.Y + 16f - 0.0001f);
            }
        }
    }

    // A pixel-perfect frame's picture is placed from the whole surface pixel nearest the camera's corner, and its
    // world layer rounds from the corner itself.
    [Fact]
    public void APixelPerfectFrame_PlacesItsPictureFromAWholePixel()
    {
        CameraView camera = new(new Vector2(160.4f, 90.7f), new Vector2(161.9f, 90.7f), Span);
        Assert.All(Alphas(), alpha =>
        {
            (WorldFrame frame, float scale) = Frame(camera, alpha, pixelPerfect: true);
            Vector2 corner = camera.At(alpha).Place(1f, Span).Position;

            Assert.Equal(corner, frame.Base.LayerCorner);
            Assert.Equal(frame.Corner * scale, PixelGrid.Whole(frame.Corner * scale));
            Assert.InRange(Vector2.Distance(frame.Corner, corner) * scale, 0f, 0.75f);
        });
    }

    // A frame that is not pixel-perfect places the camera and every sprite where each stands at the frame's
    // fraction of the step, unsnapped.
    [Fact]
    public void AFrameThatIsNotPixelPerfect_InterpolatesUnsnapped()
    {
        CameraView panning = new(new Vector2(160.4f, 90f), new Vector2(160.6f, 90f), Span);
        (Vector2 Previous, Vector2 Current) sprite = (new Vector2(40.2f, 20.7f), new Vector2(51.1f, 23.3f));

        Assert.All(Alphas(), alpha =>
        {
            (WorldFrame frame, _) = Frame(panning, alpha, pixelPerfect: false);
            Vector2 corner = panning.At(alpha).Place(1f, Span).Position;
            Vector2 at = StepInterpolation.Interpolate(sprite.Previous, sprite.Current, alpha);

            Assert.Equal(corner, frame.Corner);

            // The offset from the corner, added back to it, rounds as the vertex stage rounds it.
            Assert.Equal(corner + (at - corner), frame.Base.Place(sprite.Previous, sprite.Current));
        });
    }

    // The surface pixel a sprite at its two step ends is drawn on by a pixel-perfect frame at alpha.
    private static Vector2 Drawn(in CameraView camera, float alpha, (Vector2 Previous, Vector2 Current) sprite)
    {
        (WorldFrame frame, float scale) = Frame(camera, alpha, pixelPerfect: true);

        return (frame.Base.Place(sprite.Previous, sprite.Current) - frame.Corner) * scale;
    }

    // Where a frame at alpha places its world on the 320 by 180 surface, laid out as the renderer lays it out.
    private static (WorldFrame Frame, float Scale) Frame(in CameraView camera, float alpha, bool pixelPerfect)
    {
        FrameView view = new() { Camera = camera, PixelPerfect = pixelPerfect, Canvas = Span };
        CameraView at = camera.At(alpha);
        ScreenLayout layout = FrameLayout.Layout(Surface, at, view.Canvas, Surface.Width, Surface.Height, integerScaling: false);
        Rect world = at.Place(1f, layout.Span);

        return (WorldFrame.Resolve(view, alpha, in world, layout.Span, layout.World), layout.World.Scale);
    }
}
