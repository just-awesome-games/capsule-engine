using System.Collections.Immutable;
using System.Text;
using Capsule.Tests.Build;
using Microsoft.CodeAnalysis;

namespace Capsule.Tests.Generators;

/// <summary>
/// Each emitted file's committed sample under <c>src/Capsule.Generators/</c> against what the generator
/// writes for one small game, which shows the shape of every file without running the generator.
/// </summary>
public sealed class GeneratorSampleTests
{
    private const string Logic = $$"""
        #nullable enable
        using Capsule.Assets;
        using Capsule.Input;
        using Capsule.Scenes;
        using Capsule.Tiles;

        {{CapsuleAssetsStandIn.Source}}

        namespace Game
        {
        public enum Glow { Dim, Bright }

        public sealed class Door(EntitySpawn spawn) : Entity(spawn);

        public sealed class Lamp(EntitySpawn spawn) : Entity(spawn)
        {
            [Authorable(Required = true)]
            public Glow Glow { get; private set; }

            [Authorable]
            public TextureHandle Icon { get; set; }

            [Authorable]
            private int _charge = 3;

            private Capsule.Audio.AudioClip Hum => CapsuleAssets.Audio.HumSound;
        }

        public sealed class FloorSwitch(EntitySpawn spawn) : Entity(spawn)
        {
            [Authorable]
            public required Lamp Lamp { get; set; }
        }

        public sealed class Exit : Component
        {
            [Authorable(Required = true)]
            public SceneKey Destination { get; set; }
        }

        public sealed class Portal : Entity
        {
            public Portal(EntitySpawn spawn)
                : base(spawn) => Add(Exit);

            [Authorable]
            public Exit Exit { get; } = new();
        }

        public sealed class MainMenu : Scene;

        [TypeKey("scenes/hall")]
        public sealed class Hall(SceneContent content) : Scene(content);

        public abstract class PlayableScene(SceneContent content) : Scene(content)
        {
            [Authorable]
            public int Floor { get; private set; }
        }

        {{GeneratorHarness.GameCamera}}

        public sealed class Ice : TileType
        {
            [Authorable]
            public float Grip { get; init; } = 0.1f;
        }

        {{GeneratorHarness.Walkthrough}}

        public record Arrival(string Entrance) : IScenePayload;

        public sealed record WestArrival() : Arrival("west");
        }
        """;

    private const string Shell = """
        using Capsule.Input;
        using Capsule.Scenes;

        namespace Shell;

        public sealed class Replay : IInputDriver
        {
            public bool TryNext(Scene scene, long tick, out DeviceSnapshot snapshot)
            {
                snapshot = DeviceSnapshot.Empty;
                return false;
            }
        }
        """;

    private static readonly (string Path, string? Content)[] Assets =
    [
        ("textures/lamp.png", null),
        ("scenes/hall.scene.json", """
            {"camera": {"type": "game-camera"}, "entities": [
                {"id": "lamp", "type": "lamp", "glow": "bright", "icon": "textures/lamp.png"},
                {"type": "floor-switch", "lamp": "lamp"},
                {"type": "portal", "exit": {"destination": "scenes/room"}}
            ]}
            """),
        ("scenes/room.scene.json", """{"baseScene": "playable-scene", "floor": 2, "entities": []}"""),
    ];

    private static readonly Lazy<Compilation> LogicAssembly = new(() => Clean(GeneratorHarness.CompileAgainstSources(Logic, logic: true, Assets)));

    private static readonly Lazy<Compilation> ShellAssembly = new(() => Clean(GeneratorHarness.CompileShell(Shell, Logic)));

    [Theory]
    [InlineData("Entities/CapsuleEntities", false)]
    [InlineData("Entities/CapsuleAuthorable", false)]
    [InlineData("Scenes/CapsuleScenes", false)]
    [InlineData("Drivers/CapsuleInputDrivers", false)]
    [InlineData("Payloads/CapsuleScenePayloads", false)]
    [InlineData("Boot/CapsuleRegistryProvider", false)]
    [InlineData("Boot/CapsuleBoot", true)]
    [InlineData("Preloads/CapsulePreloads", false)]
    [InlineData("ClassTraits/CapsuleClassTraits", false)]
    public void EachCommittedSample_IsWhatTheGeneratorWrites(string sample, bool shell)
    {
        string generated = GeneratorHarness.Emitted((shell ? ShellAssembly : LogicAssembly).Value, Path.GetFileName(sample) + ".g.cs");
        string file = sample.Replace('/', Path.DirectorySeparatorChar) + ".sample.g.cs";
        string committed = Path.Combine(ToolWorkspace.Metadata("CapsuleCheckout"), "src", "Capsule.Generators", file);

        // Byte for byte. A committed CRLF or BOM is stale too. The samples are UTF-8 without a BOM.
        if (File.Exists(committed) && File.ReadAllBytes(committed).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(generated)))
        {
            return;
        }

        string fresh = Path.Combine(AppContext.BaseDirectory, "generator-samples", file);
        Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
        File.WriteAllText(fresh, generated);
        Assert.Fail(
            $"{sample}.sample.g.cs differs from what the generator writes. The sample is generated. A hand edit or a generator "
                + $"change alone makes it stale. Copy the fresh output from '{fresh}' over '{committed}' and commit it.");
    }

    private static Compilation Clean((ImmutableArray<Diagnostic> Diagnostics, Compilation Updated) compiled)
    {
        Assert.Empty(GeneratorHarness.Errors(compiled.Diagnostics));
        Assert.Empty(GeneratorHarness.Errors(compiled.Updated.GetDiagnostics()));

        return compiled.Updated;
    }
}
