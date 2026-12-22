using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

// What a push does to a body that cannot give way, and what its Crushed handler may do to the push.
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

    // The first crush drops the press's body, and may take its collider on to a holder far off in this scene or another.
    // The shove goes on only while the collider is where it began.
    [Theory]
    [InlineData(null, 2)]
    [InlineData("this scene", 1)]
    [InlineData("another scene", 1)]
    public void ACrushHandler_ThatTakesThePusherApart_EndsItsMoveCleanly(string? holderIn, int expected)
    {
        Scene scene = SceneFixtures.Terrain("........", "........", "########").Started();
        SceneFixtures.Drifter holder = new(new Vector2(400f, 0f));
        (holderIn == "this scene" ? scene : new Scene().Started()).Add(holder);
        Rider press = new(new Vector2(16f, 4f), new Vector2(40f, 8f)) { Collider = { Layer = Platform }, Mover = { BlockedBy = CollisionMask.None } };
        scene.Add(press);
        int crushes = 0;
        foreach (float x in (float[])[20f, 40f])
        {
            Rider pinned = new(new Vector2(x, 24f), Platform);
            pinned.Mover.BlockedBy = new(CollisionFixtures.Solid);
            pinned.Mover.Crushed += _ =>
            {
                if (++crushes > 1)
                {
                    return;
                }

                press.Remove(press.Mover);
                if (holderIn is not null)
                {
                    press.Remove(press.Collider);
                    holder.Add(press.Collider);
                }
            };
            scene.Add(pinned);
        }

        press.Mover.Move(new Vector2(0f, 24f));

        Assert.Equal(expected, crushes);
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
