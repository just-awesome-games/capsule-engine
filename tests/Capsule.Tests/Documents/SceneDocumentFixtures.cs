namespace Capsule.Tests.Documents;

internal static class SceneDocumentFixtures
{
    /// <summary>An authored document of a tile-map entry and one placed entity, which a build ships as it reads it.</summary>
    internal const string AuthoredTileMapAndPlayer = """
        { "entities": [
            { "id": "floor", "type": "tile-map", "tiles": "scenes/room/floor.tilemap.json", "zIndex": 2 },
            { "id": "player", "type": "player", "x": 8, "y": 0 } ] }
        """;

    /// <summary>A document of one coin with id <c>first</c>, then <paramref name="entities"/>.</summary>
    internal static string DocumentText(string entities = "") =>
        $$"""
        {
          "entities": [
            {
              "id": "first",
              "type": "coin"
            }{{entities}}
          ]
        }
        """;
}
