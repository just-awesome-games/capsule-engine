using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Generators;
using Capsule.Tests.Tiles;
using Capsule.Tiles;

namespace Capsule.Tests.Allocation;

// A level's first load parses its document and composes it, and no earlier load paid for either. Each test loads
// one document first, which keeps compiling the code out of the count, and then measures a second, new document.
public sealed class FirstComposeAllocationTests(ITestOutputHelper output)
{
    private const int Entries = 1_000;
    private const int TileTypes = 1_000;

    private const string Game = """
        #nullable enable
        using System.Numerics;
        using Capsule.Rendering;
        using Capsule.Scenes;

        namespace Game;

        public sealed class Marker(EntitySpawn spawn) : Entity(spawn)
        {
            [Authorable(Required = true)]
            public Vector2 Size { get; private set; }

            [Authorable]
            public int Period { get; private set; }

            [Authorable]
            public ColorRgba Glow { get; private set; }

            [Authorable]
            public Marker? Next { get; set; }
        }
        """;

    private static readonly Lazy<SceneRegistry> Registry = new(static () => GeneratorHarness.Registry(GeneratorHarness.Compile(Game)));

    // An entry authoring the same keys as the one before it shares its array of them, and the entries' reads note
    // what they asked for in tables their composition shares. What is left is its id, its values, its entity and child list,
    // its placement, and one slot each for its keys and its reference until the composition finishes.
    [Fact]
    public void LoadingADocumentOfAuthoredEntries_AllocatesUnderABudgetAnEntry()
    {
        StringBuilder entries = new();
        for (int index = 1; index <= Entries; index++)
        {
            entries.Append(CultureInfo.InvariantCulture, $$"""{"id": "marker-{{index}}", "type": "marker", "x": {{index}}, "y": 8, "size": [16, 24], "period": {{index % 90}}, "glow": "#ff8000", "next": "marker-{{(index % Entries) + 1}}"},""");
        }

        string document = $$"""{"entities": [{{entries.ToString().TrimEnd(',')}}]}""";

        Report("a document of authored entries", document, Entries, budget: Entries * 1_420);
    }

    // A set's tiles that author the same keys in a row share one array of them, and its maps read it once.
    [Fact]
    public void LoadingATileSet_AllocatesUnderABudgetATile()
    {
        string tiles = string.Join(", ", Enumerable.Range(1, TileTypes).Select(static index => $"\"t{index}\": {{\"layer\": \"solid\", \"oneWay\": true}}"));

        Report(
            "a set of tiles",
            """{"entities": [{"type": "tile-map", "tiles": "floor.tilemap.json"}]}""",
            TileTypes,
            budget: TileTypes * 1_550,
            TileFixtures.Files("{\"tileSize\": 16, \"tiles\": {" + tiles + "}}", ("floor", TileFixtures.Map(1, 1, static (_, _) => "t1"))));
    }

    private static void Load(byte[] document, IReadOnlyDictionary<string, string>? tileFiles)
    {
        SceneDocument read = tileFiles is null ? SceneDocumentJson.Read(document) : SceneDocument.Parse(Encoding.UTF8.GetString(document), tileFiles);
        _ = Registry.Value.Create(new SceneKey("scenes/level"), read);
    }

    // Loads document once to warm, then measures loading a copy of it, parse and composition both.
    private void Report(string label, string document, int count, long budget, IReadOnlyDictionary<string, string>? tileFiles = null)
    {
        Load(Encoding.UTF8.GetBytes(document), tileFiles);

        byte[] utf8 = Encoding.UTF8.GetBytes(document);
        long before = StepMeasurement.Start();
        Load(utf8, tileFiles);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine(FormattableString.Invariant($"{label}: {bytes} bytes for {count}, {bytes / count} each, budget {budget / count} each"));
        Assert.True(bytes <= budget, FormattableString.Invariant($"{label} allocated {bytes} bytes for {count}, over its budget of {budget}."));
    }
}
