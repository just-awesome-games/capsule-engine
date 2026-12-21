using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Assets;
using Capsule.Audio;
using Capsule.Scenes;
using Microsoft.CodeAnalysis;
using static Capsule.Tests.Generators.GeneratorHarness;

namespace Capsule.Tests.Generators;

// An [Authorable] member may be an array, a [Flags] enum, or a texture, sound or scene the game ships, named
// by key. The build checks each element and each key against what it declared, and the load resolves a key
// to the declared asset.
public sealed class AuthorableArrayTests
{
    private const string Room = "scenes/room.scene.json";

    private const string Game = """
        #nullable enable
        using System;
        using System.Numerics;
        using Capsule.Assets;
        using Capsule.Audio;
        using Capsule.Scenes;

        namespace Game;

        [Flags]
        public enum Kinds { None = 0, Spikes = 1, Fire = 2, Both = Spikes | Fire }

        public sealed class Lift(EntitySpawn spawn) : Entity(spawn);

        public sealed class Shuttle(EntitySpawn spawn) : Entity(spawn);

        public sealed class Gate(EntitySpawn spawn) : Entity(spawn)
        {
            [Authorable]
            public Vector2[] Path { get; private set; } = [];

            [Authorable]
            public ReadOnlyMemory<float> Weights { get; private set; }

            [Authorable]
            public Kinds Kinds { get; set; }

            [Authorable]
            public TextureHandle Icon { get; set; }

            [Authorable]
            public AudioClip[]? Chimes { get; set; }

            [Authorable]
            public SceneKey Destination { get; set; }

            [Authorable]
            public required Lift[] Lifts { get; set; }
        }
        """;

    // What the build declared beside the room: one texture, one sound and one other scene.
    private static readonly (string Path, string? Content)[] Declared =
        [("textures/hazard.png", null), ("audio/chime.wav", null), ("scenes/hall.scene.json", null)];

    // The generated registry, compiled against the declared assets.
    private static readonly Lazy<SceneRegistry> Registry = new(static () =>
        GeneratorHarness.Registry(GeneratorHarness.CompileAgainstSources(Game, logic: true, Declared)));

    [Fact]
    public void EveryElementAndKey_ResolvesAtLoad_HoweverTheKeyIsSpelt()
    {
        Scene scene = Composed(
            """
            {"id": 1, "type": "lift", "x": 0, "y": 0},
            {"id": 2, "type": "gate", "x": 0, "y": 0, "path": [[0, 0], [48, -8]], "kinds": " spikes ,both", "icon": "Textures/Hazard.PNG",
              "chimes": ["Audio/Chime.wav"], "destination": "Scenes/Hall", "lifts": [3, 1]},
            {"id": 3, "type": "lift", "x": 0, "y": 0}
            """);
        Entity[] entities = scene.Entities.ToArray();
        Entity gate = entities[1];

        Assert.Equal([Vector2.Zero, new Vector2(48, -8)], (Vector2[])Member(gate, "Path")!);
        Assert.Equal(3, (int)Member(gate, "Kinds")!);
        Assert.Equal(new TextureHandle("textures/hazard", ".png"), Member(gate, "Icon"));
        Assert.Equal(new SceneKey("scenes/hall"), Member(gate, "Destination"));

        // The duration is the one the build declared, which the authored string does not carry.
        Assert.Equal([new AudioClip("audio/chime", ".wav", 0.5)], (AudioClip[])Member(gate, "Chimes")!);
        Assert.Equal([entities[2], entities[0]], (Entity[])Member(gate, "Lifts")!);
    }

    // The entity declares no asset of its own, and the scene still loads what its placement names.
    [Fact]
    public void AnAuthoredTextureAndSound_JoinTheScenesPreload()
    {
        AssetCollection preload = Composed(
            """
            {"id": 1, "type": "lift", "x": 0, "y": 0},
            {"id": 2, "type": "gate", "x": 0, "y": 0, "icon": "textures/hazard.png", "chimes": ["audio/chime.wav"], "lifts": [1]}
            """).CollectAssetPreloads(entryPayload: null);

        Assert.Equal([new TextureHandle("textures/hazard", ".png")], preload.Textures);
        Assert.Equal([new AudioClip("audio/chime", ".wav", 0.5)], preload.Clips);
    }

