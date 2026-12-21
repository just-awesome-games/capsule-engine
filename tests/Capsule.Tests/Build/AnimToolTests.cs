using System.Numerics;
using System.Reflection;
using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Build;

/// <summary>
/// What the build will and will not read out of an animation library, and what a game compiles against once it has:
/// every key is constant data by the time the game runs, and no library ships.
/// </summary>
public sealed class AnimToolTests
{
    private const string Sheet = """
        { "formatVersion": 1, "texture": "p.png",
          "frames": [ { "name": "closed", "x": 0, "y": 0, "width": 4, "height": 4 }, { "name": "open", "x": 4, "y": 0, "width": 4, "height": 4 } ],
          "clips": [ { "name": "swing", "frames": [ { "frame": "open", "ticks": 2 }, { "frame": "closed", "ticks": 2 } ] } ] }
        """;

    // The part eases by default, and its first position key names linear. The rotation is written in degrees, the tint
    // steps, and the sprite shows a frame, then plays a clip from tick 4.
    private const string Door = """
        { "formatVersion": 1, "sheet": "Sprites/door.sheet.json",
          "parts": [ { "name": "Panel", "ease": "inOutSine" } ],
          "channels": [ { "name": "Glow", "value": 0.5 } ],
          "events": [ { "name": "Clunk" } ],
          "clips": [ { "name": "Open", "duration": 8,
            "parts": [ { "name": "Panel",
              "position": [ { "at": 0, "value": [0, 0], "ease": "linear" }, { "at": 8, "value": [0, -16] } ],
              "rotation": [ { "at": 0, "value": 90 } ],
              "tint": [ { "at": 0, "value": "#ff000080", "ease": "step" }, { "at": 6, "value": "#00ff00" } ],
              "sprite": [ { "at": 0, "frame": "closed" }, { "at": 4, "clip": "swing" } ] } ],
            "channels": [ { "name": "Glow", "value": [ { "at": 0, "value": 0 }, { "at": 8, "value": 1 } ] } ],
            "events": [ { "at": 8, "name": "Clunk" } ] } ] }
        """;

