using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

// What a push raises on the body it meets, and what the handler may do to the push.
public sealed class CrushTests
{
    private const string Platform = "platform";
    private const string Crate = CollisionFixtures.Crate;

    // A belt carries the press into a body pinned at a wall, whose crush disables the press mid-carry.
    [Fact]
    public void ACrushHandler_ThatDisablesABodyItsBeltIsCarrying_EndsTheRide()
    {
        Scene scene = SceneFixtures.Terrain("#....", "#....", "#....");
        Slab belt = new(new Vector2(20f, 32f), Crate) { Collider = { SurfaceVelocity = new Vector2(-60f, 0f) } };
        Rider press = new(new Vector2(26f, 24f), Crate) { Collider = { Layer = Platform } };
        Rider pinned = new(new Vector2(16f, 24f), Platform);
        pinned.Mover.Crushed += _ => press.Collider.Enabled = false;
        scene.Add(belt);
        scene.Add(press);
        scene.Add(pinned);
        using SceneSimulation simulation = new(scene);
        CollisionFixtures.Land(press.Mover, 1f);

        CollisionFixtures.Advance(simulation, 0, 6);

        Assert.False(press.Collider.Enabled);
        Assert.InRange(press.Position.X, 22f, 24f);
    }

    // The first push drops the press's body, and may take its collider on to a holder far off in this scene or another.
    // The shove goes on only while the collider is where it began.
    [Theory]
    [InlineData(null, true, 2)]
    [InlineData("this scene", true, 1)]
    [InlineData("another scene", true, 1)]
    [InlineData(null, false, 2)]
    [InlineData("this scene", false, 1)]
    [InlineData("another scene", false, 1)]
    public void APushHandler_ThatTakesThePusherApart_EndsItsMoveCleanly(string? holderIn, bool crushes, int expected)
    {
        Scene scene = SceneFixtures.Terrain("........", "........", crushes ? "########" : "........").Started();
        SceneFixtures.Drifter holder = new(new Vector2(400f, 0f));
        (holderIn == "this scene" ? scene : new Scene().Started()).Add(holder);
        Rider press = new(new Vector2(16f, 4f), new Vector2(40f, 8f)) { Collider = { Layer = Platform }, Mover = { BlockedBy = CollisionMask.None } };
        scene.Add(press);
        int pushes = 0;
        foreach (float x in (float[])[20f, 40f])
        {
            Rider pushed = new(new Vector2(x, 24f), Platform);
            pushed.Mover.BlockedBy = new(CollisionFixtures.Solid);
            CollisionFixtures.OnPush(pushed.Mover, crushes, _ =>
            {
                if (++pushes > 1)
                {
                    return;
                }

                press.Remove(press.Mover);
                if (holderIn is not null)
                {
                    press.Remove(press.Collider);
                    holder.Add(press.Collider);
                }
            });
            scene.Add(pushed);
        }

        press.Mover.Move(new Vector2(0f, 24f));

        Assert.Equal(expected, pushes);
    }

    // The pusher's second box reaches further than its first. It shoves the body again unless the first shove's
    // handler took the body out of its path.
    [Theory]
    [InlineData("nothing", 2)]
    [InlineData("steps aside", 1)]
    [InlineData("leaves the world", 1)]
    public void AShoveHandler_ThatClearsThePath_IsNotRaisedForThePushersOtherCollider(string handler, int expected)
    {
        Scene scene = new Scene().Started();
        Slab pusher = new(Vector2.Zero, Platform);
        pusher.Add(new BoxCollider2D(new Vector2(32f, 12f)) { Layer = Platform });
        Rider body = new(new Vector2(12f, 14f), Platform);
        int shoves = 0;
        body.Mover.Shoved += _ =>
        {
            shoves++;
            if (handler == "steps aside")
            {
                body.Mover.Move(new Vector2(40f, 0f));
            }
            else if (handler == "leaves the world")
            {
                body.Collider.Enabled = false;
            }
        };
        scene.Add(pusher);
        scene.Add(body);

        pusher.Position += new Vector2(0f, 10f);

        Assert.Equal(expected, shoves);
    }

