using System.Numerics;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using static Capsule.Tests.Scenes.EntityHierarchyFixtures;

namespace Capsule.Tests.Scenes;

public sealed class EntityTransformTests
{
    // Transform2DTests hold the arithmetic. This is the wiring.
    [Fact]
    public void AChildsWorldTransform_IsTheParentsPlacingItsLocals()
    {
        Node parent = new(new Vector2(100f, 50f)) { Rotation = 0.5f, Scale = new Vector2(2f, 3f) };
        Entity child = new(parent, new Vector2(10f, -4f)) { Rotation = 0.25f, Scale = new Vector2(0.5f, 0.5f) };

        Assert.Equal(parent.WorldTransform.Compose(child.Transform), child.WorldTransform);
        Assert.Equal(child.WorldTransform.Position, child.WorldPosition);
        Assert.Equal(0.75f, child.WorldTransform.Rotation);
        Assert.Equal(new Vector2(1f, 1.5f), child.WorldTransform.Scale);
        Assert.Equal(new Vector2(10f, -4f), child.Position);

        Node mirror = new(new Vector2(30f, 40f)) { Rotation = 0.7f, Scale = new Vector2(-1f, 1f) };
        Entity mirrored = new(mirror, new Vector2(10f, 0f)) { Rotation = 0.25f };
        Assert.Equal(mirror.WorldTransform.Compose(mirrored.Transform), mirrored.WorldTransform);

        // A world position written is the local that lands there. None does under a zero axis.
        child.WorldPosition = new Vector2(130f, 20f);
        Assert.Equal(130f, child.WorldPosition.X, Tolerance);
        Assert.Equal(20f, child.WorldPosition.Y, Tolerance);
        Assert.NotEqual(new Vector2(130f, 20f), child.Position);

        Entity flat = new(new Node(Vector2.Zero) { Scale = new Vector2(0f, 1f) }, new Vector2(1f, 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => flat.WorldPosition = new Vector2(5f, 5f));
        Assert.Equal(new Vector2(1f, 1f), flat.Position);
    }

    [Fact]
    public void SettingTransform_WritesTheThreeLocalsAsOneAndRollsBackTogether()
    {
        Node parent = new(new Vector2(10f, 0f)) { Scale = new Vector2(2f, 2f) };
        Entity child = new(parent);

        child.Transform = new Transform2D(new Vector2(1f, 1f), 0.5f, new Vector2(3f, 1f));

        Assert.Equal(new Transform2D(new Vector2(12f, 2f), 0.5f, new Vector2(6f, 2f)), child.WorldTransform);

        Node held = new(Vector2.Zero);
        held.Add(new BoxCollider2D(new Vector2(4f, 4f)));
        new SceneFixtures.HookScene().Add(held);
        Assert.Throws<ArgumentOutOfRangeException>(() => held.Transform = new Transform2D(Vector2.Zero, float.NaN));
        Assert.Equal(Transform2D.Identity, held.Transform);
        Assert.Throws<InvalidOperationException>(() => held.Transform = new Transform2D(Vector2.Zero, 0.5f));
    }

    // A turn under a mirror runs the other way with the flip folded in. A turn written between steps is
    // both ends.
    [Fact]
    public void RenderersBeneath_DrawByTheComposedTransformAtBothEnds()
    {
        SceneFixtures.HookScene scene = new(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(1000f, 1000f)));
        TurningEntity pivot = new(new Vector2(100f, 100f), turnPerStep: 0.5f);
        Entity satellite = new(pivot, new Vector2(0f, -20f)) { Rotation = 0.1f };
        SpriteRenderer sprite = new(SceneFixtures.Frame(4, 4));
        satellite.Add(sprite);
        Node mirror = new(Vector2.Zero) { Scale = new Vector2(-1f, 1f) };
        Entity arm = new(mirror) { Rotation = 0.25f };
        arm.Add(new SpriteRenderer(SceneFixtures.Frame(4, 4)));
        scene.Add(pivot);
        scene.Add(mirror);

        using SimulationHost host = new(scene);
        host.Step();
        host.Step();

        SpriteIntent[] drawn = host.Simulation.View.Sprites.ToArray();
        Assert.Equal(Turned(new Vector2(100f, 100f), new Vector2(0f, -20f), 0.5f), drawn[0].PreviousPosition);
        Assert.Equal(Turned(new Vector2(100f, 100f), new Vector2(0f, -20f), 1f), drawn[0].Position);
        Assert.Equal(0.6f, drawn[0].PreviousRotation, Tolerance);
        Assert.Equal(1.1f, drawn[0].Rotation, Tolerance);
        Assert.Equal(drawn[0].Position, sprite.Bounds.Position + (sprite.Bounds.Size / 2f));
        Assert.Equal(-0.25f, drawn[1].Rotation);
        Assert.Equal(-0.25f, drawn[1].PreviousRotation);
        Assert.True(drawn[1].FlipX);

        pivot.Rotation = 2f;
        host.Simulation.RewriteView();

        SpriteIntent settled = host.Simulation.View.Sprites[0];
        Assert.Equal(settled.Position, settled.PreviousPosition);
        Assert.Equal(2.1f, settled.PreviousRotation, Tolerance);
    }