    [Fact]
    public void ALibrary_CompilesToOneSharedLibrary_WhoseClipsPlayItsKeysOnTheParts()
    {
        using ToolWorkspace workspace = Authored(Door);
        workspace.Succeed();
        Assembly game = ToolWorkspace.Loaded(workspace.Generated);
        Type door = game.GetType("Capsule.Generated.CapsuleAssets+Animations+DoorAnim", throwOnError: true)!;
        AnimationLibrary library = (AnimationLibrary)door.GetProperty("Library")!.GetValue(null)!;
        AnimationClip open = (AnimationClip)door.GetNestedType("Clips")!.GetProperty("Open")!.GetValue(null)!;
        Sprite swingOpen = (Sprite)game.GetType("Capsule.Generated.CapsuleAssets+Sprites+DoorSheet+Frames", throwOnError: true)!.GetProperty("Open")!.GetValue(null)!;

        SceneFixtures.Holder rig = new(Vector2.Zero, new Placeholder());
        Entity panel = new(rig) { Name = (string)door.GetNestedType("Parts")!.GetField("Panel")!.GetRawConstantValue()! };
        SpriteRenderer renderer = panel.Add(new SpriteRenderer(SceneFixtures.Frame(9)));
        panel.Add(new SpriteAnimator(renderer));
        Animator animator = rig.Add(new Animator(library));
        float glow = float.NaN;
        animator.Bind("Glow", value => glow = value);
        animator.Play(open, 4);

        Assert.Same(open, door.GetNestedType("Clips")!.GetProperty("Open")!.GetValue(null));
        Assert.Equal(new Vector2(0f, -8f), panel.Position);
        Assert.Equal(MathF.PI / 2f, panel.Rotation);
        Assert.Equal(new ColorRgba(255, 0, 0, 128), panel.Tint);
        Assert.Equal(swingOpen, renderer.Sprite);
        Assert.Equal(0.5f, glow);
        Assert.DoesNotContain(workspace.Shipped, static file => file.EndsWith(".json", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "clips": [ { "name": "Open", "duration": 8 } ] }""", "has no formatVersion.")]
    [InlineData("""{ "formatVersion": 1 }""", "has no clips. A library plays at least one.")]
    [InlineData("""{ "formatVersion": 1, "clips": [ { "name": "Open", "duration": 0 } ] }""", "has clip \"Open\" lasting 0 ticks.")]
    [InlineData(
        """{ "formatVersion": 1, "parts": [ { "name": "Panel" } ], "clips": [ { "name": "Open", "duration": 8, "parts": [ { "name": "Pannel", "visible": [ { "at": 0, "value": true } ] } ] } ] }""",
        "has clip \"Open\" keying part \"Pannel\", which the library does not declare. Declare it in \"parts\", or correct the name.")]
    [InlineData(
        """{ "formatVersion": 1, "channels": [ { "name": "Glow" } ], "clips": [ { "name": "Pulse", "duration": 8, "loop": true, "channels": [ { "name": "Glow", "value": [ { "at": 0, "value": 0 }, { "at": 8, "value": 1 } ] } ] } ] }""",
        "has clip \"Pulse\" channel \"Glow\" key 1 at tick 8. A looping clip of 8 ticks wraps at its end")]
    [InlineData(
        """{ "formatVersion": 1, "self": { }, "clips": [ { "name": "Open", "duration": 8, "self": { "zIndex": [ { "at": 4, "value": 1 }, { "at": 2, "value": 0 } ] } } ] }""",
        "has clip \"Open\" self zIndex key 1 at tick 2, and key 0 at tick 4. Keys sit in ascending ticks, one to a tick.")]
    [InlineData(
        """{ "formatVersion": 1, "clips": [ { "name": "Open", "duration": 8, "self": { "visible": [ { "at": 0, "value": true, "ease": "linear" } ] } } ] }""",
        "has an unknown member at $.clips[0].self.visible[0].ease")]
    [InlineData(
        """{ "formatVersion": 1, "clips": [ { "name": "Open", "duration": 8, "self": { "position": [ { "at": 0, "value": [0, 0] } ] } } ] }""",
        "has an unknown member at $.clips[0].self.position")]
    [InlineData(
        """{ "formatVersion": 1, "channels": [ { "name": "Glow", "ease": "cubic" } ], "clips": [ { "name": "Open", "duration": 8 } ] }""",
        "has an invalid value at $.channels[0].ease")]
    [InlineData(
        """{ "formatVersion": 1, "self": { "tint": "red" }, "clips": [ { "name": "Open", "duration": 8 } ] }""",
        "has self tint \"red\", which is no colour.")]
    [InlineData(
        """{ "formatVersion": 1, "clips": [ { "name": "Open", "duration": 8, "self": { "sprite": [ { "at": 0, "frame": "closed" } ] } } ] }""",
        "has clip \"Open\" self sprite key 0 naming a sprite, and no sheet to name it from.")]
    [InlineData(
        """{ "formatVersion": 1, "events": [ { "name": "Clunk" } ], "clips": [ { "name": "Open", "duration": 8 } ] }""",
        "declares event \"Clunk\", which no clip raises.")]
    [InlineData(
        """{ "formatVersion": 1, "sheet": "Sprites/door.sheet.json", "self": { "sprite": { "frame": "ajar" } }, "clips": [ { "name": "Open", "duration": 8 } ] }""",
        "names frame \"ajar\" of \"sprites/door.sheet.json\", which has no frame of that name.")]
    [InlineData(
        """{ "formatVersion": 1, "sheet": "Sprites/gate.sheet.json", "self": { "sprite": { "clip": "swing" } }, "clips": [ { "name": "Open", "duration": 8 } ] }""",
        "names sheet \"sprites/gate.sheet.json\", which this game does not ship.")]
    public void ALibraryTheBuildCannotRead_FailsTheBuildNamingTheDefectAndTheFix(string json, string defect)
    {
        using ToolWorkspace workspace = Authored(json);
        string refused = workspace.Fail();

        Assert.Contains("Assets/Animations/door.anim.json", refused, StringComparison.Ordinal);
        Assert.Contains(defect, refused, StringComparison.Ordinal);
    }

    private static ToolWorkspace Authored(string library)
    {
        ToolWorkspace workspace = ToolWorkspace.Authored(("Sprites/door.sheet.json", Sheet), ("Animations/door.anim.json", library));
        workspace.WritePng("Assets/p.png", 8, 4);
        return workspace;
    }

    private sealed class Placeholder : Component;
}