    // The press shoves a crate that shoves a second one, whose handler takes the press out of the world before the first
    // crate hears of its own shove.
    [Fact]
    public void AShoveHandler_ThatDisablesThePusherOfThePusher_LeavesTheFirstShoveReported()
    {
        Scene scene = new Scene().Started();
        Slab press = new(Vector2.Zero, Platform);
        Rider first = new(new Vector2(12f, 10f), Platform) { Collider = { Layer = Crate } };
        Rider second = new(new Vector2(12f, 20f), Crate);
        List<ColliderContact2D> shoves = [];
        first.Mover.Shoved += shoves.Add;
        second.Mover.Shoved += _ => press.Collider.Enabled = false;
        scene.Add(press);
        scene.Add(first);
        scene.Add(second);

        press.Position += new Vector2(0f, 10f);

        Assert.False(press.Collider.Enabled);
        ColliderContact2D shoved = Assert.Single(shoves);
        Assert.Same(press.Collider, shoved.OtherCollider);
        Assert.Equal(Platform, shoved.LayerName);
    }

    // The platform carries its rider up whole, then into a ceiling whose underside is at 16.
    [Fact]
    public void ACarry_RaisesNoShove_AndOneCutShortCrushes()
    {
        Scene scene = SceneFixtures.Terrain("####", "....", "....").Started();
        Slab platform = new(new Vector2(0f, 30f), Platform);
        Rider rider = new(new Vector2(12f, 18f), Platform);
        int shoves = 0;
        List<ColliderContact2D> crushes = [];
        rider.Mover.Shoved += _ => shoves++;
        rider.Mover.Crushed += crushes.Add;
        scene.Add(platform);
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover);

        platform.Position += new Vector2(0f, -4f);
        Assert.Empty(crushes);

        platform.Position = new Vector2(0f, 22f);
        Assert.Equal(2f, Assert.Single(crushes).Depth, CollisionFixtures.Tolerance);
        Assert.Equal(0, shoves);
    }

    // The first pushes close the gap a move leaves before a wall. The next falls short by less than the slop.
    [Fact]
    public void APushWithinTheSlop_AtABodyItCannotMove_RaisesNothing()
    {
        Scene scene = SceneFixtures.Terrain("#....", "#....", "#....").Started();
        Rider body = new(new Vector2(20f, 24f), Platform);
        int pushes = 0;
        scene.Add(body);
        body.Mover.Move(new Vector2(-20f, 0f));
        Slab pusher = new(new Vector2(body.Position.X + Rider.Edge, 20f), Platform, new Vector2(8f, 16f));
        scene.Add(pusher);
        Vector2 creep = new(CollisionTolerance.LinearSlop * -0.8f, 0f);
        pusher.Position += creep;
        pusher.Position += creep;
        body.Mover.Shoved += _ => pushes++;
        body.Mover.Crushed += _ => pushes++;
        float pinned = body.Position.X;

        pusher.Position += creep;

        Assert.Equal(pinned, body.Position.X);
        Assert.Equal(0, pushes);
    }

    // A collider moved off its body's entity still names that body. A pusher driving into the collider
    // on its new entity has no body to shove and crushes nothing.
    [Fact]
    public void AColliderMovedToAnotherEntity_NoLongerCrushesItsFormerBody()
    {
        Scene scene = new();
        Slab pusher = new(new Vector2(60f, 20f), Platform, new Vector2(8f, 16f));
        Rider former = new(new Vector2(200f, 24f), Platform);
        SceneFixtures.Drifter holder = new(new Vector2(50f, 24f));
        List<ColliderContact2D> crushes = [];
        former.Mover.Crushed += crushes.Add;
        scene.Add(pusher);
        scene.Add(former);
        scene.Add(holder);

        former.Remove(former.Collider);
        holder.Add(former.Collider);
        pusher.Position += new Vector2(-20f, 0f);

        Assert.Empty(crushes);
    }
}
