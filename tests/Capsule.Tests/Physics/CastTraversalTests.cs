using System.Numerics;
using Capsule.Physics;
using Capsule.Tests.Allocation;

namespace Capsule.Tests.Physics;

// A sweep walks the band its shape covers, which is O(width). The rectangle its bounds describe is
// O(width x height).

/// <summary>What a map-length grid traversal costs in cells reached, the one quantity that reads the same on every machine.</summary>
public sealed class CastTraversalTests
{
    private const int TileSize = CollisionWorkload.TileSize;
    private const int TilesWide = CollisionWorkload.TilesWide;
    private const int TilesHigh = CollisionWorkload.TilesHigh;

    private const float Across = TilesWide * TileSize;
    private const float Down = TilesHigh * TileSize;

    // The body the collision workload's mover sweeps across the same map.
    private const float MoverWidth = 12f;
    private const float MoverHeight = 24f;

    // A quarter of the map is already a collapse. Only a diagonal can make the claim: its bounds
    // describe every one of the TilesWide x TilesHigh cells, while an honest band comes in an order
    // of magnitude under. A flat sweep's bounds are its own band. It asserts the band alone.
    private const long RectangleCells = TilesWide * TilesHigh;

    [Fact]
    public void ShapeCast_AcrossTheMapDiagonal_TestsTheBandItSweepsAndNotItsBoundingRectangle()
    {
        CollisionWorld2D world = CollisionWorkload.World();
        CollisionFilter filter = world.Intern(CollisionWorkload.Solid, CollisionWorkload.Platform, CollisionWorkload.Actor);

        world.ResetDiagnostics();
        world.ShapeCast(
            Shape2D.Box(Vector2.Zero, new Vector2(MoverWidth, MoverHeight)),
            Vector2.Zero,
            new Vector2(Across, Down),
            filter,
            out _);

        AssertBand(world.GridCellsTested, BandCells(MoverWidth, MoverHeight, Down / Across), "a map-length diagonal cast");
        AssertNotTheRectangle(world.GridCellsTested, "a map-length diagonal cast");
    }

    [Fact]
    public void ShapeCast_AcrossTheFullWidth_TestsOnlyTheRowsItsShapeCovers()
    {
        CollisionWorld2D world = CollisionWorkload.World();
        CollisionFilter filter = world.Intern(CollisionWorkload.Solid, CollisionWorkload.Platform, CollisionWorkload.Actor);

        world.ResetDiagnostics();
        world.ShapeCast(
            Shape2D.Box(Vector2.Zero, new Vector2(MoverWidth, MoverHeight)),
            new Vector2(0f, (33f * TileSize) + 4f),
            new Vector2(Across, 0f),
            filter,
            out _);

        AssertBand(world.GridCellsTested, BandCells(MoverWidth, MoverHeight, 0f), "a map-length flat cast");
    }