    // An array member gets an array of its own in every scene. A ReadOnlyMemory member shares one read of the document.
    [Fact]
    public void AnArrayIsEachScenesOwn_AndAMemoryIsSharedByEveryScene()
    {
        SceneDocument document = SceneDocument.Parse(Entities(
            """{"id": 1, "type": "lift"}, {"type": "gate", "path": [[0, 0], [48, -8]], "weights": [0.5, 2], "lifts": [1]}"""));
        SceneRegistry registry = Registry.Value;
        Entity first = registry.Create(new SceneKey("scenes/room"), document).Entities.ToArray()[1];
        Entity second = registry.Create(new SceneKey("scenes/room"), document).Entities.ToArray()[1];

        Vector2[] path = (Vector2[])Member(first, "Path")!;
        Assert.Equal(path, (Vector2[])Member(second, "Path")!);
        Assert.NotSame(path, Member(second, "Path"));
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)Member(first, "Weights")!, out ArraySegment<float> weights));
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)Member(second, "Weights")!, out ArraySegment<float> again));
        Assert.Equal([0.5f, 2f], weights);
        Assert.Same(weights.Array, again.Array);
    }

    // A collection is written as an array. A converter type or a game interface that is also enumerable keeps
    // its own form. The collection refusal comes after every form a single member accepts. A ReadOnlyMemory
    // is shared by every scene. It holds only values whose read takes nothing from the scene.
    [Theory]
    [InlineData("System.Collections.Generic.List<int> Stops { get; set; } = [];", "Declare 'int[]'")]
    [InlineData("Route Stops { get; set; } = new();", null)]
    [InlineData("ITrack Stops { get; set; } = null!;", null)]
    [InlineData("System.ReadOnlyMemory<int> Stops { get; set; }", null)]
    [InlineData("System.ReadOnlyMemory<Capsule.Assets.TextureHandle> Stops { get; set; }", "Declare 'Capsule.Assets.TextureHandle[]'")]
    public void OnlyACollectionNoOtherFormTakes_IsRefusedForAnArray(string member, string? fix)
    {
        string source = $$"""
            {{GeneratorHarness.Preamble}}

            [System.Text.Json.Serialization.JsonConverter(typeof(RouteConverter))]
            public sealed class Route : System.Collections.Generic.IEnumerable<int>
            {
                public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield break; }

                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public sealed class RouteConverter : System.Text.Json.Serialization.JsonConverter<Route>
            {
                public override Route Read(ref System.Text.Json.Utf8JsonReader reader, System.Type type, System.Text.Json.JsonSerializerOptions options) => new();

                public override void Write(System.Text.Json.Utf8JsonWriter writer, Route value, System.Text.Json.JsonSerializerOptions options) { }
            }

            public interface ITrack : System.Collections.Generic.IEnumerable<int>;

            public sealed class Rail(EntitySpawn spawn) : Entity(spawn)
            {
                [Authorable]
                public {{member}}
            }
            """;

        IEnumerable<Diagnostic> errors = GeneratorHarness.Errors(GeneratorHarness.Compile(source).Diagnostics);

        if (fix is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Diagnostic refused = Assert.Single(errors);
            Assert.Equal("CAP041", refused.Id);
            Assert.EndsWith(fix, refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    // A memory of objects is one read of the document too. An entity is one scene's, and no class the memory can
    // hold may name one, however deep: the class, a subclass a type key names, or an object either holds. A
    // subclass no document can construct is none of those. Every scene holds the same objects, and no member of
    // one may be set once it is built.
    [Theory]
    [InlineData("[Authorable] public float Weight { get; init; }", null)]
    [InlineData("[Authorable] public Capsule.Assets.TextureHandle Icon { get; init; }", null)]
    [InlineData("[Authorable] public float Weight { get; private set; }", "'Game.Stop.Weight' can be set once its object is built")]
    [InlineData("[Authorable] private float _weight;", "'Game.Stop._weight' can be set once its object is built")]
    [InlineData("[Authorable] public Rail? Next { get; set; }", "'Game.Stop.Next' names an entity of one scene")]
    [InlineData("[Authorable] public Sign? Sign { get; init; }", "'Game.Sign.Owner' names an entity of one scene")]
    [InlineData("public sealed class Near : Stop { [Authorable] public Rail? Next { get; set; } }", "'Game.Stop.Near.Next' names an entity of one scene")]
    [InlineData("public sealed class Far : Stop { public Far(int stops) { } [Authorable] public Rail? Next { get; set; } }", null)]
    public void AMemoryOfObjects_IsRefusedWhereAnElementNamesAnEntityOrCanBeSetLater(string member, string? refusal)
    {
        string source = $$"""
            {{GeneratorHarness.Preamble}}

            public class Stop
            {
                {{member}}
            }

            public sealed class Sign
            {
                [Authorable]
                public Rail? Owner { get; set; }
            }

            public sealed class Rail(EntitySpawn spawn) : Entity(spawn)
            {
                [Authorable]
                public System.ReadOnlyMemory<Stop> Stops { get; private set; }
            }
            """;

        IEnumerable<Diagnostic> errors = GeneratorHarness.Errors(GeneratorHarness.Compile(source).Diagnostics);

        if (refusal is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Diagnostic refused = Assert.Single(errors);
            Assert.Equal("CAP041", refused.Id);
            Assert.StartsWith(refusal, refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    // A memory of objects is built anew like an array of them, and a member with no setter holds none to fill.
    [Fact]
    public void AMemoryOfObjectsWithNoSetter_IsRefused()
    {
        string source = $$"""
            {{GeneratorHarness.Preamble}}

            public sealed class Stop
            {
                [Authorable]
                public float Weight { get; set; }
            }

            public sealed class Rail(EntitySpawn spawn) : Entity(spawn)
            {
                [Authorable]
                public System.ReadOnlyMemory<Stop> Stops { get; }
            }
            """;

        Diagnostic refused = Assert.Single(GeneratorHarness.Errors(GeneratorHarness.Compile(source).Diagnostics));

        Assert.Equal("CAP041", refused.Id);
        Assert.Contains("has no setter", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A document the build never saw gets the same checks when the scene loads.
    [Theory]
    [InlineData("\"path\": [[0, 0], \"x\"], \"lifts\": [1]", "sets 'path' element 1 to the string \"x\", but the member takes Vector2.")]
    [InlineData("\"kinds\": \"spikes, lava\", \"lifts\": [1]", "whose \"lava\" names nothing the member accepts.")]
    [InlineData("\"icon\": \"textures/nope.png\", \"lifts\": [1]", "sets 'icon' to the string \"textures/nope.png\", but no TextureHandle keys as \"textures/nope.png\".")]
    [InlineData("\"lifts\": [1, 5]", "sets 'lifts' element 1 to entity 5, a Shuttle, but the member takes Lift.")]
    public void AnElementOrKeyTheLoadCannotResolve_FailsTheLoad(string properties, string fix)
    {
        string entries = $$$"""
            {"id": 1, "type": "lift", "x": 0, "y": 0},
            {"id": 2, "type": "gate", "x": 0, "y": 0, {{{properties}}}},
            {"id": 5, "type": "shuttle", "x": 0, "y": 0}
            """;

        GeneratorHarness.AssertLoadRefused(() => Composed(entries), "scene document 'scenes/room': entities[1] ('gate') ", fix);
    }

    // A subclass inheriting a ReadOnlyMemory member shares one read with its base class in the same document.
    [Fact]
    public void ASubclassInheritingAMemory_SharesOneReadWithItsBaseClass()
    {
        const string source = """
            #nullable enable
            using System;
            using Capsule.Scenes;

            namespace Game;

            public class Track(EntitySpawn spawn) : Entity(spawn)
            {
                [Authorable]
                public ReadOnlyMemory<float> Stops { get; private set; }
            }

            public sealed class TimedTrack(EntitySpawn spawn) : Track(spawn)
            {
                [Authorable]
                public int Delay { get; private set; }
            }

            public sealed class QuietTrack(EntitySpawn spawn) : Track(spawn);
            """;
        SceneRegistry registry = GeneratorHarness.Registry(GeneratorHarness.CompileAgainstSources(source, logic: true));
        SceneDocument document = SceneDocument.Parse(Entities(
            """{"type": "track", "stops": [1, 2, 3]}, {"type": "timed-track", "stops": [1, 2, 3], "delay": 4}, {"type": "quiet-track", "stops": [1, 2, 3]}"""));
        Entity[] entities = registry.Create(new SceneKey("scenes/room"), document).Entities.ToArray();

        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)Member(entities[0], "Stops")!, out ArraySegment<float> baseStops));
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)Member(entities[1], "Stops")!, out ArraySegment<float> timedStops));
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)Member(entities[2], "Stops")!, out ArraySegment<float> quietStops));
        Assert.Same(baseStops.Array, timedStops.Array);
        Assert.Same(baseStops.Array, quietStops.Array);
        Assert.Equal(4, (int)Member(entities[1], "Delay")!);
    }

    // Composes the room through the generated registry.
    private static Scene Composed(string entries) => GeneratorHarness.Composed(Registry.Value, Entities(entries));
}
