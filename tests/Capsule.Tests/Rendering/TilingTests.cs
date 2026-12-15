using System.Numerics;
using Capsule.Assets;
using Capsule.Rendering;

namespace Capsule.Tests.Rendering;

public sealed class TilingTests
{
    private static readonly TextureHandle Atlas = new("atlas", ".png");

    // A 16x8 frame at its corner. A copy's position is its corner.
    private static readonly Sprite Frame = new(Atlas, new TextureRegion(4, 2, 16, 8));

    [Fact]
    public void ZeroTiling_DrawsTheFrameOnceAndUnchanged()
    {
        FrameView view = new();
        SpriteIntent sprite = At(new Vector2(3, 5));

        view.Add(sprite, Vector2.Zero);

        Assert.Equal([sprite], view.Sprites.ToArray());
    }

    // A finite extent covers that much from the frame's low edge, cropping the copy that reaches
    // past it to whole texels. An axis at zero draws that axis once.
    [Fact]
    public void AFiniteExtent_RepeatsAtTheDrawnSizeAndCropsTheFarCopy()
    {
        FrameView view = new();

        view.Add(At(new Vector2(3, 5)), new Vector2(40, 0));

        SpriteIntent[] copies = view.Sprites.ToArray();
        Assert.Equal(3, copies.Length);
        Assert.Equal([3f, 19f, 35f], copies.Select(copy => copy.Position.X));
        Assert.All(copies, copy => Assert.Equal(5f, copy.Position.Y));
        Assert.Equal(new Vector2(16, 8), copies[0].Size);
        Assert.Equal(new Vector2(16, 8), copies[1].Size);
        Assert.Equal(new Vector2(8, 8), copies[2].Size);
        Assert.Equal(new TextureRegion(4, 2, 8, 8), copies[2].Sprite.Region);
        Assert.Equal(new RenderMetrics(Submitted: 3, Visible: 3), view.Metrics);
    }

    // The period is the drawn extent. A scaled frame repeats at its scaled size and the crop is
    // measured in its scaled texels.
    [Fact]
    public void AScaledFrame_RepeatsAtItsScaledExtent()
    {
        FrameView view = new();
        SpriteIntent scaled = At(Vector2.Zero) with { Size = new Vector2(32, 16) };

        view.Add(scaled, new Vector2(40, 40));

        SpriteIntent[] copies = view.Sprites.ToArray();
        Assert.Equal(6, copies.Length);
        Assert.Equal(new Vector2(32, 0), copies[1].Position);
        Assert.Equal(new Vector2(8, 16), copies[1].Size);
        Assert.Equal(new TextureRegion(4, 2, 4, 8), copies[1].Sprite.Region);
        Assert.Equal(new Vector2(0, 16), copies[2].Position);
        Assert.Equal(new Vector2(0, 32), copies[4].Position);
        Assert.Equal(new Vector2(32, 8), copies[4].Size);
        Assert.Equal(new Vector2(8, 8), copies[5].Size);
    }

    // A cropped copy keeps the near texels of the frame as drawn, which on a mirrored axis are the
    // far texels of the region, and stays where its index puts it.
    [Fact]
    public void AMirroredFrame_CropsFromTheFarSideOfItsRegion()
    {
        FrameView view = new();
        SpriteIntent mirrored = At(new Vector2(3, 5)) with { FlipX = true, Sprite = Frame with { Pivot = new Vector2(16, 0) } };

        view.Add(mirrored, new Vector2(24, 0));

        SpriteIntent[] copies = view.Sprites.ToArray();
        Assert.Equal(2, copies.Length);
        Assert.All(copies, copy => Assert.True(copy.FlipX));
        Assert.Equal(new TextureRegion(12, 2, 8, 8), copies[1].Sprite.Region);
        Assert.Equal(new Vector2(19, 5), copies[1].Position);
        Assert.True(copies[1].TryGetSweptBounds(out Rect far));
        Assert.Equal(Rect.FromEdges(19, 5, 27, 13), far);
    }

    // A run kept only for a tail back from its drawn end cuts into its first copy, keeping the copy's far texels as
    // drawn, which on a mirrored axis are the region's near texels. Here one copy is cut at both ends, keeping 6 to 12.
    [Fact]
    public void ATail_CutsTheFirstCopysNearTexels_FromTheFarSideOfAMirroredRegion()
    {
        FrameView view = new();
        SpriteIntent mirrored = At(new Vector2(3, 5)) with { FlipX = true, Sprite = Frame with { Pivot = new Vector2(16, 0) } };

        view.Add(mirrored, new Vector2(12, 0), new Vector2(6, float.PositiveInfinity), fromEnd: true);

        SpriteIntent copy = Assert.Single(view.Sprites.ToArray());
        Assert.True(copy.FlipX);
        Assert.Equal(new TextureRegion(8, 2, 6, 8), copy.Sprite.Region);
        Assert.True(copy.TryGetSweptBounds(out Rect kept));
        Assert.Equal(Rect.FromEdges(9, 5, 15, 13), kept);
    }

