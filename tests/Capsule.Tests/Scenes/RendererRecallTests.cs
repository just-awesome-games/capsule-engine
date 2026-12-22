using System.Numerics;
using Capsule.Assets;
using Capsule.Rendering;
using Capsule.Scenes;
using static Capsule.Tests.Scenes.EntityHierarchyFixtures;

namespace Capsule.Tests.Scenes;

// A renderer at rest comes back when the camera reaches it or a write wakes it, and draws as a scene with nothing at
// rest would draw it. Every frame these tests build also draws what it left out and throws where that would have drawn.
public sealed class RendererRecallTests
{
    // Right of a view that ends at 320.
    private static readonly Vector2 Out = new(400f, 90f);

    // Each kind that rests, standing still out of view, rests and still counts as submitted. The camera
    // reaching it, or a write that brings it into view, draws the frame of a scene that built no frame before.
    [Theory]
    [InlineData("sprite", "camera")]
    [InlineData("sprite", "write")]
    [InlineData("point light", "camera")]
    [InlineData("point light", "write")]
    [InlineData("polygon light", "camera")]
    [InlineData("polygon light", "write")]
    [InlineData("polygon", "camera")]
    [InlineData("polygon", "write")]
    [InlineData("flat polygon", "camera")]
    [InlineData("rect", "camera")]
    [InlineData("rect", "write")]
    [InlineData("nine-slice", "camera")]
    [InlineData("nine-slice", "write")]
    public void ARendererAtRestOutOfView_ComesBackAsASceneWithNothingAtRestDraws(string kind, string reached)
    {
        using SimulationHost rested = new(Placing(kind, out Renderer resting));
        using SimulationHost fresh = new(Placing(kind, out Renderer awake));
        int[] submitted = new int[3];
        for (int frame = 0; frame < submitted.Length; frame++)
        {
            rested.Step();
            fresh.Step();
            submitted[frame] = rested.Simulation.View.Metrics.Submitted;
        }

        Assert.True(resting.Resting);
        Assert.All(submitted, count => Assert.Equal(submitted[0], count));

        Reach(reached, kind, resting, rested.Scene);
        Reach(reached, kind, awake, fresh.Scene);
        rested.Step();
        fresh.Step();

        Assert.Equal(Drawn(fresh.Simulation.View), Drawn(rested.Simulation.View));
        Assert.False(resting.Resting);
    }

    // The renderer comes back between the two it was drawn between before it rested, after an order rebuilt
    // while it rested.
    [Fact]
    public void ARendererComingBack_TakesItsPlaceInTheDrawOrder()
    {
        Scene scene = new SceneFixtures.HookScene(SceneFixtures.Opens(SceneFixtures.Viewport / 2f));
        Node below = new(new Vector2(300f, 90f));
        below.Add(Tag(0, zIndex: 0));
        Node between = new(new Vector2(400f, 90f));
        between.Add(Tag(0, zIndex: 1));
        Node above = new(new Vector2(310f, 90f));
        above.Add(Tag(0, zIndex: 2));
        scene.Add(below);
        scene.Add(between);
        scene.Add(above);
        using SimulationHost run = new(scene);
        for (int frame = 0; frame < 2; frame++)
        {
            run.Step();
            Assert.Equal([300, 310], Order(run.Simulation.View.Sprites));
        }

        scene.YSort = true;
        run.Step();
        Assert.Equal([300, 310], Order(run.Simulation.View.Sprites));
        Assert.Equal(3, run.Simulation.View.Metrics.Submitted);

        scene.Camera.Teleport(new Vector2(350f, 90f));
        run.Step();

        Assert.Equal([300, 400, 310], Order(run.Simulation.View.Sprites));
    }

