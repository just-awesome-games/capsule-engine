using System.Numerics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Documents;

public sealed class SceneNestingTests
{
    // The tree the file shows is the scene's: a class's own child first, then the entry's children, each entry's whole
    // subtree ahead of the entry after it. A place is its parent's plus its own.
    [Fact]
    public void ANestedEntry_IsPlacedUnderItsParent_InFileOrder()
    {
        Scene scene = Compose("""
            { "name": "north", "type": "post", "x": 100, "children": [
                { "name": "east", "type": "placed", "x": 10, "children": [{ "name": "south", "type": "placed", "x": 1 }] },
                { "name": "west", "type": "placed", "y": 5 }
            ] },
            { "name": "last", "type": "placed", "x": 7 }
            """);

        Assert.Equal(["north", "Marker", "east", "south", "west", "last"], scene.Entities.ToArray().Select(static entity => entity.Name));
        Assert.Equal(new Vector2(111f, 0f), Named(scene, "south").WorldPosition);
        Assert.Equal(new Vector2(100f, 5f), Named(scene, "west").WorldPosition);
        Assert.Null(Named(scene, "last").Parent);
    }

    // The class hands its base a spawn of its own, which knows nothing of the document.
    [Fact]
    public void AClassThatBuildsItsOwnSpawn_IsStillPlacedUnderItsParent()
    {
        Scene scene = Compose("""{ "type": "placed", "x": 100, "children": [{ "name": "shifted", "type": "shifted", "x": 10 }] }""");

        Assert.Equal(new Vector2(114f, 0f), Named(scene, "Shifted").WorldPosition);
    }

    [Fact]
    public void APlainEntity_GivesItsChildrenItsPlaceScaleAndScroll()
    {
        Scene scene = Compose("""{ "type": "entity", "x": 100, "scale": [2, 2], "scrollFactor": [0.5, 1], "children": [{ "name": "east", "type": "placed", "x": 10 }] }""");
        Entity east = Named(scene, "east");

        Assert.Equal(new Vector2(120f, 0f), east.WorldPosition);
        Assert.Equal(new Vector2(0.5f, 1f), east.ScrollFactor);
    }

    // The parent is checked against the finished entity, whatever its constructor added or set.
    [Theory]
    [InlineData("""{ "type": "placed", "children": [{ "type": "placed" }, { "type": "anchored" }] }""", "entities[0].children[1]", "anchored at the world origin")]
    [InlineData("""{ "type": "entity", "rotation": 90, "children": [{ "type": "solid" }] }""", "entities[0].children[0]", "cannot be turned")]
    [InlineData("""{ "type": "placed" }, { "type": "placed", "children": [{ "type": "placed", "scrollFactor": [0.5, 1] }] }""", "entities[1].children[0]", "on the root instead")]
    public void AChildItsParentCannotPlace_IsRefusedWhereTheFileNestsIt(string entities, string path, string defect)
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => Compose(entities));

        Assert.StartsWith(path, error.Message, StringComparison.Ordinal);
        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedEntries_WriteAsTheyWereReadOrBuilt()
    {
        const string Json = """{"entities":[{"type":"lift","x":8,"children":[{"type":"post","children":[{"type":"lamp","y":-4}]},{"type":"lamp"}]},{"type":"post"}]}""";
        SceneDocument built = new(
        [
            new SceneDocumentEntry("lift", new EntitySpawn(new Vector2(8f, 0f)))
            {
                Children =
                [
                    new SceneDocumentEntry("post") { Children = [new SceneDocumentEntry("lamp", new EntitySpawn(new Vector2(0f, -4f)))] },
                    new SceneDocumentEntry("lamp"),
                ],
            },
            new SceneDocumentEntry("post"),
        ]);

        Assert.Equal(Json, built.ToJson());
        Assert.Equal(Json, SceneDocument.Parse(Json).ToJson());
    }

    private static Entity Named(Scene scene, string name) => Assert.IsAssignableFrom<Entity>(scene.FindFirst<Entity>(name));

    private static Scene Compose(string entities) => SceneFixtures.RoomScene(
        SceneDocument.Parse($$"""{ "entities": [{{entities}}] }"""),
        SceneFixtures.Registry(
            ("placed", static spawn => new SceneFixtures.Placed(spawn)),
            ("post", static spawn => new Post(spawn)),
            ("shifted", static spawn => new Shifted(spawn)),
            ("solid", static spawn => new SceneFixtures.Solid(spawn)),
            ("anchored", static spawn => new TileMap(new TileSet(16, []), 1, 1))));

    private sealed class Post : Entity
    {
        public Post(EntitySpawn spawn)
            : base(spawn) => _ = new Entity(this) { Name = "Marker" };
    }

    private sealed class Shifted(EntitySpawn spawn) : Entity(new EntitySpawn(spawn.Position + new Vector2(4f, 0f)));
}