    // A turned frame that tiles reports the box of its whole run's bounding circle about the pivot. The run
    // reaches the whole texels its last copy keeps.
    [Theory]
    [InlineData(16, 39.75f, 40f)]
    [InlineData(3, 4.5f, 5f)]
    public void ATurnedTiledFrame_ReportsItsRunsBoundingCircle(int width, float tiling, float run)
    {
        Node holder = new(new Vector2(100, 100)) { Rotation = 0.5f };
        SpriteRenderer renderer = holder.Add(new SpriteRenderer(SceneFixtures.Frame(width, 8)) { Tiling = new Vector2(tiling, 0) });

        Rect bounds = renderer.Bounds;

        float radius = MathF.Sqrt((run * run) + (8f * 8f));
        Assert.Equal(new Vector2(100, 100), bounds.Position + (bounds.Size / 2f));
        Assert.Equal(2f * radius, bounds.Size.X, 1e-3f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AScrollFactorOrOffset_IsTheRootsAlone(bool byOffset)
    {
        Node root = new(Vector2.Zero);
        SceneFixtures.Scroll(root, byOffset);
        Entity child = new(root);

        Assert.Equal((root.ScrollFactor, root.ScrollOffset), (child.ScrollFactor, child.ScrollOffset));
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => SceneFixtures.Scroll(child, byOffset));
        Assert.Contains(byOffset ? "Set the scroll offset on the root" : "Set the scroll factor on the root", refused.Message, StringComparison.Ordinal);

        // A child that collides cannot sit under a scrolled root, from either side, and a scrolled root takes no parent.
        Node collides = new(Vector2.Zero);
        collides.Add(new BoxCollider2D(new Vector2(4f, 4f)));
        Assert.Throws<InvalidOperationException>(() => collides.Parent = root);
        Assert.Throws<InvalidOperationException>(() => child.Add(new BoxCollider2D(new Vector2(4f, 4f))));

        Node plain = new(Vector2.Zero);
        Assert.Throws<InvalidOperationException>(() => root.Parent = plain);

        // The child carries none of its own, and moves from under the scrolled root to a plain parent directly.
        child.Parent = plain;
        Assert.Equal((Vector2.One, Vector2.Zero), (child.ScrollFactor, child.ScrollOffset));
        child.Parent = root;
        collides.Parent = plain;
        Assert.Throws<InvalidOperationException>(() => SceneFixtures.Scroll(plain, byOffset));
    }

    [Fact]
    public void AChildsZIndex_IsRelativeToItsParents()
    {
        Node parent = new(Vector2.Zero) { ZIndex = 5 };
        parent.Add(Tag(2));
        Entity child = new(parent) { ZIndex = -1 };
        child.Add(Tag(1));
        Node root = new(Vector2.Zero) { ZIndex = 3 };
        root.Add(Tag(0));

        SceneFixtures.HookScene scene = new();
        scene.Add(parent);
        scene.Add(root);

        using SimulationHost host = new(scene);
        host.Step();
        Assert.Equal([0, 1, 2], Order(host.Simulation));

        parent.ZIndex = -10;
        host.Step();
        Assert.Equal([1, 2, 0], Order(host.Simulation));
    }

    [Fact]
    public void AnAbsoluteZIndex_StopsTheSumAndItsDescendantsSumFromIt()
    {
        Node parent = new(Vector2.Zero) { ZIndex = 5 };
        parent.Add(Tag(2));
        Entity child = new(parent) { ZIndex = 4, ZIndexIsAbsolute = true };
        child.Add(Tag(1));
        Entity grandchild = new(child) { ZIndex = 2 };
        grandchild.Add(Tag(3));

        SceneFixtures.HookScene scene = new();
        scene.Add(parent);

        using SimulationHost host = new(scene);
        host.Step();
        Assert.Equal([1, 2, 3], Order(host.Simulation));

        // The parent's band moves it alone.
        parent.ZIndex = 20;
        host.Step();
        Assert.Equal([1, 3, 2], Order(host.Simulation));

        child.ZIndexIsAbsolute = false;
        host.Step();
        Assert.Equal([2, 1, 3], Order(host.Simulation));

        // A root's band is its own either way.
        child.ZIndexIsAbsolute = true;
        child.Parent = null;
        host.Step();
        Assert.Equal([1, 3, 2], Order(host.Simulation));
    }

    private static Vector2 Turned(Vector2 origin, Vector2 local, float radians) =>
        new(
            origin.X + (local.X * DeterministicMath.Cos(radians)) - (local.Y * DeterministicMath.Sin(radians)),
            origin.Y + (local.X * DeterministicMath.Sin(radians)) + (local.Y * DeterministicMath.Cos(radians)));

    private sealed class TurningEntity(Vector2 position, float turnPerStep) : Entity(position)
    {
        protected internal override void OnStep(in StepContext context) => Rotation += turnPerStep;
    }
}
