using System.Globalization;
using System.Numerics;
using Capsule.Physics;

namespace Capsule.Tests.Physics;

public sealed class CollisionFilterTests
{
    [Fact]
    public void Layer_InternsTheSameNameOnceAndKeepsTheDefaultEntryFirst()
    {
        CollisionWorld2D world = new();

        CollisionLayer solid = world.Layer("solid");

        Assert.Equal(0, world.Layer(CollisionWorld2D.DefaultLayerName).Index);
        Assert.Equal(1, solid.Index);
        Assert.Equal(solid, world.Layer("solid"));
        Assert.Equal(2, world.LayerCount);
    }

    [Fact]
    public void Layer_FillsEveryIndexUpToTheWorldsCapAndRefusesOneMore()
    {
        CollisionWorld2D world = new();
        CollisionLayer last = default;
        for (int index = 1; index < CollisionWorld2D.MaxLayers; index++)
        {
            last = world.Layer(index.ToString(CultureInfo.InvariantCulture));
        }

        Assert.Equal(CollisionWorld2D.MaxLayers - 1, last.Index);
        Assert.True(CollisionFilter.Of(last).Admits(last));
        Assert.False(CollisionFilter.Of(last).Admits(world.Layer(CollisionWorld2D.DefaultLayerName)));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => world.Layer("one too many"));
        Assert.Contains($"its {CollisionWorld2D.MaxLayers} layers", error.Message, StringComparison.Ordinal);
    }

    // A query whose filter reaches no layer any registered collider stands on skips the tree walk
    // entirely. The set of occupied layers must track every way a collider joins, is relayered, or
    // leaves: a stale one is a collider the broadphase silently stops reporting.
    [Fact]
    public void AQuery_FindsAColliderOnWhicheverLayerItCurrentlyStandsOn()
    {
        CollisionWorld2D world = new();
        CollisionLayer wall = world.Layer("wall");
        CollisionLayer ghost = world.Layer("ghost");
        Shape2D box = Shape2D.Box(new Vector2(40f, -8f), new Vector2(8f, 16f));
        ColliderHandle handle = world.Add(box, Vector2.Zero, wall);

        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Of(wall), out _));
        Assert.False(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Of(ghost), out _));

        world.SetLayer(handle, ghost);

        Assert.False(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Of(wall), out _));
        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Of(ghost), out _));
        Assert.Equal(
            1,
            world.OverlapBoxAll(Aabb2D.FromCorner(new Vector2(40f, -8f), new Vector2(8f, 16f)), CollisionFilter.Of(ghost), new Contact2D[4]));

        world.Remove(handle);
        Assert.False(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Everything, out _));

        handle = world.Add(box, Vector2.Zero, wall);
        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 200f, CollisionFilter.Of(wall), out _));

        // A move is observed by the very next query, with no step in between.
        world.SetPosition(handle, new Vector2(60f, 0f));
        Assert.Equal(
            1,
            world.OverlapBoxAll(Aabb2D.FromCorner(new Vector2(100f, -8f), new Vector2(8f, 16f)), CollisionFilter.Of(wall), new Contact2D[4]));
    }
}
