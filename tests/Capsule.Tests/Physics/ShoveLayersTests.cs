using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

public sealed class ShoveLayersTests
{
    private const string Hero = "hero";
    private const string Ghost = "ghost";
    private const string Crowd = "crowd";
    private const string Lift = "lift";

    // A shove searches only these layers. A crowd of bodies standing round a pusher that moves none of
    // them is never gathered.
    [Fact]
    public void TheLayersALayerMoves_AreThoseOfTheBodiesItMoves_ThroughEveryChange()
    {
        Scene scene = new Scene().Started();
        SceneFixtures.Body moved = new(Vector2.Zero) { Collider = { Layer = Hero }, Mover = { MovedBy = new(Crowd) } };
        SceneFixtures.Body bystander = new(new Vector2(40f, 0f)) { Collider = { Layer = Crowd } };
        scene.Add(moved);
        scene.Add(bystander);

        Assert.Equal(Bit(scene, Hero), MovedBy(scene, Crowd));
        Assert.Equal(0UL, MovedBy(scene, Hero));

        moved.Collider.Layer = Ghost;
        Assert.Equal(Bit(scene, Ghost), MovedBy(scene, Crowd));

        moved.Mover.MovedBy = new(Lift);
        Assert.Equal(0UL, MovedBy(scene, Crowd));
        Assert.Equal(Bit(scene, Ghost), MovedBy(scene, Lift));

        scene.Remove(moved);
        Assert.Equal(0UL, MovedBy(scene, Lift));
    }

    // A handler a shove raises spawns a body into a slot freed below the bodies already judged. The
    // shove gathers again and moves the newcomer, and judges no body twice.
    [Fact]
    public void ABodySpawnedMidShoveIntoAFreedLowerSlot_IsShovedToo()
    {
        Scene scene = SceneFixtures.Terrain("#....", "#....", "#....").Started();
        Rider freed = new(new Vector2(200f, 24f), CollisionFixtures.Platform);
        Slab pusher = new(new Vector2(40f, 20f), CollisionFixtures.Platform, new Vector2(8f, 16f));
        Rider pinned = new(new Vector2(16f, 24f), CollisionFixtures.Platform) { Collider = { Layer = CollisionFixtures.Crate } };
        scene.Add(freed);
        scene.Add(pusher);
        scene.Add(pinned);
        int freedSlot = freed.Collider.Handle.Index;
        Assert.True(freedSlot < pinned.Collider.Handle.Index);
        scene.Remove(freed);

        Rider? spawned = null;
        int crushes = 0;
        pinned.Mover.Crushed += _ =>
        {
            crushes++;
            spawned = new Rider(new Vector2(30f, 24f), CollisionFixtures.Platform);
            scene.Add(spawned);
        };

        pusher.Position = new Vector2(22f, 20f);

        Assert.Equal(1, crushes);
        Assert.Equal(freedSlot, spawned!.Collider.Handle.Index);
        Assert.True(spawned.Position.X < 30f, $"the spawned body stayed at {spawned.Position.X}");
    }

    private static ulong MovedBy(Scene scene, string layer) => scene.Physics.LayersMovedBy(scene.Collision.Layer(layer).Index);

    private static ulong Bit(Scene scene, string layer) => CollisionFilter.Of(scene.Collision.Layer(layer)).Bits;
}
