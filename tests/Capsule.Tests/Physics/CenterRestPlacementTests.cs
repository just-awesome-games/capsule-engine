using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Physics;

// A RestsOnCenter body whose position the game sets, with CenterRestTests' 8x8 box.
public sealed class CenterRestPlacementTests
{
    // A body put on flat ground with a corner over the foot of a tiled 1:4 rise stands where it was put,
    // and walks up the rise. Moving out of the first cell it starts in must not carry it on into the next
    // cell's side. The mirrored run walks left up the same rise flipped.
    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void ABodyPutWithACornerInASlopesFoot_StandsThere_AndWalksUpTheSlope(float way)
    {
        Scene scene = SceneFixtures.Terrain(RiseGrid(way < 0f)).Started();
        SceneFixtures.Body body = CenterRestTests.Rest(scene, new Vector2(way > 0f ? 0f : RiseWidth - CenterRestTests.Edge, 0f));
        Vector2 put = new(way > 0f ? 42f : RiseWidth - 50f, 24f);

        body.Position = put;
        body.Mover.Move(new Vector2(0f, CenterRestTests.Gravity));

        Assert.Equal(put.X, body.Position.X);
        Assert.Equal(put.Y, body.Position.Y, CollisionTolerance.ContactSkin);
        for (int step = 0; step < 40; step++)
        {
            body.Mover.Move(new Vector2(way * CenterRestTests.Speed, CenterRestTests.Gravity));
            CenterRestTests.AssertClear(scene, body, CenterRestTests.Allowance);
        }

        Assert.True(body.Mover.IsOnFloor);
        Assert.True(way * (CenterRestTests.Center(body).X - (RiseWidth / 2f)) > 112f - (RiseWidth / 2f), $"it stopped at {body.Position}");
    }

    // A position the game sets in the open clears the sink. The body then sweeps from where the game put
    // it, and a ceiling 2 units above that place does not stop a 1.5 unit rise.
    [Fact]
    public void SettingThePositionInTheOpen_ClearsTheSink()
    {
        Scene scene = SceneFixtures.Terrain("........", "./......", "########").Started();
        scene.Add(new Block([new(64f, 0f), new(128f, 0f), new(128f, 18f), new(64f, 18f)]));
        SceneFixtures.Body body = CenterRestTests.Rest(scene, new Vector2(20f, 0f));
        CenterRestTests.AssertOnCenterFloor(scene, body);

        body.Position = new Vector2(96f, 20f);

        Assert.False(body.Mover.TestMove(new Vector2(0f, -1.5f)));
    }

    // A body put with its feet 2 units into a one-way ledge, solid sides or not, was never standing on
    // it, and falls on through it rather than being lifted onto its top.
    [Theory]
    [InlineData('-')]
    [InlineData('=')]
    public void ABodyPutWithItsFeetInAOneWayLedge_FallsOnThroughIt(char ledge)
    {
        Scene scene = SceneFixtures.Terrain("........", "........", new string(ledge, 8), "........", "########").Started();
        SceneFixtures.Body body = CenterRestTests.Rest(scene, new Vector2(20f, 0f));
        Vector2 put = new(20f, 26f);

        body.Position = put;
        body.Mover.Move(new Vector2(0f, CenterRestTests.Gravity));

        Assert.True(body.Position.Y > put.Y, $"it rose to {body.Position}");
    }

    private const float RiseWidth = 12 * SceneFixtures.TileSize;

    // Flat ground to x = 48, then a 1:4 rise over four cells onto a plateau 16 units higher, with ground
    // below all of it. Mirrored, the same terrain rises to the left.
    private static TileGrid RiseGrid(bool mirrored)
    {
        TileType Piece(string name, params Vector2[] points)
        {
            for (int index = 0; mirrored && index < points.Length; index++)
            {
                points[index].X = SceneFixtures.TileSize - points[index].X;
            }

            return new() { Name = name, Cell = 0, Layer = "solid", Shape = points };
        }

        int[] cells =
        [
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 2, 3, 4, 5, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        ];
        for (int row = 0; mirrored && row < 3; row++)
        {
            Array.Reverse(cells, row * 12, 12);
        }

        return new TileGrid(
            SceneFixtures.TileSize,
            12,
            3,
            [
                TileGrid.EmptyTile,
                new TileType { Name = "solid", Cell = 0, Layer = "solid" },
                Piece("rise-foot", new(0f, 16f), new(16f, 12f), new(16f, 16f)),
                Piece("rise-lower", new(0f, 12f), new(16f, 8f), new(16f, 16f), new(0f, 16f)),
                Piece("rise-upper", new(0f, 8f), new(16f, 4f), new(16f, 16f), new(0f, 16f)),
                Piece("rise-top", new(0f, 4f), new(16f, 0f), new(16f, 16f), new(0f, 16f)),
            ],
            cells,
            SceneFixtures.Atlas,
            1);
    }

    // A body put with its feet 2 units into the floor, probed first, then moved by a filter that leaves the
    // floor out, sweeps from where it was put. A roof that filter admits, its underside 1 unit above the
    // box, lets it pass beneath.
    [Fact]
    public void AMoveByAnotherFilter_FindsThePlacementAgainstIt()
    {
        Scene scene = SceneFixtures.Terrain("........", "........", "########").Started();
        scene.Add(new Block(new Vector2(29f, 0f), new Vector2(32f, 25f), layer: "roof"));
        SceneFixtures.Body body = CenterRestTests.Rest(scene, new Vector2(20f, 0f));
        body.Position = new Vector2(20f, 26f);

        Assert.False(body.Mover.TestMove(new Vector2(0f, -1f)));
        body.Mover.Move(new Vector2(4f, 0f), CollisionFilter.Of(scene.Collision.Layer("roof")));

        Assert.Equal(24f, body.Position.X, 3);
    }
}