    // The camera passes the frame in either direction: every copy on screen is there and none
    // off it is, whichever side of the authored frame the camera is on.
    [Theory]
    [InlineData(-100f, -112f, -96f)]
    [InlineData(100f, 80f, 96f)]
    public void AnUnboundedExtent_CoversTheCameraOnEitherSideOfTheFrame(float center, float firstCopy, float lastCopy)
    {
        FrameView view = new() { Camera = new CameraView(new Vector2(center, 4), new Vector2(20, 8)) };

        view.Add(At(Vector2.Zero), new Vector2(float.PositiveInfinity, 0));

        float[] corners = view.Sprites.ToArray().Select(copy => copy.Position.X).ToArray();
        Assert.Equal(firstCopy, corners.Min());
        Assert.Equal(lastCopy, corners.Max());
        Assert.Equal(2, corners.Length);
        Assert.All(corners, corner => Assert.Equal(0f, (corner % 16 + 16) % 16));
    }

    [Fact]
    public void AnUnboundedExtent_CoversTheWholeSweptRegionOfAMovingCamera()
    {
        FrameView view = new() { Camera = new CameraView(new Vector2(0, 4), new Vector2(64, 4), new Vector2(20, 8)) };

        view.Add(At(Vector2.Zero), new Vector2(float.PositiveInfinity, float.PositiveInfinity));

        Rect swept = view.Camera.SweptBounds;
        SpriteIntent[] copies = view.Sprites.ToArray();
        Assert.All(copies, copy =>
        {
            Assert.True(copy.TryGetSweptBounds(out Rect rect));
            Assert.True(rect.Intersects(swept));
        });

        float left = copies.Min(copy => copy.Position.X);
        float right = copies.Max(copy => copy.Position.X + copy.Size.X);
        Assert.True(left <= swept.Left);
        Assert.True(right >= swept.Right);
    }

    [Fact]
    public void AnUnboundedExtent_WithNothingToCullAgainst_DrawsTheFrameOnce()
    {
        FrameView view = new();
        SpriteIntent sprite = At(new Vector2(3, 5));

        view.Add(sprite, new Vector2(float.PositiveInfinity, float.PositiveInfinity));

        Assert.Equal([sprite], view.Sprites.ToArray());
    }

    [Theory]
    [InlineData(-1f, 0f)]
    [InlineData(0f, float.NaN)]
    [InlineData(float.NegativeInfinity, 8f)]
    public void ATilingThatIsNegativeOrNaN_DrawsNothing(float x, float y)
    {
        FrameView view = new();

        view.Add(At(Vector2.Zero), new Vector2(x, y));

        Assert.Empty(view.Sprites.ToArray());
        Assert.Equal(new RenderMetrics(Submitted: 0, Visible: 0), view.Metrics);
    }

    // Each copy is culled on its own. A finite run reaching past the camera costs only the copies
    // the camera can see, and the last of those stays whole: only the run's final copy is cropped.
    [Fact]
    public void CopiesAreCulledOneByOne()
    {
        FrameView view = new() { Camera = new CameraView(new Vector2(40, 4), new Vector2(20, 8)) };

        view.Add(At(Vector2.Zero), new Vector2(152, 0));

        SpriteIntent[] copies = view.Sprites.ToArray();
        Assert.Equal([16f, 32f, 48f], copies.Select(copy => copy.Position.X));
        Assert.All(copies, copy => Assert.Equal(new Vector2(16, 8), copy.Size));
    }

