using System.Collections.Immutable;
using System.Globalization;
using Capsule.Scenes;
using Microsoft.CodeAnalysis;
using static Capsule.Tests.Generators.GeneratorHarness;

namespace Capsule.Tests.Generators;

// An [Authorable] member typed as an entity class or an interface names another entry of the document by id.
// The scene sets it once every entry is constructed, and the build and the load both check what it names.
public sealed class EntityReferenceTests
{
    private const string Room = "scenes/room.scene.json";

    private const string Game = """
        #nullable enable
        using Capsule.Scenes;

        namespace Game;

        public interface ISwitchable;

        public sealed class Lift(EntitySpawn spawn) : Entity(spawn), ISwitchable;

        public sealed class Shuttle(EntitySpawn spawn) : Entity(spawn);

        // Records what its constructor and its OnStart each see.
        public sealed class FloorSwitch : Entity
        {
            public FloorSwitch(EntitySpawn spawn)
                : base(spawn) => SeenInConstructor = Lift is null && Target is null;

            [Authorable]
            public required Lift Lift { get; set; }

            [Authorable]
            public ISwitchable? Target { get; private set; }

            public bool SeenInConstructor { get; }

            public Lift? SeenOnStart { get; private set; }

            protected override void OnStart() => SeenOnStart = Lift;
        }
        """;

    // The high lift comes after the switch, and the low one before it.
    private const string Linked = """
        {"id": "low", "type": "lift", "x": 0, "y": 0},
        {"type": "floor-switch", "x": 0, "y": 0, "lift": "high", "target": "low"},
        {"id": "high", "type": "lift", "x": 0, "y": 0}
        """;

    private static readonly Lazy<SceneRegistry> Registry = new(static () => GeneratorHarness.Registry(GeneratorHarness.Compile(Game)));

    [Fact]
    public void AForwardAndABackwardReference_ResolveAfterEveryEntryIsConstructed()
    {
        (ImmutableArray<Diagnostic> diagnostics, _) = GeneratorHarness.CompileAgainstSources(Game, logic: true, (Room, Entities(Linked)));
        Assert.Empty(GeneratorHarness.Errors(diagnostics));

        Scene scene = Composed(Linked);
        Entity[] entities = scene.Entities.ToArray();
        Entity floorSwitch = entities[1];
        using SimulationHost host = new(scene);

        Assert.True((bool)Member(floorSwitch, "SeenInConstructor")!);
        Assert.Same(entities[2], Member(floorSwitch, "Lift"));
        Assert.Same(entities[0], Member(floorSwitch, "Target"));
        Assert.Same(entities[2], Member(floorSwitch, "SeenOnStart"));
    }

    // A reference is checked when the scene loads.
    [Theory]
    [InlineData("nowhere", "sets 'lift' to \"nowhere\", which names no entity in the document. Write the id of an entity entry.")]
    [InlineData("shuttle", "sets 'lift' to entity \"shuttle\", a Shuttle, but the member takes Lift. Write the id of an entity that is a Lift.")]
    public void AReferenceNamingNoEntityItsMemberTakes_FailsTheLoad(string target, string fix)
    {
        string entries = $$$"""
            {"type": "floor-switch", "x": 0, "y": 0, "lift": "{{{target}}}"},
            {"id": "shuttle", "type": "shuttle", "x": 0, "y": 0}
            """;

        GeneratorHarness.AssertLoadRefused(() => Composed(entries), "scene document 'scenes/room': entities[0] ('floor-switch' at (0, 0)) ", fix);
    }

    // One spelling per kind: a mandatory reference is C#'s required, and Required = true is for every other member.
    [Fact]
    public void RequiredTrueOnAReference_FailsAtTheMember()
    {
        string source = $$"""
            {{GeneratorHarness.Preamble}}

            public sealed class Lift(EntitySpawn spawn) : Entity(spawn);

            public sealed class Door(EntitySpawn spawn) : Entity(spawn)
            {
                [Authorable(Required = true)]
                public Lift Lift { get; set; }
            }
            """;

        Diagnostic refused = Assert.Single(GeneratorHarness.Errors(GeneratorHarness.Compile(source).Diagnostics));
        Assert.Equal("CAP041", refused.Id);
        Assert.EndsWith("Drop Required = true and write C#'s required instead", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Composes the room through the generated registry.
    private static Scene Composed(string entries) => GeneratorHarness.Composed(Registry.Value, Entities(entries));
}
