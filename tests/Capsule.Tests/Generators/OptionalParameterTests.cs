using Capsule.Scenes;
using static Capsule.Tests.Generators.GeneratorHarness;

namespace Capsule.Tests.Generators;

// A registry constructor may take optional parameters after its spawn or content, which a document's placement leaves at
// their defaults, whether generated code calls it with new or past C#'s required check.
public sealed class OptionalParameterTests
{
    private const string Game = """
        #nullable enable
        using Capsule.Scenes;

        namespace Game;

        public enum Colour { Red, Green }

        public readonly record struct Tuning(int Speed);

        public sealed class Lamp(EntitySpawn spawn, Tuning? tuning = null, float glow = 1.5f) : Entity(spawn)
        {
            public string Built { get; } = $"{tuning is null} {glow:0.0}";
        }

        // The constructor taking the spawn alone is the one a placement calls.
        public sealed class Sign : Entity
        {
            public Sign(EntitySpawn spawn)
                : base(spawn) => Built = "alone";

            public Sign(EntitySpawn spawn, int size = 1)
                : base(spawn) => Built = "sized";

            public string Built { get; }
        }

        // Only a derived type sees the constructor taking the spawn alone. A placement calls the other.
        public class Post : Entity
        {
            protected Post(EntitySpawn spawn)
                : base(spawn) => Built = "derived";

            public Post(EntitySpawn spawn, int height = 2)
                : base(spawn) => Built = $"{height}";

            public string Built { get; }
        }

        public sealed class Switch(
            in EntitySpawn spawn,
            Tuning? tuning = null,
            Tuning plain = default,
            int? count = -3,
            float scale = 0.1f,
            Colour colour = Colour.Green,
            string @class = "a \"b\"",
            char letter = '\'') : Entity(spawn)
        {
            [Authorable]
            public required Lamp Lamp { get; init; }

            public string Built { get; } = $"{tuning is null} {plain.Speed} {count} {scale == 0.1f} {colour} {@class} {letter}";
        }

        public abstract class Hall : Scene
        {
            protected Hall(SceneContent content, int depth = 4)
                : base(content) => Depth = depth;

            public int Depth { get; }
        }

        public sealed class Attic(SceneContent content, int depth = 7) : Scene(content)
        {
            [Authorable]
            public required Lamp Lamp { get; init; }

            public int Depth { get; } = depth;
        }
        """;

    private const string Lamp = """{"id": 1, "type": "lamp", "x": 0, "y": 0}""";

    private static readonly Lazy<SceneRegistry> Registry = new(static () => GeneratorHarness.Registry(GeneratorHarness.CompileAgainstSources(
        Game,
        logic: true,
        ("scenes/room.scene.json", Entities(Lamp)),
        ("scenes/cellar.scene.json", $$"""{"baseScene": "hall", "entities": [{{Lamp}}]}"""),
        ("attic.scene.json", $$"""{"lamp": 1, "entities": [{{Lamp}}]}"""))));

    [Theory]
    [InlineData("""{"id": 2, "type": "lamp", "x": 0, "y": 0}""", "True 1.5")]
    [InlineData("""{"id": 2, "type": "sign", "x": 0, "y": 0}""", "alone")]
    [InlineData("""{"id": 2, "type": "post", "x": 0, "y": 0}""", "2")]
    [InlineData("""{"id": 2, "type": "switch", "x": 0, "y": 0, "lamp": 1}""", "True 0 -3 True Green a \"b\" '")]
    public void APlacement_LeavesOptionalParametersAtTheirDefaults(string placed, string built)
    {
        Entity entity = Composed(Registry.Value, Entities($"{Lamp}, {placed}")).Entities.ToArray()[1];

        Assert.Equal(built, Member(entity, "Built"));
    }

    [Theory]
    [InlineData("scenes/cellar", """{"baseScene": "hall", "entities": []}""", 4)]
    [InlineData("attic", """{"lamp": 1, "entities": [{"id": 1, "type": "lamp", "x": 0, "y": 0}]}""", 7)]
    public void ADocumentsScene_LeavesOptionalParametersAtTheirDefaults(string key, string document, int depth) =>
        Assert.Equal(depth, Member(Composed(Registry.Value, document, key), "Depth"));
}
