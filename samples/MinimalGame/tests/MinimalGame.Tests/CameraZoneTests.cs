using System.Numerics;
using System.Text.Json;
using Capsule;
using Capsule.Generated;
using Capsule.Input;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tiles;
using MinimalGame.Game;
using MinimalGame.Game.Entities;

namespace MinimalGame.Tests;

// The camera zones over time: a bare floor with the zones a test places, and the room the game ships.
public sealed class CameraZoneTests
{
    // Four seconds, well past any slide these tests wait on.
    private const int StepBudget = 240;

    // The scroll offset a test backdrop map is authored with, before any zone shifts it.
    private static readonly Vector2 AuthoredOffset = new(8f, -4f);

    // A bare floor 48 tiles wide, its top at FloorTop, and an empty map for a backdrop.
    private static readonly Dictionary<string, string> TileFiles = new()
    {
        ["floor.tilemap.json"] = $$"""{ "tileSet": "floor.tileset.json", "width": 48, "height": 12, "blocks": { "0,0": {{FloorBlock()}}, "16,0": {{FloorBlock()}}, "32,0": {{FloorBlock()}} } }""",
        ["floor.tileset.json"] = """{ "tileSize": 16, "tiles": { "ground": { "layer": "solid" } } }""",
        ["backdrop.tilemap.json"] = """{ "width": 1, "height": 1 }""",
    };

    // Leaving one camera zone for an overlapping one hands the bounds to the zone still held. Leaving
    // that one too brings back the bounds held before the first.
    [Fact]
    public void LeavingACameraZoneIntoAnOverlappingOne_HandsTheBoundsOverAndLeavingBothRestoresTheRoom()
    {
        Rect zoneA = Rect.FromEdges(160f, 0f, 400f, 192f);
        Rect zoneB = Rect.FromEdges(320f, 0f, 560f, 192f);
        using SimulationHost room = ZonedRoom([zoneA, zoneB]);
        Rect? roomBounds = room.Scene.Camera.Bounds;
        Assert.NotNull(roomBounds);

        Assert.Equal(zoneA, RoomFixture.BoundsWithPlayerAt(room, 200f));
        Assert.Equal(zoneB, RoomFixture.BoundsWithPlayerAt(room, 360f));
        Assert.Equal(zoneB, RoomFixture.BoundsWithPlayerAt(room, 480f));
        Assert.Equal(roomBounds, RoomFixture.BoundsWithPlayerAt(room, 600f));
    }

    // Two zones that share an edge hold the player together on that edge. Stepping off it into one hands
    // the bounds to that one, and leaving both in a single step brings back the room. The player's 8
    // unit body is centred on each x.
    [Fact]
    public void LeavingTwoAdjacentCameraZonesInOneStep_RestoresTheRoom_AndLeavingOneHandsTheBoundsToTheOther()
    {
        Rect zoneA = Rect.FromEdges(160f, 0f, 320f, 192f);
        Rect zoneB = Rect.FromEdges(320f, 0f, 480f, 192f);
        using SimulationHost room = ZonedRoom([zoneA, zoneB]);
        Rect? roomBounds = room.Scene.Camera.Bounds;
        Rect?[] onEither = [zoneA, zoneB];

        Assert.Contains(RoomFixture.BoundsWithPlayerAt(room, 316f), onEither);
        Assert.Equal(zoneA, RoomFixture.BoundsWithPlayerAt(room, 236f));
        Assert.Contains(RoomFixture.BoundsWithPlayerAt(room, 316f), onEither);
        Assert.Equal(zoneB, RoomFixture.BoundsWithPlayerAt(room, 396f));
        Assert.Contains(RoomFixture.BoundsWithPlayerAt(room, 316f), onEither);
        Assert.Equal(roomBounds, RoomFixture.BoundsWithPlayerAt(room, 596f));
    }

    // The zone's first slide-in holds the player until the view lands on it. Stepping back in slides the
    // view again and leaves the player in control.
    [Fact]
    public void EnteringACameraZoneTheFirstTime_HoldsThePlayerUntilTheViewLands()
    {
        using SimulationHost room = ZonedRoom([Rect.FromEdges(160f, 0f, 400f, 192f)]);
        Player player = RoomFixture.PlayerOf(room);
        Camera camera = room.Scene.Camera;
        room.Step(DeviceSnapshot.Empty);

        RoomFixture.StandAt(room, 200f);
        Assert.False(player.HasControl);
        Assert.True(room.RunUntil(() => !camera.IsTransitioning, StepBudget), "the view never landed");
        Assert.False(player.HasControl);
        room.Step(DeviceSnapshot.Empty);
        Assert.True(player.HasControl);

        RoomFixture.StandAt(room, 32f);
        RoomFixture.StandAt(room, 200f);
        Assert.True(camera.IsTransitioning);
        Assert.True(player.HasControl);
    }

