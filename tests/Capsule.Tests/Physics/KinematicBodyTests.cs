using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

public sealed class KinematicBodyTests
{
    // One body per entity: two would each write the entity's position from their own sweep, and
    // the second one to run would silently undo the first.
    [Fact]
    public void ASecondBodyOnOneEntity_IsRefused()
    {
        SceneFixtures.Drifter carrier = new(Vector2.Zero);
        BoxCollider2D collider = new(new Vector2(8f, 8f));
        carrier.Add(collider);

        KinematicBody2D held = new(collider);
        carrier.Add(held);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => carrier.Add(new KinematicBody2D(collider)));

        Assert.Contains("KinematicBody2D", refused.Message, StringComparison.Ordinal);
        Assert.Same(held, carrier.Get<KinematicBody2D>());
    }

    // The pair is judged when the entity joins a scene, not as each component is attached. A
    // constructor may add them in either order.
    [Fact]
    public void AnEntityAddingItsBodyBeforeItsCollider_JoinsASceneAndMoves()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(8f, 8f), blocksOn: "solid", bodyFirst: true);

        scene.Add(body);

        MoveResult2D result = body.Mover.Move(new Vector2(0f, 60f));

        Assert.Same(scene, body.Scene);
        Assert.True(result.Blocked);
        Assert.Equal(24f, body.Position.Y, CollisionFixtures.Tolerance);
    }

    [Fact]
    public void ABodyWhoseColliderIsOnAnotherEntity_IsRefusedWhenItsEntityJoinsAScene()
    {
        Scene scene = new Scene().Started();

        SceneFixtures.Drifter elsewhere = new(Vector2.Zero);
        BoxCollider2D borrowed = new(new Vector2(8f, 8f));
        elsewhere.Add(borrowed);

        SceneFixtures.Drifter carrier = new(Vector2.Zero);
        carrier.Add(new KinematicBody2D(borrowed));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => scene.Add(carrier));

        Assert.Contains("same entity", refused.Message, StringComparison.Ordinal);
    }

    // The resting case gravity relies on: the landing step stops a slop short of the floor, and the
    // next step down is already flush and has to report the floor again rather than reading as air.
    [Fact]
    public void ABodySteppingDownOntoAFloor_ReportsItOnTheLandingStepAndOnTheFlushOneAfter()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 8f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(0f, 60f));

        Assert.True(body.Mover.IsOnFloor);
        Assert.Equal(new Vector2(0f, -1f), body.Mover.FloorNormal);
        Assert.False(body.Mover.IsOnWall);
        Assert.False(body.Mover.IsOnCeiling);

        body.Mover.Move(new Vector2(0f, 60f));

        Assert.True(body.Mover.IsOnFloor);
        Assert.Equal(new Vector2(0f, -1f), body.Mover.FloorNormal);
        Assert.Equal(24f, body.Position.Y, CollisionFixtures.Tolerance);
    }

    // Airborne. Nothing but the wall can be reported. The normal points back from the wall, which
    // is what tells the caller which side it is on.
    [Theory]
    [InlineData(30f, -1f)]
    [InlineData(-30f, 1f)]
    public void ABodyPushedSidewaysIntoAWall_ReportsAWallOnThatSide(float translation, float expectedNormalX)
    {
        Scene scene = SceneFixtures.Terrain("#..#", "#..#", "#..#").Started();
        SceneFixtures.Body body = new(new Vector2(32f, 24f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(translation, 0f));

        Assert.True(body.Mover.IsOnWall);
        Assert.Equal(expectedNormalX, body.Mover.WallNormal.X);
        Assert.False(body.Mover.IsOnFloor);
        Assert.Equal(Vector2.Zero, body.Mover.FloorNormal);
    }

    [Fact]
    public void ABodyRisingIntoACeiling_ReportsACeilingAndNothingElse()
    {
        Scene scene = SceneFixtures.Terrain("####", "....", "....").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 40f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(0f, -30f));

        Assert.True(body.Mover.IsOnCeiling);
        Assert.False(body.Mover.IsOnFloor);
        Assert.False(body.Mover.IsOnWall);
    }

    // The axes are swept separately. One diagonal step can be stopped by two different surfaces.
    [Fact]
    public void ABodySteppingDiagonallyIntoACorner_ReportsBothTheFloorAndTheWall()
    {
        Scene scene = SceneFixtures.Terrain("...#", "...#", "####").Started();
        SceneFixtures.Body body = new(new Vector2(32f, 16f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(20f, 20f));

        Assert.True(body.Mover.IsOnFloor);
        Assert.True(body.Mover.IsOnWall);
        Assert.Equal(new Vector2(0f, -1f), body.Mover.FloorNormal);
        Assert.Equal(-1f, body.Mover.WallNormal.X);
        Assert.False(body.Mover.IsOnCeiling);
    }

    // A step that ends exactly flush against a surface records a contact at fraction 1 and is still
    // applied in full. The span holds a surface that stopped nothing. The axis's blocked flag is
    // the only thing separating the two, and this is the case that says so.
    [Fact]
    public void ABodyStepDownEndingFlushOnAFloor_RecordsTheContactWithoutReportingAFloor()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 8f), blocksOn: "solid");
        scene.Add(body);

        // The bottom sits exactly 16 above the floor's top face, and the step is exactly 16.
        MoveResult2D result = body.Mover.Move(new Vector2(0f, 16f));

        ColliderContact2D[] flush = body.Mover.MoveContacts.ToArray();
        Assert.NotEmpty(flush);
        Assert.All(flush, contact => Assert.Equal(new Vector2(0f, -1f), contact.Normal));
        Assert.False(result.Blocked);
        Assert.Equal(new Vector2(0f, 16f), result.Translation);
        Assert.Equal(24f, body.Position.Y);

        Assert.False(body.Mover.IsOnFloor);
        Assert.False(body.Mover.IsOnWall);
        Assert.False(body.Mover.IsOnCeiling);
        Assert.Equal(Vector2.Zero, body.Mover.FloorNormal);
        Assert.Equal(Vector2.Zero, body.Mover.WallNormal);
    }

    // The flags are state as of the last move, not a standing description of where the body is: a
    // body that stops pressing into the floor stops reporting one, and a body that leaves its scene
    // forgets what stopped its last move.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatLandedThenMovesIntoNothingOrLeavesItsScene_ClearsEveryFlag(bool leaves)
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 8f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(0f, 60f));
        Assert.True(body.Mover.IsOnFloor);

        if (leaves)
        {
            scene.Remove(body);
        }
        else
        {
            body.Mover.Move(new Vector2(0f, -4f));
        }

        Assert.False(body.Mover.IsOnFloor);
        Assert.False(body.Mover.IsOnWall);
        Assert.False(body.Mover.IsOnCeiling);
        Assert.Equal(Vector2.Zero, body.Mover.FloorNormal);
        Assert.Equal(Vector2.Zero, body.Mover.WallNormal);
    }

    // From a resting position: into the floor is blocked, along it is not, and a diagonal the floor
    // cuts short is blocked although the slide along the floor is free.
    [Theory]
    [InlineData(0f, 4f, true)]
    [InlineData(4f, 0f, false)]
    [InlineData(-4f, 4f, true)]
    public void TestMove_AnswersForABodyRestingOnAFloor(float x, float y, bool expected)
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 24f), blocksOn: "solid");
        scene.Add(body);

        Assert.Equal(expected, body.Mover.TestMove(new Vector2(x, y)));
    }

    [Fact]
    public void TestMove_LeavesThePositionAndTheLastMovesFlagsAlone()
    {
        Scene scene = SceneFixtures.Terrain("....", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(24f, 8f), blocksOn: "solid");
        scene.Add(body);

        body.Mover.Move(new Vector2(0f, 60f));
        Vector2 landed = body.Position;
        Assert.True(body.Mover.IsOnFloor);

        Assert.True(body.Mover.TestMove(new Vector2(0f, 40f)));
        Assert.False(body.Mover.TestMove(new Vector2(0f, -40f)));

        Assert.Equal(landed, body.Position);
        Assert.True(body.Mover.IsOnFloor);
        Assert.Equal(new Vector2(0f, -1f), body.Mover.FloorNormal);
        Assert.False(body.Mover.IsOnWall);
        Assert.False(body.Mover.IsOnCeiling);
    }

    // The corner-correction question: the rise is blocked where the body stands and free four units
    // over, and nothing is moved to find that out.
    [Fact]
    public void TestMove_FromAnOffsetOrigin_AnswersForThatOriginWithoutMovingTheBody()
    {
        Scene scene = SceneFixtures.Terrain("##.#", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(28f, 24f), blocksOn: "solid");
        scene.Add(body);

        Assert.True(body.Mover.TestMove(new Vector2(0f, -12f)));
        Assert.False(body.Mover.TestMove(new Vector2(0f, -12f), new Vector2(4f, 0f)));
        Assert.Equal(new Vector2(28f, 24f), body.Position);
    }

    // A move of no length is never stopped, even from inside a solid.
    [Fact]
    public void TestMove_OfNoLength_IsNotBlocked()
    {
        Scene scene = new Scene().Started();
        scene.Add(new Block(Vector2.Zero, new Vector2(8f, 8f)));
        SceneFixtures.Body body = new(new Vector2(4f, 4f), CollisionFixtures.Solid);
        scene.Add(body);

        Assert.False(body.Mover.TestMove(Vector2.Zero));
    }

    // The farther block holds the lower slot and is met within the same moment of a long sweep.
    [Fact]
    public void TestMove_WithAContact_ReportsTheNearerOfTwoSurfacesMetTogether()
    {
        Scene scene = new Scene().Started();
        Block near = new(new Vector2(8f, 100f), new Vector2(8f, 8f));
        scene.Add(new Block(new Vector2(0f, 100.05f), new Vector2(8f, 8f)));
        scene.Add(near);
        SceneFixtures.Body body = new(new Vector2(4f, 0f), CollisionFixtures.Solid);
        scene.Add(body);

        Assert.True(body.Mover.TestMove(new Vector2(0f, 1000f), out ColliderContact2D contact));
        Assert.Same(near, contact.OtherEntity);
    }

    // The rise comes back with the cell that cuts it short, described as a move's contact is, and the free rise from the
    // offset with no contact.
    [Fact]
    public void TestMove_WithAContact_ReportsWhatFirstStopsTheMove()
    {
        Scene scene = SceneFixtures.Terrain("##.#", "....", "####").Started();
        SceneFixtures.Body body = new(new Vector2(28f, 24f), blocksOn: "solid");
        scene.Add(body);

        Assert.True(body.Mover.TestMove(new Vector2(0f, -12f), out ColliderContact2D ceiling));
        Assert.Equal(new Vector2(0f, 1f), ceiling.Normal);
        Assert.Equal((1, 0), (ceiling.Tile!.Value.X, ceiling.Tile.Value.Y));

        Assert.False(body.Mover.TestMove(new Vector2(0f, -12f), new Vector2(4f, 0f), out ColliderContact2D free));
        Assert.Null(free.Tile);
        Assert.Equal(Vector2.Zero, free.Normal);
    }

    // A surface exactly at MaxFloorAngle is a floor despite the rounding in its normal, and a degree
    // past it is a wall. Seen from below, the same two angles are a ceiling and a wall.
    [Theory]
    [InlineData(40f, -1f, SurfaceKind.Floor)]
    [InlineData(41f, -1f, SurfaceKind.Wall)]
    [InlineData(40f, 1f, SurfaceKind.Ceiling)]
    [InlineData(41f, 1f, SurfaceKind.Wall)]
    public void ClassifyNormal_CountsASurfaceAtMaxFloorAngleAsAFloorOrCeiling(float degrees, float verticalSign, SurfaceKind expected)
    {
        KinematicBody2D body = new(new BoxCollider2D(new Vector2(8f, 8f))) { MaxFloorAngle = 40f };
        float radians = degrees * (MathF.PI / 180f);

        Assert.Equal(expected, body.ClassifyNormal(new Vector2(MathF.Sin(radians), verticalSign * MathF.Cos(radians))));
    }

    [Fact]
    public void ClassifyNormal_OfANonFiniteNormal_Throws()
    {
        KinematicBody2D body = new(new BoxCollider2D(new Vector2(8f, 8f)));

        Assert.Throws<ArgumentOutOfRangeException>("normal", () => body.ClassifyNormal(new Vector2(float.NaN, -1f)));
    }
}
