using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

public sealed class RidingTests
{
    private const string Platform = "platform";
    private const string Crate = CollisionFixtures.Crate;

    // The platform's own position write carries its rider. The rider sits flush on it whether
    // the platform moved before the rider's step or after it.
    [Theory]
    [InlineData(true, 0f, -1.5f)]
    [InlineData(true, 0f, 1.5f)]
    [InlineData(true, 1.5f, 0f)]
    [InlineData(false, 0f, -1.5f)]
    [InlineData(false, 0f, 1.5f)]
    [InlineData(false, 1.5f, 0f)]
    public void ARider_EndsEveryStepFlushOnItsPlatform_InEitherStepOrder(bool platformFirst, float x, float y)
    {
        Scene scene = new Scene().Started();
        Slab platform = new(new Vector2(0f, 40f), Platform);
        Rider rider = new(new Vector2(12f, 20f), Platform);
        scene.Add(platform);
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover);

        Vector2 motion = new(x, y);
        for (int step = 0; step < 20; step++)
        {
            if (platformFirst)
            {
                platform.Position += motion;
                rider.Mover.Move(Gravity);
            }
            else
            {
                rider.Mover.Move(Gravity);
                platform.Position += motion;
            }

            Assert.True(rider.Mover.IsOnFloor);
            AssertOnTop(rider, platform);
            Assert.Equal(12f + (motion.X * (step + 1)), rider.Position.X, CollisionFixtures.Tolerance);
        }
    }

    [Fact]
    public void RidersStackedOnARider_AreCarriedExactly()
    {
        Scene scene = new Scene().Started();
        Rider upper = new(new Vector2(12f, 0f), Platform, Crate);
        Rider lower = new(new Vector2(10f, 20f), Platform) { Collider = { Layer = Crate } };
        Slab platform = new(new Vector2(0f, 40f), Platform);
        scene.Add(upper);
        scene.Add(lower);
        scene.Add(platform);
        CollisionFixtures.Land(lower.Mover);
        CollisionFixtures.Land(upper.Mover);

        for (int step = 0; step < 20; step++)
        {
            upper.Mover.Move(Gravity);
            lower.Mover.Move(Gravity);
            platform.Position += new Vector2(0.5f, -1f);

            AssertOnTop(lower, platform);
            AssertOnTop(upper, lower);
        }

        Assert.Equal(22f, upper.Position.X, CollisionFixtures.Tolerance);
    }

    // The bystander names no layer and stays put while the platform moves under and into it. The
    // other two name the layer in MovedBy alone, which also makes it block them: one lands on the
    // platform and rides it, and the one it rises into is shoved.
    [Fact]
    public void ABodyNotMovedByAPlatformsLayer_IsNeitherCarriedNorShoved_AndMovedByAloneBlocksCarriesAndShoves()
    {
        Scene scene = new Scene().Started();
        Slab platform = new(new Vector2(0f, 40f), Platform);
        Rider bystander = new(new Vector2(12f, 20f));
        Rider rider = new(new Vector2(2f, 20f), Platform);
        Rider shoved = new(new Vector2(24f, 34f), Platform);
        rider.Mover.BlockedBy = new(CollisionFixtures.Solid);
        shoved.Mover.BlockedBy = new(CollisionFixtures.Solid);
        scene.Add(platform);
        scene.Add(bystander);
        scene.Add(rider);
        scene.Add(shoved);
        CollisionFixtures.Land(bystander.Mover);
        CollisionFixtures.Land(rider.Mover);
        Vector2 landed = bystander.Position;

        platform.Position += new Vector2(3f, 0f);
        platform.Position += new Vector2(0f, -4f);

        Assert.Equal(landed, bystander.Position);
        Assert.Equal(5f, rider.Position.X, CollisionFixtures.Tolerance);
        AssertOnTop(rider, platform);
        Assert.Equal(new Vector2(24f, 30f), shoved.Position);
    }

    // Dropping the layer in play ends the ride at once, and naming it again rides from the next Move.
    [Fact]
    public void ChangingMovedByInPlay_EndsTheRideAtOnce_AndTheNextMoveRidesAgain()
    {
        Scene scene = new Scene().Started();
        Slab platform = new(new Vector2(0f, 40f), Platform);
        Rider rider = new(new Vector2(12f, 20f), Platform);
        scene.Add(platform);
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover);

        rider.Mover.MovedBy = new();
        platform.Position += new Vector2(2f, 0f);
        Assert.Equal(12f, rider.Position.X);

        rider.Mover.MovedBy = new(Platform);
        rider.Mover.Move(Gravity);
        platform.Position += new Vector2(2f, 0f);
        Assert.Equal(14f, rider.Position.X, CollisionFixtures.Tolerance);
    }

    // The platform passes into the wall, since nothing stops a collider moved by a position write,
    // and the rider it carries is scraped off against the wall's face.
    [Fact]
    public void AWall_StopsACarry()
    {
        Scene scene = SceneFixtures.Terrain("....#", "....#", "....#").Started();
        Slab platform = new(new Vector2(8f, 40f), Platform);
        Rider rider = new(new Vector2(30f, 20f), Platform);
        scene.Add(platform);
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover);

        for (int step = 0; step < 10; step++)
        {
            platform.Position += new Vector2(4f, 0f);
        }

        Assert.Equal(48f, platform.Position.X);
        Assert.Equal(56f, rider.Position.X, CollisionFixtures.Tolerance);
    }

    [Fact]
    public void AShove_ClearsABodyFromThePushersPath_AndABodyPinnedAgainstAWallIsCrushed()
    {
        Scene scene = SceneFixtures.Terrain("#....", "#....", "#....").Started();
        Slab pusher = new(new Vector2(60f, 20f), Platform, new Vector2(8f, 16f));
        Rider body = new(new Vector2(50f, 24f), Platform);
        List<ColliderContact2D> crushes = [];
        List<ColliderContact2D> shoves = [];
        body.Mover.Crushed += crushes.Add;
        body.Mover.Shoved += shoves.Add;
        scene.Add(pusher);
        scene.Add(body);

        // Twenty units at a body two units away, ending wholly past where the body stood. The body is
        // met all the same and shoved the eighteen left, flush ahead of the pusher.
        pusher.Position += new Vector2(-20f, 0f);

        Assert.Equal(32f, body.Position.X, CollisionFixtures.Tolerance);
        Assert.Empty(crushes);
        ColliderContact2D shoved = Assert.Single(shoves);
        Assert.Same(pusher.Collider, shoved.OtherCollider);
        Assert.Equal(new Vector2(-1f, 0f), shoved.Normal);
        Assert.Equal(0f, shoved.Depth);

        // Flush against the wall at 16, the body has nowhere to go, and the pusher ends 2 units into it.
        body.Mover.Move(new Vector2(-20f, 0f));
        float flush = body.Position.X;
        pusher.Position = new Vector2(flush + 8f - 2f, 20f);

        ColliderContact2D crushed = Assert.Single(crushes);
        Assert.Same(pusher.Collider, crushed.OtherCollider);
        Assert.Equal(new Vector2(-1f, 0f), crushed.Normal);
        Assert.Equal(2f, crushed.Depth, CollisionFixtures.Tolerance);
        Assert.Equal(flush, body.Position.X, CollisionFixtures.Tolerance);
        Assert.True(body.Position.X >= 16f);

        // Back out, then one write that carries the pusher from 40 wholly past the pinned body to 4. It
        // met the body's face at flush + 8 and fell short of everything after that.
        pusher.Position = new Vector2(40f, 20f);
        pusher.Position = new Vector2(4f, 20f);

        Assert.Equal(2, crushes.Count);
        Assert.Same(pusher.Collider, crushes[1].OtherCollider);
        Assert.Equal(new Vector2(-1f, 0f), crushes[1].Normal);
        Assert.Equal(flush + 8f - 4f, crushes[1].Depth, CollisionFixtures.Tolerance);
        Assert.Equal(flush, body.Position.X, CollisionFixtures.Tolerance);
        Assert.Single(shoves);
    }

    // A pusher driving into two crates in a row shoves them in handle order. The nearer crate went in
    // first. It moves first and stops against the farther one, and the order the broadphase
    // happens to hold them in changes nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShove_PushesBodiesInHandleOrder_WhateverShapeTheBroadphaseIsIn(bool reshuffled)
    {
        Scene scene = new Scene().Started();
        Slab pusher = new(new Vector2(60f, 20f), Platform, new Vector2(8f, 16f));
        Rider near = new(new Vector2(reshuffled ? 1000f : 50f, 24f), Platform) { Collider = { Layer = Crate } };
        Rider far = new(new Vector2(40f, 24f), Platform) { Collider = { Layer = Crate } };
        scene.Add(pusher);
        scene.Add(near);
        scene.Add(far);

        // Arriving from afar reinserts the near crate, which rearranges the broadphase around it.
        near.Position = new Vector2(50f, 24f);

        pusher.Position += new Vector2(-20f, 0f);

        Assert.Equal(48f, near.Position.X, CollisionFixtures.Tolerance);
        Assert.Equal(32f, far.Position.X, CollisionFixtures.Tolerance);
    }

    // A pusher searches only the layers bodies are on. A body whose collider moves to the crate layer,
    // in place or while it is out of the scene, is found there after the only other crate body leaves.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShove_FindsABodyOnItsCollidersCurrentLayer(bool detached)
    {
        Scene scene = new Scene().Started();
        Slab pusher = new(new Vector2(60f, 20f), Platform, new Vector2(8f, 16f));
        Rider body = new(new Vector2(50f, 24f), Platform);
        Rider leaving = new(new Vector2(200f, 24f), Platform) { Collider = { Layer = Crate } };
        scene.Add(pusher);
        scene.Add(body);
        scene.Add(leaving);

        if (detached)
        {
            body.Remove(body.Collider);
            body.Collider.Layer = Crate;
            body.Add(body.Collider);
        }
        else
        {
            body.Collider.Layer = Crate;
        }

        leaving.Remove(leaving.Mover);
        pusher.Position += new Vector2(-20f, 0f);

        Assert.Equal(32f, body.Position.X, CollisionFixtures.Tolerance);
    }

    // The crush of the first body spawns one in the pusher's path and stops the pusher's layer moving another
    // that the shove has yet to reach.
    [Fact]
    public void AShove_MovesTheBodiesThereAsItBegan_AndPassesOneNoLongerMovedWhenReached()
    {
        Scene scene = SceneFixtures.Terrain("#....", "#....", "#....").Started();
        Slab pusher = new(new Vector2(40f, 20f), Platform, new Vector2(8f, 16f));
        Rider pinned = new(new Vector2(16f, 24f), Platform);
        Rider released = new(new Vector2(30f, 28f), Platform);
        Rider spawned = new(new Vector2(30f, 20f), Platform);
        pinned.Mover.Crushed += _ =>
        {
            released.Mover.MovedBy = new();
            scene.Add(spawned);
        };
        scene.Add(pusher);
        scene.Add(pinned);
        scene.Add(released);

        pusher.Position = new Vector2(22f, 20f);

        Assert.Equal(30f, released.Position.X);
        Assert.Equal(30f, spawned.Position.X);
    }

    // The press comes down on a crate, crushing or shoving a body on the way. The handler takes the crate or the press
    // out of the world, or tests a move of the press, and the press's own move still ends as it swept.
    [Theory]
    [InlineData("crate", true)]
    [InlineData("press", true)]
    [InlineData("test", true)]
    [InlineData("crate", false)]
    [InlineData("press", false)]
    [InlineData("test", false)]
    public void APushHandler_ThatDisablesAColliderOrTestsAMove_LeavesThePushersMoveWhole(string handler, bool crushes)
    {
        Scene scene = SceneFixtures.Terrain("........", "........", crushes ? "########" : "........").Started();
        Slab crate = new(new Vector2(40f, 28f), Crate, new Vector2(18f, 8f));
        Rider press = new(new Vector2(16f, 4f), new Vector2(40f, 8f), Crate) { Collider = { Layer = Platform } };
        press.Mover.BlockedBy = new(CollisionFixtures.Solid);
        Rider pushed = new(new Vector2(20f, 24f), Platform);
        pushed.Mover.BlockedBy = new(CollisionFixtures.Solid);
        int pushes = 0;
        CollisionFixtures.OnPush(pushed.Mover, crushes, _ =>
        {
            pushes++;
            switch (handler)
            {
                case "crate":
                    crate.Collider.Enabled = false;
                    break;
                case "press":
                    press.Collider.Enabled = false;
                    break;
                default:
                    Assert.False(press.Mover.TestMove(new Vector2(40f, 0f), out _));
                    Assert.Equal(crushes, press.Mover.TestMove(new Vector2(0f, 40f), new Vector2(60f, 0f), out _));
                    break;
            }
        });
        scene.Add(crate);
        scene.Add(press);
        scene.Add(pushed);

        press.Mover.Move(new Vector2(0f, 40f));

        Assert.Equal(1, pushes);
        Assert.Equal(20f, press.Position.Y, CollisionFixtures.Tolerance);
        Assert.True(press.Mover.IsOnFloor);
        Assert.Same(crate, Assert.Single(press.Mover.MoveContacts.ToArray()).OtherEntity);

        // Only a press still riding the crate goes with it.
        float landed = press.Position.X;
        crate.Position += new Vector2(2f, 0f);
        Assert.Equal(handler == "test" ? landed + 2f : landed, press.Position.X, CollisionFixtures.Tolerance);
    }

    [Fact]
    public void ATeleportingPlatform_LeavesItsRiderBehind_AndShovesNothingOnTheWay()
    {
        Scene scene = new Scene().Started();
        Slab platform = new(new Vector2(0f, 40f), Platform);
        Rider rider = new(new Vector2(12f, 20f), Platform);
        Rider between = new(new Vector2(12f, 100f), Platform);
        scene.Add(platform);
        scene.Add(rider);
        scene.Add(between);
        CollisionFixtures.Land(rider.Mover);
        Vector2 stood = rider.Position;

        platform.Teleport(new Vector2(0f, 200f));
        platform.Position += new Vector2(5f, 0f);

        Assert.Equal(stood, rider.Position);
        Assert.Equal(new Vector2(12f, 100f), between.Position);
    }

    // The press carries its rider down and crushes a body, whose handler teleports the press mid-move.
    [Fact]
    public void ACrushHandler_ThatTeleportsThePusher_EndsItsRiders()
    {
        Scene scene = SceneFixtures.Terrain("........", "........", "########").Started();
        Slab press = new(new Vector2(16f, 4f), Platform);
        Rider rider = new(new Vector2(36f, -10f), Platform);
        Rider pinned = new(new Vector2(20f, 24f), Platform);
        pinned.Mover.Crushed += _ => press.Teleport(new Vector2(200f, 0f));
        scene.Add(press);
        scene.Add(rider);
        scene.Add(pinned);
        CollisionFixtures.Land(rider.Mover);

        press.Position += new Vector2(0f, 16f);
        Vector2 left = rider.Position;
        press.Position += new Vector2(0f, -4f);

        Assert.Equal(200f, press.Position.X);
        Assert.Equal(left, rider.Position);
    }

    private static readonly Vector2 Gravity = new(0f, 1f);

    private static void AssertOnTop(Entity upper, Entity lower)
    {
        float gap = lower.Position.Y - (upper.Position.Y + Rider.Edge);
        Assert.Equal(0f, gap, CollisionFixtures.Tolerance);
    }
}