    // A y-sorted scene re-sorts its order every frame, the empty place a renderer just put to rest left too.
    // One whose root moves wakes, and its old place sorts by the root's new Y.
    [Fact]
    public void AYSortedSceneReSortingWhileARendererRests_DrawsItInItsPlace()
    {
        Scene scene = new SceneFixtures.HookScene(SceneFixtures.Opens(SceneFixtures.Viewport / 2f)) { YSort = true };
        Node first = new(new Vector2(300f, 100f));
        first.Add(Tag(0));
        Node aside = new(new Vector2(400f, 90f));
        aside.Add(Tag(0));
        Node last = new(new Vector2(310f, 80f));
        last.Add(Tag(0));
        scene.Add(first);
        scene.Add(aside);
        scene.Add(last);
        using SimulationHost run = new(scene);
        run.Step();
        _ = run.Simulation.View;
        run.Step();
        Assert.Equal([310, 300], Order(run.Simulation.View.Sprites));
        Assert.True(aside.Get<SpriteRenderer>().Resting);

        aside.Position = new Vector2(400f, 60f);
        run.Step();
        Assert.Equal([310, 300], Order(run.Simulation.View.Sprites));

        scene.Camera.Teleport(new Vector2(350f, 90f));
        run.Step();

        Assert.Equal([400, 310, 300], Order(run.Simulation.View.Sprites));
    }

    // A scene whose view spans 320 by 180 from the origin, holding a tagged sprite in view and a renderer of
    // a kind out of view, which covers 400 to 412 across and 90 to 102 down.
    private static Scene Placing(string kind, out Renderer renderer)
    {
        Scene scene = new SceneFixtures.HookScene(SceneFixtures.Opens(SceneFixtures.Viewport / 2f));
        Node shown = new(new Vector2(0f, 90f));
        shown.Add(Tag(1));
        scene.Add(shown);

        Vector2[] square = [new(0f, 0f), new(12f, 0f), new(12f, 12f), new(0f, 12f)];
        renderer = kind switch
        {
            "sprite" => new SpriteRenderer(SceneFixtures.Frame(12, 12)),
            "point light" => new PointLight { Radius = 6f, Offset = new Vector2(6f) },
            "polygon light" => new PolygonLight(square),
            "polygon" => new ColorPolygon(square),

            // Its reach has no width, and a view it stands in still meets it.
            "flat polygon" => new ColorPolygon([new(6f, 0f), new(6f, 6f), new(6f, 12f)]),
            "rect" => new ColorRect(new Vector2(12f)),
            "nine-slice" => new NineSlice(SceneFixtures.Frame(12, 12), new SliceInsets(2), new Vector2(12f)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind."),
        };
        Node placed = new(Out);
        placed.Add(renderer);
        scene.Add(placed);

        return scene;
    }

    // Brings a placed renderer into view, by the camera or by a write to the renderer itself.
    private static void Reach(string reached, string kind, Renderer renderer, Scene scene)
    {
        Vector2 into = new(-300f, 0f);
        if (reached == "camera")
        {
            scene.Camera.Teleport(new Vector2(400f, 90f));
            return;
        }

        Vector2[] square = [new(0f, 0f), new(12f, 0f), new(12f, 12f), new(0f, 12f)];
        Vector2[] moved = Array.ConvertAll(square, point => point + into);
        switch (renderer)
        {
            case SpriteRenderer sprite:
                sprite.Offset = into;
                break;
            case PointLight light:
                light.Offset += into;
                break;
            case PolygonLight light:
                light.SetPoints(moved);
                break;
            case ColorPolygon polygon:
                polygon.SetPoints(moved);
                break;
            case ColorRect rect:
                rect.Offset = into;
                break;
            case NineSlice slice:
                slice.Offset = into;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind.");
        }
    }

    // What a frame drew, in a form two frames compare by.
    private static string Drawn(FrameView view) => string.Join(
        " | ",
        string.Join(", ", view.Sprites.ToArray()),
        string.Join(", ", view.Lights.ToArray()),
        string.Join(", ", view.Polygons.ToArray()),
        string.Join(", ", view.LightPolygons.ToArray()),
        string.Join(", ", view.PolygonPoints.ToArray()),
        view.Metrics);
}
