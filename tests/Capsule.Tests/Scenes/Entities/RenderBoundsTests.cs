using System.Numerics;
using Capsule.Rendering;
using Capsule.Scenes;
using static Capsule.Tests.Scenes.EntityHierarchyFixtures;

namespace Capsule.Tests.Scenes;

public sealed class RenderBoundsTests
{
    [Fact]
    public void RenderBounds_IncludeEveryRendererAndDescendantInDrawSpace()
    {
        Node root = new(new Vector2(100f, 50f));
        root.Add(new ColorRect(new Vector2(3f, 4f)));
        root.Add(new ColorRect(new Vector2(5f, 6f))
        {
            Offset = new Vector2(-10f, 0f),
            Visible = false,
        });
        Entity group = new(root, new Vector2(10f, 0f));
        Entity child = new(group, new Vector2(2f, 8f)) { Scale = new Vector2(2f, 1f) };
        child.Add(new ColorRect(new Vector2(4f, 3f)));
        _ = new Entity(root, new Vector2(1000f, 1000f));

        Assert.Equal(Rect.FromEdges(90f, 50f, 120f, 61f), root.GetRenderBounds());
    }

    [Fact]
    public void AnEmptyTree_ReturnsAnEmptyRectAtTheQueriedEntity()
    {
        Node root = new(new Vector2(7f, 9f));
        Entity child = new(root, new Vector2(-2f, 1f));
        child.Add(new ColorRect(Vector2.Zero));

        Assert.Equal(new Rect(child.WorldPosition, Vector2.Zero), child.GetRenderBounds());
    }
}
