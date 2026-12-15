using System.Numerics;
using Capsule.Assets;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Rendering;

// A fill draws a share of the frame, grown from one edge or one axis's center line in whole texels. The texels kept
// draw where the whole frame draws them, and everything but the draw reads the whole frame.
public sealed class SpriteFillTests
{
    private static readonly TextureHandle Atlas = new("atlas", ".png");

    // 10 texels by 6, its pivot 2 in from the left and 1 down. At the entity's (100, 50) it covers 98 to 108 by 49 to 55.
    private static readonly Sprite Frame = new(Atlas, new TextureRegion(10, 20, 10, 6), new Vector2(2f, 1f));

    private static readonly Vector2 At = new(100f, 50f);

    // A 16x8 frame at its corner, the period of a tiled run.
    private static readonly Sprite Tile = new(Atlas, new TextureRegion(4, 2, 16, 8));

    [Theory]
    [InlineData(FillOrigin.Left, 10, 20, 5, 6, 98f, 49f, 103f, 55f)]
    [InlineData(FillOrigin.Right, 15, 20, 5, 6, 103f, 49f, 108f, 55f)]
    [InlineData(FillOrigin.Top, 10, 20, 10, 3, 98f, 49f, 108f, 52f)]
    [InlineData(FillOrigin.Bottom, 10, 23, 10, 3, 98f, 52f, 108f, 55f)]
    [InlineData(FillOrigin.CenterHorizontal, 12, 20, 6, 6, 100f, 49f, 106f, 55f)]
    [InlineData(FillOrigin.CenterVertical, 10, 22, 10, 2, 98f, 51f, 108f, 53f)]
    public void EachOrigin_KeepsItsShareFromThere_WhereTheWholeFrameDrawsIt(
        FillOrigin origin, int x, int y, int width, int height, float left, float top, float right, float bottom)
    {
        SpriteRenderer renderer = new(Frame) { FillOrigin = origin, FillAmount = 0.5f };

        SpriteIntent drawn = DrawnOnce(renderer);

        Assert.Equal(new TextureRegion(x, y, width, height), drawn.Sprite.Region);
        Assert.Equal(Rect.FromEdges(left, top, right, bottom), Covered(drawn));
    }

    // The share rounds to the nearest whole texel as a tiled run's crop does, halves to even. A share rounding
    // to no texel draws nothing.
    [Theory]
    [InlineData(0.25f, 2)]
    [InlineData(0.75f, 8)]
    [InlineData(0.375f, 4)]
    [InlineData(0.04f, 0)]
    public void TheShare_RoundsToWholeTexels(float amount, int kept)
    {
        SpriteIntent[] drawn = Draw(new SpriteRenderer(Frame) { FillAmount = amount });

        Assert.Equal(kept == 0 ? [] : [kept], drawn.Select(sprite => sprite.Sprite.Region.Width));
    }

