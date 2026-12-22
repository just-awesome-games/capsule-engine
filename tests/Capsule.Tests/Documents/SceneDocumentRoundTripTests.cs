using System.Numerics;
using System.Text.Json;
using Capsule.Assets;
using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Documents;

public sealed class SceneDocumentRoundTripTests
{
    // The document's own members sit ahead of the entries in authored order, a nested object among them. A
    // document an importer writes reads back as it was built, and the shipped form carries them too.
    [Fact]
    public void TopLevelMembers_RoundTripAheadOfTheEntries()
    {
        const string Json = """{"baseScene":"playable-room","camera":{"type":"game-camera","scrollCenter":[160,90]},"size":[320,180],"music":"audio/room.ogg","entities":[{"type":"coin","x":8}]}""";

        SceneDocument document = SceneDocument.Parse(Json);

        Assert.Equal("playable-room", document.BaseScene);
        Assert.Equal("game-camera", document.Members?.GetProperty("camera").GetProperty("type").GetString());
        Assert.Equal(Json, document.ToJson());
    }

    // Rotation is degrees in the document and sits between the position and the scale. An absent position or
    // rotation is 0 and an absent scale is identity, and the writer writes none of them at that value.
    // Several degrees can read as one float of radians. The writer may then write different degrees that read back
    // as the same radians.
    [Fact]
    public void ATurnedEntry_RoundTrips_AndAnEntryAtItsDefaultsWritesOnlyItsType()
    {
        const string Json = """{"entities":[{"type":"spike","x":8,"rotation":-22.5,"scale":[2,1],"zIndex":3},{"type":"coin","y":16},{"type":"tile-map"}]}""";

        SceneDocument document = SceneDocument.Parse(Json);

        Assert.Equal(new SceneDocumentEntry("spike", new EntitySpawn(new Vector2(8f, 0f)) { Rotation = float.DegreesToRadians(-22.5f), Scale = new Vector2(2f, 1f), ZIndex = 3 }), document.Entries[0]);
        Assert.Equal(new SceneDocumentEntry("coin", new EntitySpawn(new Vector2(0f, 16f))), document.Entries[1]);
        Assert.Equal(Json, document.ToJson());

        SceneDocument turned = SceneDocument.Parse("""{"entities":[{"type":"saw","rotation":114.59156}]}""");
        Assert.Equal(2f, turned.Entries[0].Spawn.Rotation);
        Assert.Equal(turned.Entries[0], SceneDocument.Parse(turned.ToJson()).Entries[0]);
    }

    // The name sits after the id and reads as the spawn's.
    [Fact]
    public void ANamedEntry_RoundTrips()
    {
        const string Json = """{"entities":[{"id":"first","name":"north","type":"tile-map"},{"name":"east","type":"coin"}]}""";

        SceneDocument document = SceneDocument.Parse(Json);

        Assert.Equal(new SceneDocumentEntry("tile-map", new EntitySpawn(Vector2.Zero) { Name = "north" }) { Id = "first" }, document.Entries[0]);
        Assert.Equal(Json, document.ToJson());
    }

    // The tint sits after the scroll factor, and unlit after the tint. An opaque tint writes the shorter form, and
    // either form reads in either case. An authored false is kept apart from an absent unlit.
    [Fact]
    public void ATintedOrUnlitEntry_RoundTrips()
    {
        const string Json = """{"entities":[{"type":"tile-map","tint":"#ffffff80","unlit":true},{"type":"coin","tint":"#484c68"},{"type":"coin","unlit":false}]}""";

        SceneDocument document = SceneDocument.Parse(Json);

        Assert.Equal(new SceneDocumentEntry("tile-map", new EntitySpawn(Vector2.Zero) { Tint = new ColorRgba(255, 255, 255, 128), Unlit = true }), document.Entries[0]);
        Assert.Null(document.Entries[2].Spawn.Tint);
        Assert.Equal((null, false), (document.Entries[1].Spawn.Unlit, document.Entries[2].Spawn.Unlit));
        Assert.Equal(Json, document.ToJson());
        Assert.Equal(Json, SceneDocument.Parse(Json.Replace("#484c68", "#484C68FF", StringComparison.Ordinal)).ToJson());
    }

