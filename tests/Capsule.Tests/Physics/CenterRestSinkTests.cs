using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

// A RestsOnCenter body's sink follows where the body stands in the world.
public sealed class CenterRestSinkTests
{
    // An ancestor carrying the body off its slope into the open leaves it no sink.
    [Fact]
    public void AnAncestorMovingTheBody_FindsItsSinkAgain()
    {
        Scene scene = SceneFixtures.Terrain("........", "./......", "########").Started();
        scene.Add(new Block([new(64f, 0f), new(128f, 0f), new(128f, 18f), new(64f, 18f)]));
        EntityHierarchyFixtures.Node anchor = new(Vector2.Zero);
        SceneFixtures.Body body = new(new Vector2(20f, 0f)) { Parent = anchor };
        body.Mover.Mode = BodyMode.Grounded;
        body.Mover.BlockedBy = new("solid", "wall");
        body.Mover.RestsOnCenter = true;
        scene.Add(anchor);
        body.Mover.Move(new Vector2(0f, 80f));

        Assert.True(body.Mover.Sink > 0f);

        // The body stands in the open at world (96, 20), 2 units below the ceiling.
        anchor.Position = new Vector2(96f, 20f) - body.Position;

        Assert.False(body.Mover.TestMove(new Vector2(0f, -1.5f)));
        Assert.Equal(0f, body.Mover.Sink);
    }
}
