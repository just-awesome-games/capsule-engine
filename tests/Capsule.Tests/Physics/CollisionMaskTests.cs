using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

using Body = Capsule.Tests.Scenes.SceneFixtures.Body;

namespace Capsule.Tests.Physics;

public sealed class CollisionMaskTests
{
    // Two worlds that interned the same names in opposite orders hold them at swapped indices. A
    // filter resolved in one and reused in the other would hit the wrong wall.
    [Fact]
    public void AMaskBuiltBeforeAnyWorld_HitsItsOwnLayersInWorldsThatIndexThemDifferently()
    {
        CollisionMask climbable = new(CollisionFixtures.Climb);
        CollisionWorld2D first = TwoWalls(CollisionFixtures.Climb, CollisionFixtures.Solid);
        CollisionWorld2D second = TwoWalls(CollisionFixtures.Solid, CollisionFixtures.Climb);
        Assert.NotEqual(first.Layer(CollisionFixtures.Climb).Index, second.Layer(CollisionFixtures.Climb).Index);

        foreach (CollisionWorld2D world in (CollisionWorld2D[])[first, second, first, second])
        {
            Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, climbable, out RayHit2D hit));
            Assert.Equal(world.Layer(CollisionFixtures.Climb), hit.Target.Layer);
            Assert.Equal(40f, hit.Distance, 3);
        }
    }

    // A mask interns its names as a collider's Detects does. A layer named before any collider is on it is
    // still hit once one is. A world with no room left refuses the name the way Layer does.
    [Fact]
    public void AMaskNamingAnUndeclaredLayer_InternsItOrThrowsWhenTheWorldIsFull()
    {
        CollisionMask climbable = new(CollisionFixtures.Climb);
        CollisionWorld2D world = new();
        Assert.False(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, climbable, out _));

        world.Add(Shape2D.Box(new Vector2(40f, -8f), new Vector2(8f, 16f)), Vector2.Zero, world.Layer(CollisionFixtures.Climb));
        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, climbable, out _));

        CollisionWorld2D full = new();
        CollisionFixtures.Saturate(full);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => full.Raycast(Vector2.Zero, Vector2.UnitX, 200f, climbable, out _));
        Assert.Contains($"its {CollisionWorld2D.MaxLayers} layers", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new CollisionMask(CollisionFixtures.Climb, " "));
    }

    // The game's wall probe: a collider sweeping against a mask passes the solid body in front and
    // stops at the climbable one, though its own filter detects nothing.
    [Fact]
    public void AColliderCastByMask_StopsAtTheMaskedLayerAndPassesTheRest()
    {
        CollisionMask climbable = new(CollisionFixtures.Climb);
        Scene scene = new Scene().Started();
        Body player = new(Vector2.Zero);
        Body crate = new(new Vector2(12f, 0f));
        Body wall = new(new Vector2(30f, 0f));
        crate.Collider.Layer = CollisionFixtures.Solid;
        wall.Collider.Layer = CollisionFixtures.Climb;
        scene.Add(player);
        scene.Add(crate);
        scene.Add(wall);

        Assert.True(player.Collider.Cast(new Vector2(40f, 0f), climbable, out ShapeCastHit2D hit));

        Assert.Equal(wall.Collider.Handle, hit.Target.Collider);
        Assert.Equal(22f / 40f, hit.Fraction, 3);
    }

    // A refused query throws for its argument and leaves the world's layers alone, even
    // in a world with no room left for the mask's name.
    [Fact]
    public void AnInvalidQueryByMask_ThrowsItsArgumentErrorAndInternsNothing()
    {
        CollisionMask climbable = new(CollisionFixtures.Climb);
        CollisionWorld2D full = new();
        CollisionFixtures.Saturate(full);

        Contact2D[] contacts = new Contact2D[4];
        Assert.ThrowsAny<ArgumentException>(() => full.Raycast(Vector2.Zero, Vector2.Zero, 10f, climbable, out _));
        Assert.ThrowsAny<ArgumentException>(() => full.ShapeCast(default, Vector2.Zero, Vector2.UnitX, climbable, out _));
        Assert.ThrowsAny<ArgumentException>(() => full.OverlapColliderAll(default, climbable, contacts));
        Assert.ThrowsAny<ArgumentException>(() => full.Move(Shape2D.Circle(Vector2.Zero, 4f), Vector2.Zero, new Vector2(float.NaN, 0f), climbable, contacts));

        Scene scene = new Scene().Started();
        Body player = new(Vector2.Zero);
        scene.Add(player);
        int layers = scene.Collision.LayerCount;
        Assert.Throws<ArgumentOutOfRangeException>(() => player.Collider.Raycast(Vector2.UnitX, 0f, climbable, out _));

        Assert.Equal(CollisionWorld2D.MaxLayers, full.LayerCount);
        Assert.Equal(layers, scene.Collision.LayerCount);
    }

    // A mask built per entity for Detects, BlockedBy and MovedBy takes no query slot. A query mask
    // built after heavy entity churn still fits a small table in a new world. A query by a mask with no names
    // takes no slot either.
    [Fact]
    public void MasksOnlyEntitiesUse_TakeNoSlotInAWorldsQueryTable()
    {
        const int Churn = 1000;
        CollisionWorld2D before = new();
        before.Raycast(Vector2.Zero, Vector2.UnitX, 1f, new CollisionMask(CollisionFixtures.Solid), out _);

        Scene scene = new();
        for (int index = 0; index < Churn; index++)
        {
            Body body = new(Vector2.Zero);
            body.Collider.Detects = new(CollisionFixtures.Climb);
            body.Mover.BlockedBy = new(CollisionFixtures.Solid);
            body.Mover.MovedBy = new(CollisionFixtures.Climb);
            scene.Add(body);
            scene.Remove(body);
            before.Raycast(Vector2.Zero, Vector2.UnitX, 1f, new CollisionMask(), out _);
        }

        CollisionWorld2D after = new();
        after.Raycast(Vector2.Zero, Vector2.UnitX, 1f, new CollisionMask(CollisionFixtures.Solid), out _);

        // Other tests may number query masks meanwhile, but nowhere near the churn.
        Assert.InRange(after.MaskTableLength - before.MaskTableLength, 1, Churn / 10);
    }

    // A mask queried in an earlier world has a slot ready in every later one.
    [Fact]
    public void AWorldBuiltAfterAMasksFirstQuery_ResolvesItWithoutGrowingItsTable()
    {
        CollisionMask mask = new(CollisionFixtures.Solid);
        new CollisionWorld2D().Raycast(Vector2.Zero, Vector2.UnitX, 1f, mask, out _);
        CollisionWorld2D later = new();
        int length = later.MaskTableLength;

        later.Raycast(Vector2.Zero, Vector2.UnitX, 1f, mask, out _);

        Assert.Equal(length, later.MaskTableLength);
    }

    // A component re-applies its layer each time its entity joins a scene. Composing what a mask
    // already says hands back the same instance, which allocates nothing after the first time.
    [Fact]
    public void ComposingAMaskWithNoChange_ReturnsTheSameInstance()
    {
        CollisionMask unset = new Body(Vector2.Zero).Collider.Detects;
        Assert.False(unset.Contains(CollisionFixtures.Solid));
        Assert.Same(unset, unset.Without(CollisionFixtures.Solid));

        CollisionMask solid = unset.With(CollisionFixtures.Solid, CollisionFixtures.Solid);
        Assert.True(solid.Contains(CollisionFixtures.Solid));
        Assert.Same(solid, solid.With(CollisionFixtures.Solid));
        Assert.Same(solid, solid.Without(CollisionFixtures.Climb));

        CollisionMask both = solid.With(CollisionFixtures.Climb);
        Assert.NotSame(solid, both);
        Assert.False(solid.Contains(CollisionFixtures.Climb));
        Assert.True(both.Without(CollisionFixtures.Solid).Contains(CollisionFixtures.Climb));
        Assert.False(both.Without(CollisionFixtures.Solid).Contains(CollisionFixtures.Solid));
        Assert.Throws<ArgumentException>(() => solid.With(" "));
    }

    // A component adds a layer to a collider its owner configured. The collider then reports
    // contacts on the owner's layer and the added one, and a layer removed again stops reporting.
    [Fact]
    public void AColliderDetectingAComposedMask_ReportsContactsOnEveryLayerInIt()
    {
        Scene scene = new();
        Body sensor = new(Vector2.Zero);
        sensor.Collider.Detects = new(CollisionFixtures.Solid);
        sensor.Collider.ReportsContacts = true;
        Body crate = new(new Vector2(4f, 0f));
        Body wall = new(new Vector2(0f, 4f));
        crate.Collider.Layer = CollisionFixtures.Solid;
        wall.Collider.Layer = CollisionFixtures.Climb;
        scene.Add(sensor);
        scene.Add(crate);
        scene.Add(wall);
        sensor.Collider.Detects = sensor.Collider.Detects.With(CollisionFixtures.Climb);

        using SimulationHost run = new(scene);
        run.Step();
        ColliderContact2D[] touching = sensor.Collider.Touching.ToArray();
        Assert.Equal(2, touching.Length);
        Assert.Contains(touching, contact => contact.OtherCollider == crate.Collider);
        Assert.Contains(touching, contact => contact.OtherCollider == wall.Collider);

        sensor.Collider.Detects = sensor.Collider.Detects.Without(CollisionFixtures.Solid);
        run.Step();
        Assert.Equal(wall.Collider, Assert.Single(sensor.Collider.Touching.ToArray()).OtherCollider);
    }

    // A world declaring two layers in the given order, with a solid wall at x 10 and a climbable
    // wall behind it at x 40.
    private static CollisionWorld2D TwoWalls(string first, string second)
    {
        CollisionWorld2D world = new();
        world.Layer(first);
        world.Layer(second);
        world.Add(Shape2D.Box(new Vector2(10f, -8f), new Vector2(8f, 16f)), Vector2.Zero, world.Layer(CollisionFixtures.Solid));
        world.Add(Shape2D.Box(new Vector2(40f, -8f), new Vector2(8f, 16f)), Vector2.Zero, world.Layer(CollisionFixtures.Climb));

        return world;
    }
}