    // The band, the factor and the offset sit after the scale.
    [Fact]
    public void BandScrollFactorAndOffset_RoundTrip()
    {
        const string Json = """{"entities":[{"type":"sky","x":8,"scrollFactor":[0,0],"scrollOffset":[0,-64.5]},{"type":"coin","scale":[2,2],"zIndex":0,"scrollFactor":[1,1],"scrollOffset":[0,0]},{"type":"coin"}]}""";

        SceneDocument document = SceneDocument.Parse(Json);

        Assert.Equal(
            new SceneDocumentEntry("sky", new EntitySpawn(new Vector2(8f, 0f)) { ScrollFactor = Vector2.Zero, ScrollOffset = new Vector2(0f, -64.5f) }),
            document.Entries[0]);

        // An authored identity is a value, an absent field is none, and the two survive the round trip
        // as the different documents they are.
        Assert.Equal((0, Vector2.One, Vector2.Zero), (document.Entries[1].Spawn.ZIndex, document.Entries[1].Spawn.ScrollFactor, document.Entries[1].Spawn.ScrollOffset));
        Assert.Equal((null, null, null), (document.Entries[2].Spawn.ZIndex, document.Entries[2].Spawn.ScrollFactor, document.Entries[2].Spawn.ScrollOffset));
        Assert.Equal(Json, document.ToJson());
    }

    // A game entry's members are its class's to read, and the writer keeps their values as authored. Entry fields
    // are recognised only inside the entities array, never in the scene's own members.
    [Theory]
    [InlineData("""{"entities":[{"id":"first","type":"lift","x":8,"rise":96.5,"tiles":[1,2],"shape":["["],"path":[[0,0],[48,-1.5]],"label":null}]}""")]
    [InlineData("""{"metadata":{"type":1},"entities":[]}""")]
    public void MembersTheFormatDoesNotRead_RoundTripAsAuthored(string json) =>
        Assert.Equal(json, SceneDocument.Parse(json).ToJson());

    // An importer's members write as compact JSON whatever their spacing, each string escaped as the writer escapes
    // its own, and a repeated key in its first place with its last value. The entry keeps them past the element's
    // document.
    [Fact]
    public void AnImportersMembers_WriteCompactAndEscaped()
    {
        SceneDocument document;
        using (JsonDocument members = JsonDocument.Parse("""{ "tiles": [1, 0, 2], "label": "é<\u0041", "path": [ [0, 0], [48, -1.5] ], "tiles": [3,0,4], "empty": { } }"""))
        {
            document = new SceneDocument([new SceneDocumentEntry("lift", members.RootElement)]);
        }

        Assert.Equal(
            """{"entities":[{"type":"lift","tiles":[3,0,4],"label":"\u00E9\u003CA","path":[[0,0],[48,-1.5]],"empty":{}}]}""",
            document.ToJson());
    }

    // A key written twice keeps its first place and its last value, for the document, its entry list and each
    // entry alike. The public members, the applier's read and the written document all see it once.
    [Fact]
    public void ARepeatedKey_ReadsAndWritesItsLastValueOnce()
    {
        SceneDocument document = SceneDocument.Parse(
            """{"size":1,"entities":[{"type":"gem","value":5},{"type":"gem"}],"music":"a","entities":[{"type":"coin","value":1,"value":2}],"size":3}""");
        SceneDocumentEntry coin = Assert.Single(document.Entries.ToArray());

        Assert.Equal(3, document.Members?.GetProperty("size").GetInt32());
        Assert.Equal(2, new AuthoredMembers(new AuthoredMembers.Composition(document, [], new AssetCollection()), coin, 0).Int("value"));
        Assert.Equal("""{"value":2}""", coin.Members?.GetRawText());
        Assert.Equal("""{"size":3,"music":"a","entities":[{"type":"coin","value":2}]}""", document.ToJson());
    }
}