    [Theory]
    [InlineData(-1f, 0f)]
    [InlineData(2f, 1f)]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 1f)]
    public void AnAmountOutOfRange_ClampsAndNaNReadsAsZero(float written, float read)
    {
        SpriteRenderer renderer = new(Frame) { FillAmount = written };

        Assert.Equal(read, renderer.FillAmount);
        Assert.Equal(read == 0f ? [] : [Frame], Draw(renderer).Select(sprite => sprite.Sprite));
    }

    // A center fill drops the same whole texels from each end and keeps the frame's parity. 10 texels at 0.5 ask
    // for 5 and keep 6. A share under half a texel draws nothing, odd or even, and one just over it the middle.
    [Theory]
    [InlineData(10, 0.5f, 6)]
    [InlineData(10, 0.75f, 8)]
    [InlineData(10, 0.04f, 0)]
    [InlineData(9, 0.5f, 5)]
    [InlineData(9, 0.04f, 0)]
    [InlineData(9, 0.06f, 1)]
    [InlineData(10, 0.06f, 2)]
    public void ACenterFill_DropsTheSameTexelsFromEachEnd(int width, float amount, int kept)
    {
        Sprite frame = Frame with { Region = Frame.Region with { Width = width } };
        SpriteIntent[] drawn = Draw(new SpriteRenderer(frame) { FillOrigin = FillOrigin.CenterHorizontal, FillAmount = amount });

        Assert.Equal(kept == 0 ? [] : [(10 + ((width - kept) / 2), kept)], drawn.Select(sprite => (sprite.Sprite.Region.X, sprite.Sprite.Region.Width)));
    }

    // Any flip, the frame's own, the renderer's or a negative scale, leaves a center fill on the middle of the
    // frame as it draws: the same texels, two in from each side of the whole frame's cover.
    [Theory]
    [InlineData(true, false, 1f)]
    [InlineData(false, true, 1f)]
    [InlineData(false, false, -1f)]
    public void AFlip_LeavesACenterFillInPlace(bool frameFlip, bool rendererFlip, float scaleX)
    {
        Sprite frame = Frame with { FlipX = frameFlip };
        Vector2 scale = new(scaleX, 1f);
        Rect whole = Covered(DrawnOnce(new SpriteRenderer(frame) { FlipX = rendererFlip }, scale));

        SpriteIntent drawn = DrawnOnce(new SpriteRenderer(frame) { FlipX = rendererFlip, FillOrigin = FillOrigin.CenterHorizontal, FillAmount = 0.5f }, scale);

        Assert.Equal(new TextureRegion(12, 20, 6, 6), drawn.Sprite.Region);
        Assert.Equal(Rect.FromEdges(whole.Left + 2f, whole.Top, whole.Right - 2f, whole.Bottom), Covered(drawn));
    }

    // A fill of 0 draws nothing, untiled or across a finite run, where a tiling of 0 would draw the frame once.
    [Theory]
    [InlineData(FillOrigin.Left, 0f)]
    [InlineData(FillOrigin.Left, 40f)]
    [InlineData(FillOrigin.Right, 40f)]
    public void AFillOfZero_DrawsNothing(FillOrigin origin, float tiling)
    {
        SpriteRenderer renderer = new(Tile) { Tiling = new Vector2(tiling, 0f), FillOrigin = origin, FillAmount = 0f };

        Assert.Empty(Draw(renderer));
    }

    // The edges are the frame's as it draws: a frame that reads its region mirrored keeps the region's far texels
    // for its near edge, and draws them where the unmirrored frame's near half draws.
    [Theory]
    [InlineData(true, FillOrigin.Left, 15, 20, 5, 6, 103f, 55f)]
    [InlineData(false, FillOrigin.Top, 10, 23, 10, 3, 108f, 52f)]
    public void AFramesOwnFlip_KeepsItsRegionsFarTexelsForItsNearEdge(
        bool flipX, FillOrigin origin, int x, int y, int width, int height, float right, float bottom)
    {
        Sprite mirrored = Frame with { FlipX = flipX, FlipY = !flipX };
        SpriteRenderer renderer = new(mirrored) { FillOrigin = origin, FillAmount = 0.5f };

        SpriteIntent drawn = DrawnOnce(renderer);

        Assert.Equal(new TextureRegion(x, y, width, height), drawn.Sprite.Region);
        Assert.Equal((flipX, !flipX), (drawn.Sprite.FlipX, drawn.Sprite.FlipY));
        Assert.Equal(Rect.FromEdges(98f, 49f, right, bottom), Covered(drawn));
    }

    // A renderer's flip and a negative scale mirror the fill with the art about the pivot: the left half of the
    // frame as authored lands right of the pivot's mirror, from 97 to 102.
    [Theory]
    [InlineData(true, 1f)]
    [InlineData(false, -1f)]
    public void ARenderersFlipOrANegativeScale_MirrorsTheFillWithTheArt(bool flip, float scaleX)
    {
        SpriteRenderer renderer = new(Frame) { FlipX = flip, FillAmount = 0.5f };

        SpriteIntent drawn = DrawnOnce(renderer, new Vector2(scaleX, 1f));

        Assert.Equal(new TextureRegion(10, 20, 5, 6), drawn.Sprite.Region);
        Assert.True(drawn.MirrorsX);
        Assert.Equal(Rect.FromEdges(97f, 49f, 102f, 55f), Covered(drawn));
    }

    // The kept texels turn about the frame's own pivot, as the whole frame does.
    [Fact]
    public void ATurnedEntity_TurnsTheKeptTexelsAboutThePivot()
    {
        SpriteRenderer renderer = new(Frame) { FillOrigin = FillOrigin.Right, FillAmount = 0.5f };

        SpriteIntent drawn = DrawnOnce(renderer, Vector2.One, rotation: 0.5f);

        Assert.Equal(new Vector2(-3f, 1f), drawn.Sprite.Pivot);
        Assert.Equal((At, 0.5f), (drawn.Position, drawn.Rotation));
    }

    // The fill cuts the frame drawn: the variant's drawing, or a new frame written while it holds.
    [Fact]
    public void AVariantOrANewFrame_IsCutByTheFillItHolds()
    {
        Sprite other = new(Atlas, new TextureRegion(40, 0, 8, 4));
        SpriteRenderer renderer = new(Frame) { FillAmount = 0.5f, Variant = new SpriteVariant([Frame], [other]) };

        Assert.Equal(new TextureRegion(40, 0, 4, 4), DrawnOnce(renderer).Sprite.Region);

        renderer.Variant = null;
        renderer.Sprite = other with { Region = new TextureRegion(60, 0, 12, 4) };

        Assert.Equal(new TextureRegion(60, 0, 6, 4), DrawnOnce(renderer).Sprite.Region);
    }

    [Fact]
    public void Bounds_CoverTheWholeFrame_WhateverTheFillDraws()
    {
        SpriteRenderer renderer = new(Frame) { FillOrigin = FillOrigin.Bottom, FillAmount = 0f };
        EntityHierarchyFixtures.Node root = new(At);
        root.Add(renderer);

        Assert.Equal(Rect.FromEdges(98f, 49f, 108f, 55f), renderer.Bounds);
    }

    // A finite run fills as a whole. From its near edge it ends early, from its far edge it starts late, cutting
    // into its first copy, and from its center line it does both. Each pair is a copy's position and extent along
    // the run, half its units drawn.
    [Theory]
    [InlineData(FillOrigin.Left, new[] { 0f, 16f, 16f, 4f })]
    [InlineData(FillOrigin.Right, new[] { 20f, 12f, 32f, 8f })]
    [InlineData(FillOrigin.Top, new[] { 0f, 8f, 8f, 2f })]
    [InlineData(FillOrigin.Bottom, new[] { 10f, 6f, 16f, 4f })]
    [InlineData(FillOrigin.CenterHorizontal, new[] { 10f, 6f, 16f, 14f })]
    [InlineData(FillOrigin.CenterVertical, new[] { 5f, 3f, 8f, 7f })]
    public void AFiniteRun_FillsAsAWholeFromEachOrigin(FillOrigin origin, float[] copies)
    {
        bool across = origin is FillOrigin.Left or FillOrigin.Right or FillOrigin.CenterHorizontal;
        float extent = across ? 40f : 20f;
        SpriteRenderer renderer = new(Tile) { Tiling = across ? new Vector2(extent, 0f) : new Vector2(0f, extent), FillOrigin = origin, FillAmount = 0.5f };

        SpriteIntent[] drawn = Draw(renderer, Vector2.Zero);

        float[] along = drawn.SelectMany(sprite => across ? new[] { sprite.Position.X, sprite.Size.X } : [sprite.Position.Y, sprite.Size.Y]).ToArray();
        Assert.Equal(copies, along);
    }

    // The share of a run rounds once to whole texels of the whole run, halves to even, and the same count is kept
    // from either end. Over 18.6 units of a 16-texel frame, 0.01 asks for 0.186 texels and 0.5 for 9.3. Over 6 units
    // of a 3-texel frame, 0.75 asks for 4.5 and 0.25 for 1.5.
    [Theory]
    [InlineData(16, 18.6f, 0.01f, 0)]
    [InlineData(16, 18.6f, 0.5f, 9)]
    [InlineData(3, 6f, 0.75f, 4)]
    [InlineData(3, 6f, 0.25f, 2)]
    public void AFractionalShareOfARun_KeepsTheSameTexelsFromEitherEnd(int width, float extent, float amount, int texels)
    {
        foreach (FillOrigin origin in (FillOrigin[])[FillOrigin.Left, FillOrigin.Right])
        {
            Sprite frame = Tile with { Region = Tile.Region with { Width = width } };
            SpriteRenderer renderer = new(frame) { Tiling = new Vector2(extent, 0f), FillOrigin = origin, FillAmount = amount };

            Assert.Equal(texels, Draw(renderer, Vector2.Zero).Sum(sprite => sprite.Sprite.Region.Width));
        }
    }

    // A center fill of a run keeps the parity of the run's whole texels: 5 over a 3-texel frame and 5 units, 6 over 6.
    [Theory]
    [InlineData(5f, 0.5f, 3)]
    [InlineData(5f, 0.04f, 0)]
    [InlineData(6f, 0.75f, 4)]
    public void ACenterFilledRun_KeepsTheRunsParity(float extent, float amount, int texels)
    {
        Sprite frame = Tile with { Region = Tile.Region with { Width = 3 } };
        SpriteRenderer renderer = new(frame) { Tiling = new Vector2(extent, 0f), FillOrigin = FillOrigin.CenterHorizontal, FillAmount = amount };

        Assert.Equal(texels, Draw(renderer, Vector2.Zero).Sum(sprite => sprite.Sprite.Region.Width));
    }

    // A flip or a negative scale moves a run's fill with the art, to its other end or nowhere from the middle, and a
    // run one frame long fills as the frame alone does.
    [Theory]
    [InlineData(FillOrigin.Left, true, 1f)]
    [InlineData(FillOrigin.Right, true, 1f)]
    [InlineData(FillOrigin.Left, false, -1f)]
    [InlineData(FillOrigin.Right, false, -1f)]
    [InlineData(FillOrigin.CenterHorizontal, true, 1f)]
    public void AMirroredRunOneFrameLong_FillsAsTheFrameAlone(FillOrigin origin, bool flip, float scaleX)
    {
        Vector2 scale = new(scaleX, 1f);
        SpriteRenderer alone = new(Tile) { FlipX = flip, FillOrigin = origin, FillAmount = 0.25f };
        SpriteRenderer run = new(Tile) { FlipX = flip, Tiling = new Vector2(16f, 0f), FillOrigin = origin, FillAmount = 0.25f };

        SpriteIntent expected = DrawnOnce(alone, scale);
        SpriteIntent drawn = DrawnOnce(run, scale);

        Assert.Equal(expected.Sprite.Region, drawn.Sprite.Region);
        Assert.Equal(Covered(expected), Covered(drawn));
    }

    // An axis tiled without bound ignores the fill. The other axis, untiled, still crops the frame.
    [Theory]
    [InlineData(FillOrigin.Left, 16, 8)]
    [InlineData(FillOrigin.Top, 16, 4)]
    public void AnUnboundedAxis_IgnoresTheFill(FillOrigin origin, int width, int height)
    {
        SpriteRenderer renderer = new(Tile) { Tiling = new Vector2(float.PositiveInfinity, 0f), FillOrigin = origin, FillAmount = 0.5f };

        SpriteIntent[] drawn = Draw(renderer, Vector2.Zero);

        Assert.NotEmpty(drawn);
        Assert.All(drawn, sprite => Assert.Equal((width, height), (sprite.Sprite.Region.Width, sprite.Sprite.Region.Height)));
    }

    private static SpriteIntent DrawnOnce(SpriteRenderer renderer, Vector2? scale = null, float rotation = 0f) =>
        Assert.Single(Draw(renderer, At, scale ?? Vector2.One, rotation));

    private static SpriteIntent[] Draw(SpriteRenderer renderer) => Draw(renderer, At);

    private static SpriteIntent[] Draw(SpriteRenderer renderer, Vector2 position, Vector2? scale = null, float rotation = 0f)
    {
        EntityHierarchyFixtures.Node root = new(position) { Scale = scale ?? Vector2.One, Rotation = rotation };
        renderer.Entity?.Remove(renderer);
        root.Add(renderer);
        using SceneSimulation simulation = SpriteFixtures.Stepped(root);

        return simulation.View.Sprites.ToArray();
    }

    private static Rect Covered(in SpriteIntent drawn)
    {
        Assert.True(drawn.TryGetSweptBounds(out Rect covered));

        return covered;
    }
}