    // A long diagonal sweep walks the colliders along its band and a short one those in its box. Swept whole or a
    // piece at a time, a path meets the same thing first.
    [Fact]
    public void ShapeCast_MeetsTheSameColliderSweptWholeOrInPieces()
    {
        const int Pieces = 64;
        Random random = new(11);
        CollisionWorld2D world = new();
        CollisionLayer layer = world.Layer(CollisionWorkload.Actor);
        CollisionFilter filter = world.Intern(CollisionWorkload.Actor);
        for (int index = 0; index < 120; index++)
        {
            Shape2D shape = index % 2 == 0 ? Shape2D.Circle(Vector2.Zero, 5f) : Shape2D.Box(Vector2.Zero, new Vector2(9f, 6f));
            world.Add(shape, new Vector2(random.NextSingle(), random.NextSingle()) * 1000f, layer);
        }

        int hits = 0;
        for (int cast = 0; cast < 200; cast++)
        {
            Shape2D moving = cast % 2 == 0 ? Shape2D.Circle(Vector2.Zero, 4f) : Shape2D.Box(Vector2.Zero, new Vector2(6f, 8f));
            Vector2 from = new Vector2(random.NextSingle(), random.NextSingle()) * 1000f;
            Vector2 travel = (new Vector2(random.NextSingle(), random.NextSingle()) * 1000f) - from;

            bool whole = world.ShapeCast(moving, from, travel, filter, out ShapeCastHit2D hit);
            bool pieced = false;
            ShapeCastHit2D piece = default;
            int at = 0;
            for (; at < Pieces && !pieced; at++)
            {
                pieced = world.ShapeCast(moving, from + (travel * at / Pieces), travel / Pieces, filter, out piece);
            }

            Assert.Equal(pieced, whole);
            Assert.Equal(piece.Target, hit.Target);
            Assert.Equal(whole ? (at - 1 + piece.Fraction) / Pieces : 0f, hit.Fraction, 1e-3f);
            hits += whole ? 1 : 0;
        }

        Assert.InRange(hits, 50, 190);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void ShapeCast_VerticallyAcrossASeam_VisitsBothColumnsToTheGridEdge(float direction)
    {
        CollisionWorld2D world = CollisionWorkload.World();
        CollisionFilter filter = world.Intern(CollisionWorkload.Solid);
        Vector2 origin = new(TileSize - (MoverWidth / 2f), direction > 0f ? -MoverHeight : Down);

        world.ResetDiagnostics();
        Assert.True(world.ShapeCast(
            Shape2D.Box(Vector2.Zero, new Vector2(MoverWidth, MoverHeight)),
            origin,
            new Vector2(0f, direction * (Down + MoverHeight)),
            filter,
            out _));

        Assert.Equal(2L * TilesHigh, world.GridCellsTested);
    }

    [Fact]
    public void Raycast_AcrossTheMapDiagonal_TestsOnlyTheCellsTheRayCrosses()
    {
        CollisionWorld2D world = CollisionWorkload.World();

        // Only the platform layer, and the ray climbs. Nothing stops it, and the walk runs the length
        // of the grid rather than ending at a first hit that would measure nothing.
        CollisionFilter filter = world.Intern(CollisionWorkload.Platform);

        world.ResetDiagnostics();
        Assert.False(world.Raycast(
            new Vector2(0.5f, Down - 0.5f),
            new Vector2(Across, -Down),
            MathF.Sqrt((Across * Across) + (Down * Down)),
            filter,
            out _));

        AssertBand(world.GridCellsTested, BandCells(0f, 0f, Down / Across), "a map-length diagonal ray");
        AssertNotTheRectangle(world.GridCellsTested, "a map-length diagonal ray");
    }

    // A RaycastAll whose span is full has the reach left of the Raycast that took one hit. It stops
    // in the same place rather than cell-testing the rest of the map for results it cannot keep.
    [Fact]
    public void ASaturatedRaycastAll_StopsWhereItsSpanFillsRatherThanWalkingOnToTheGridsEdge()
    {
        CollisionWorld2D world = CollisionWorkload.World();
        CollisionFilter filter = world.Intern(CollisionWorkload.Solid, CollisionWorkload.Platform, CollisionWorkload.Actor);
        RayHit2D[] one = new RayHit2D[1];

        // Along the floor, where every cell of the row is solid and the first one fills the span.
        Vector2 origin = new(8f, (41.5f * TileSize) + 0.5f);

        world.ResetDiagnostics();
        Assert.True(world.Raycast(origin, Vector2.UnitX, Across, filter, out RayHit2D _));
        long bounded = world.GridCellsTested;

        world.ResetDiagnostics();
        Assert.Equal(1, world.RaycastAll(origin, Vector2.UnitX, Across, filter, one));
        long saturated = world.GridCellsTested;

        Assert.True(
            saturated <= bounded + 1,
            FormattableString.Invariant(
                $"A saturated RaycastAll reached {saturated} grid cells against the nearest cast's {bounded}. It walks the grid past its limit."));
    }

    // The band a sweep covers, derived rather than measured. The box is inside a TileSize-wide
    // column over TileSize + width of travel in X, rising (TileSize + width) * slope over that
    // stretch. It occupies height + (TileSize + width) * slope of Y there. A span that long
    // crosses at most ceil(span / TileSize) boundaries, plus the row it starts inside.
    private static long BandCells(float width, float height, float slope)
    {
        float span = height + ((TileSize + width) * slope);
        long rowsPerColumn = (long)MathF.Ceiling(span / TileSize) + 1;

        return rowsPerColumn * TilesWide;
    }

    private static void AssertBand(long tested, long band, string what)
    {
        Assert.True(
            tested <= band,
            FormattableString.Invariant(
                $"{what} tested {tested} grid cells against a band of {band}. It covers more of each column than the shape sweeps."));
    }

    private static void AssertNotTheRectangle(long tested, string what)
    {
        Assert.True(
            tested < RectangleCells / 4,
            FormattableString.Invariant(
                $"{what} tested {tested} grid cells, within reach of the {RectangleCells} its swept bounds describe. The traversal has collapsed to the rectangle."));
    }
}