    // A turned run is the unturned run turned about the frame's pivot as one piece: each copy keeps its region,
    // size and drawn corner, and shares the frame's positions and turns at both ends. A run kept only for a tail cuts
    // into its first copy the same way.
    [Theory]
    [InlineData(false, float.PositiveInfinity)]
    [InlineData(true, float.PositiveInfinity)]
    [InlineData(false, 20f)]
    [InlineData(true, 20f)]
    public void ATurnedRun_IsTheUnturnedRunTurnedAboutThePivot(bool mirrored, float tail)
    {
        SpriteIntent flat = new(
            Frame with { Pivot = new Vector2(5, 3) },
            new Vector2(10, 10),
            new Vector2(12, 10),
            PreviousRotation: 0f,
            Rotation: 0f,
            new Vector2(16, 8),
            FlipX: mirrored,
            FlipY: false,
            ColorRgba.White);
        SpriteIntent turned = flat with { PreviousRotation = 0.3f, Rotation = 0.5f };
        FrameView flatView = new();
        FrameView turnedView = new();

        flatView.Add(flat, new Vector2(40, 0), new Vector2(tail, float.PositiveInfinity), fromEnd: true);
        turnedView.Add(turned, new Vector2(40, 0), new Vector2(tail, float.PositiveInfinity), fromEnd: true);

        SpriteIntent[] expected = flatView.Sprites.ToArray();
        SpriteIntent[] copies = turnedView.Sprites.ToArray();
        Assert.Equal(expected.Length, copies.Length);
        for (int i = 0; i < copies.Length; i++)
        {
            Assert.Equal(expected[i].Sprite.Region, copies[i].Sprite.Region);
            Assert.Equal(expected[i].Size, copies[i].Size);
            Assert.Equal(expected[i].Position - expected[i].DrawOrigin, copies[i].Position - copies[i].DrawOrigin);
            Assert.Equal((turned.PreviousPosition, turned.Position), (copies[i].PreviousPosition, copies[i].Position));
            Assert.Equal((0.3f, 0.5f), (copies[i].PreviousRotation, copies[i].Rotation));
        }

        Assert.Equal(new RenderMetrics(Submitted: expected.Length, Visible: expected.Length), turnedView.Metrics);
    }

    // A turned run is culled along its own axes. A long run with only its start in view emits only the copies
    // near the start.
    [Fact]
    public void ATurnedRun_IsCulledAlongItsOwnAxes()
    {
        FrameView view = new() { Camera = new CameraView(Vector2.Zero, new Vector2(40, 40)) };

        view.Add(At(Vector2.Zero) with { Rotation = MathF.PI / 2f, PreviousRotation = MathF.PI / 2f }, new Vector2(1600, 0));

        Assert.Equal(2, view.Sprites.ToArray().Length);
    }

    // A quarter turn in one step, seen from far along the run, sweeps more copies than the cap holds. The
    // copies seen at either end of the step are the ones kept, the run lying along X at the start and Y at the end.
    [Theory]
    [InlineData(4096f, 4f)]
    [InlineData(4f, 4096f)]
    public void AFastTurnSeenFromFar_KeepsTheCopiesSeenAtEitherEnd(float x, float y)
    {
        FrameView view = new() { Camera = new CameraView(new Vector2(x, y), new Vector2(40, 40)) };

        view.Add(Strip(Vector2.Zero, Vector2.Zero, previousRotation: 0f), new Vector2(float.PositiveInfinity, 0));

        int[] columns = view.Sprites.ToArray().Select(copy => (int)(-copy.Sprite.Pivot.X / 2f)).ToArray();
        Assert.Equal(Enumerable.Range(2038, 20), columns);
    }

    // A sweep that fits the cap exactly is kept whole: here a quarter-turned run sliding past a still camera.
    [Fact]
    public void ASweepThatFitsTheCap_IsKeptWhole()
    {
        FrameView view = new() { Camera = new CameraView(Vector2.Zero, new Vector2(32, 32)) };

        view.Add(Strip(new Vector2(0, 2016), Vector2.Zero, previousRotation: MathF.PI / 2f), new Vector2(float.PositiveInfinity, 0));

        Assert.Equal(1024, view.Sprites.ToArray().Length);
    }

    // A tiny period against a far region would place the copies past int.MaxValue. The range stops short of
    // it, and stepping past its last copy can't wrap.
    [Fact]
    public void AFarRegionOverATinyPeriod_StopsShortOfTheIntLimit()
    {
        TileRange range = TileRange.ForAxis(float.PositiveInfinity, 1f / 1024f, 0f, 1f / 1024f, culled: true, 3e6f, 3e6f + 40f);

        Assert.True(range.Last < int.MaxValue);
    }

    // A 2x8 frame at its corner, turned to a quarter by the step's end.
    private static SpriteIntent Strip(Vector2 previous, Vector2 position, float previousRotation) =>
        SpriteFixtures.Drawn(new Sprite(Atlas, new TextureRegion(4, 2, 2, 8)), previous, position, previousRotation, MathF.PI / 2f);

    private static SpriteIntent At(Vector2 corner) => SpriteFixtures.Drawn(Frame, corner, corner);
}