    // A room torn down with the player inside the camera zone ends the zone's contact after the zone has
    // left the scene, as walking out through the east door does, and the teardown throws nothing.
    [Fact]
    public void TearingDownTheRoomWithThePlayerInTheCameraZone_Succeeds()
    {
        SimulationHost room = RoomFixture.Simulate();
        RoomFixture.StandAt(room, 400f);

        Assert.Null(Record.Exception(room.Dispose));
    }

    // The room's zone draws the backdrop map shifted while the player is in it, and back in place once the player
    // leaves, while the map stays anchored where it was authored.
    [Fact]
    public void TheRoomsCameraZone_ShiftsTheBackdropWhileThePlayerIsInIt()
    {
        using SimulationHost room = RoomFixture.Simulate();
        TileMap backdrop = Assert.IsType<TileMap>(room.Scene.FindSingle<CameraZone>().Backdrop);
        Assert.Equal("backdrop", backdrop.Name);

        RoomFixture.StandAt(room, 400f);
        Assert.Equal((new Vector2(0f, 16f), Vector2.Zero), (backdrop.ScrollOffset, backdrop.Position));

        RoomFixture.StandAt(room, 200f);
        Assert.Equal(Vector2.Zero, backdrop.ScrollOffset);
    }

    // Leaving a zone that shifts a backdrop into an overlapping one that does not puts the backdrop back where its
    // document placed it once no zone the player stands in shifts it. The shift adds to the authored offset.
    [Fact]
    public void LeavingABackdropZoneIntoAnotherZone_PutsTheBackdropBackAtItsAuthoredOffset()
    {
        Rect zoneA = Rect.FromEdges(160f, 0f, 400f, 192f);
        Rect zoneB = Rect.FromEdges(320f, 0f, 560f, 192f);
        using SimulationHost room = ZonedRoom([zoneA, zoneB], firstShiftsBackdrop: true);
        TileMap backdrop = Assert.IsType<TileMap>(room.Scene.FindFirst<CameraZone>(zone => zone.Backdrop is not null)?.Backdrop);
        Assert.Equal(AuthoredOffset, backdrop.ScrollOffset);

        RoomFixture.StandAt(room, 200f);
        Assert.Equal(AuthoredOffset + new Vector2(0f, 16f), backdrop.ScrollOffset);
        RoomFixture.StandAt(room, 360f);
        Assert.Equal(AuthoredOffset + new Vector2(0f, 16f), backdrop.ScrollOffset);
        RoomFixture.StandAt(room, 480f);
        Assert.Equal(AuthoredOffset, backdrop.ScrollOffset);
    }

    // 16 rows of 16 tiles, the twelfth painted.
    private static string FloorBlock() => JsonSerializer.Serialize(
        Enumerable.Range(0, 16).Select(static row => string.Join(' ', Enumerable.Repeat(row == 11 ? "ground" : ".", 16))));

    // A room of bare floor with the player standing at its west end and the camera zones placed. The first zone
    // may shift a backdrop map, authored at AuthoredOffset, by (0, 16).
    private static SimulationHost ZonedRoom(Rect[] zones, bool firstShiftsBackdrop = false)
    {
        SceneDocumentEntry floor = new("tile-map", JsonSerializer.SerializeToElement(new { tiles = "floor.tilemap.json", collider = true }));

        SceneDocumentEntry Zone(Rect area, bool shifts) => new(
            "camera-zone",
            new EntitySpawn(area.Position),
            shifts
                ? JsonSerializer.SerializeToElement(new { size = new[] { area.Size.X, area.Size.Y }, backdrop = "backdrop", backdropShift = new[] { 0f, 16f } })
                : JsonSerializer.SerializeToElement(new { size = new[] { area.Size.X, area.Size.Y } }));

        List<SceneDocumentEntry> entries = [floor, new SceneDocumentEntry("player", new EntitySpawn(new Vector2(32f, RoomFixture.FloorTop - 8f)))];
        if (firstShiftsBackdrop)
        {
            entries.Add(new SceneDocumentEntry(
                "tile-map",
                new EntitySpawn(Vector2.Zero) { ScrollOffset = AuthoredOffset },
                JsonSerializer.SerializeToElement(new { tiles = "backdrop.tilemap.json" }))
            {
                Id = "backdrop",
            });
        }

        for (int index = 0; index < zones.Length; index++)
        {
            entries.Add(Zone(zones[index], firstShiftsBackdrop && index == 0));
        }

        SceneDocument document = new(
            entries,
            JsonSerializer.SerializeToElement(new { camera = new { type = "game-camera" }, track = "audio/music/room.ogg" }));

        document = SceneDocument.Parse(document.ToJson(), TileFiles);

        Run run = new();
        run.StartGame(static run => new MinimalGameScene(run));

        return new SimulationHost(CapsuleScenes.Registry.Create(CapsuleAssets.Scenes.RoomScene, document), run: run);
    }
}
