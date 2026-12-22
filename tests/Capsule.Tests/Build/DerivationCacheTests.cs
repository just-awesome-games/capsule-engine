using Capsule.Build;
using Capsule.Build.Caching;

namespace Capsule.Tests.Build;

/// <summary>
/// The derivation cache across runs over one output directory: what a run reuses, what it derives
/// again, and that a reused derivation hands on exactly what running it would.
/// </summary>
public sealed class DerivationCacheTests
{
    private const string Hero = "Assets/Textures/hero.png";

    private const string Room = "Assets/Scenes/room.scene.json";

    // Every cached kind. The generated code a reused run renders is rendered from every kind's kept facts.
    [Fact]
    public void ARunOverAnUnchangedTree_DerivesNothingAndGeneratesWhatTheFirstRunDid()
    {
        using ToolWorkspace workspace = Small();
        workspace.WriteGreyPng("Assets/glow.png", 4, 3);
        workspace.Write("Assets/glow.png.config.json", """{ "format": "r8" }""");
        workspace.WritePng("Assets/Sprites/packed.png", 4, 3);
        workspace.Write("Assets/Sprites/packed.png.config.json", """{ "atlas": "game" }""");
        workspace.Write("Assets/game.atlas.json", "{}");
        workspace.Write("Assets/Audio/hum.wav", AudioProbeFixtures.Wav(1, 16, 8000, 800, loop: (100, 700)));
        workspace.Write("Assets/Sprites/prop.sheet.json", """{ "texture": "sprites/packed.png", "sockets": [ { "name": "hand" } ], "frames": [ { "name": "a", "x": 0, "y": 0, "width": 2, "height": 2, "pivot": [1, 0.5], "sockets": { "hand": [0, 1.5] } } ], "clips": [ { "name": "idle", "loop": true, "frames": [ { "frame": "a", "ticks": 6 } ] } ] }""");
        workspace.Write("Assets/Fonts/menu.fnt", FontBuildTests.Menu);
        workspace.WritePng("Assets/Fonts/menu.png", 8, 8);
        workspace.Write("Assets/Shaders/tint.fx", "float Amount;\nfloat4 Fragment(SpritePixel pixel)\n{\n    return pixel.Texel * pixel.Tint * Amount;\n}\n");
        workspace.Succeed();
        string generated = workspace.Generated;
        string[] shipped = workspace.Shipped;

        workspace.Succeed();

        Assert.Empty(workspace.Built);
        Assert.Equal(generated, workspace.Generated);
        Assert.Equal(shipped, workspace.Shipped);
    }

    [Fact]
    public void AnEditedSource_IsTheOnlyDerivationRunAgain()
    {
        using ToolWorkspace workspace = Small();
        workspace.Succeed();

        workspace.Write(Room, """{"entities": []}""");
        workspace.Succeed();

        Assert.Equal(["scenes: " + Room], workspace.Built);
    }

    // A derivation whose shipped file went missing is run again, whatever its entry says.
    [Fact]
    public void AReusedOutputDeletedSinceTheLastRun_IsDerivedAgain()
    {
        using ToolWorkspace workspace = Small();
        workspace.Succeed();

        File.Delete(workspace.Full(ToolWorkspace.Out + "/assets/textures/hero.png"));
        workspace.Succeed();

        Assert.Equal(["textures: " + Hero], workspace.Built);
        Assert.Contains("textures/hero.png", workspace.Shipped);
    }

    // A checkout rewrites write times and leaves the bytes alone.
    [Fact]
    public void ATouchThatChangesNoByte_DerivesNothing()
    {
        using ToolWorkspace workspace = Small();
        workspace.Succeed();

        foreach (string file in Directory.EnumerateFiles(workspace.Full("Assets"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }

        workspace.Succeed();

        Assert.Empty(workspace.Built);
    }

    // An edit within the tick the last run started in keeps the file's length and write time. Only a
    // file written strictly earlier than that start keeps its recorded hash.
    [Fact]
    public void AnEditNoEarlierThanTheLastRunsStart_IsHashedAgain()
    {
        using ToolWorkspace workspace = Small();
        workspace.Succeed();
        DateTime written = File.GetLastWriteTimeUtc(workspace.Full(Room));
        workspace.Write(Room, File.ReadAllText(workspace.Full(Room)).Replace("\"hp\": 3", "\"hp\": 4", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(workspace.Full(Room), written);

        Started(workspace, written.AddTicks(1));
        workspace.Succeed();
        Assert.Empty(workspace.Built);

        Started(workspace, written);
        workspace.Succeed();
        Assert.Equal(["scenes: " + Room], workspace.Built);
    }

    [Theory]
    [InlineData("Assets/Scenes/room.note")]
    [InlineData("Shared/room.txt")]
    public void AFileSavedWhileItIsDerived_IsDerivedAgain(string read)
    {
        using ToolWorkspace workspace = new();
        const string Saved = """{"entities": [ ]}""";
        workspace.Write("Assets/Scenes/room.note", ImportTests.Scene);
        workspace.Write(read, ImportTests.Scene);
        workspace.Configure = build => build.AddImporter(new SavingImporter(read, () => workspace.Write(read, Saved)));
        workspace.Succeed();

        workspace.Succeed();

        Assert.Equal(Saved, File.ReadAllText(workspace.Full(ToolWorkspace.Imported + "Scenes/room.scene.json")));
    }

    [Fact]
    public void AChangedBuildOfTheDerivingCode_DerivesEverythingAgain()
    {
        using ToolWorkspace workspace = Small();
        string tool = "first";
        workspace.Configure = build =>
        {
            build.IdentifyTool = _ => tool;

            return build;
        };
        workspace.Succeed();
        string[] built = workspace.Built;

        tool = "second";
        workspace.Succeed();

        Assert.Equal(built, workspace.Built);
    }

    // A failed derivation leaves nothing that would let the next run skip it. The run still records
    // every derivation that succeeded.
    [Fact]
    public void AFailedDerivation_LeavesNoEntryAndIsAttemptedAgain()
    {
        using ToolWorkspace workspace = Small();
        workspace.Write("Assets/Audio/hum.wav", "not a wav");
        workspace.Fail();

        string errors = workspace.Fail();

        Assert.Contains("Assets/Audio/hum.wav", errors, StringComparison.Ordinal);
        Assert.Empty(workspace.Built);
        Assert.DoesNotContain("audio", Cache(workspace).Derivations.Keys);
    }

    // A write that cannot replace the cache file leaves no temporary file beside it, and leaves a concurrent
    // writer's temporary alone.
    [Fact]
    public void AFailedWrite_RemovesItsTemporaryFile()
    {
        using TempWorkspace workspace = new("capsule-cache-write-");
        string cachePath = Path.Combine(workspace.Root, DerivationCache.FileName);
        Directory.CreateDirectory(cachePath);
        string other = cachePath + ".tmp";
        File.WriteAllText(other, "another writer's");
        DerivationCache cache = DerivationCache.Read(workspace.Root, workspace.Root, DateTime.UtcNow, [], CapsuleBuild.Configure([]));

        Assert.ThrowsAny<Exception>(() => cache.Write(clean: null));
        Assert.Equal([other], Directory.GetFiles(workspace.Root, "*.tmp"));
        Assert.Equal("another writer's", File.ReadAllText(other));
    }

    // Derivations completed at once from many threads within one step are each recorded.
    [Fact]
    public void ConcurrentCompletions_RecordEveryDerivation()
    {
        using TempWorkspace workspace = new("capsule-cache-concurrent-");
        DerivationCache cache = DerivationCache.Read(workspace.Root, workspace.Root, DateTime.UtcNow, [], CapsuleBuild.Configure([]));
        const int Count = 256;

        Parallel.For(0, Count, i => cache.Complete("textures", $"Assets/t{i}.png", new DerivationJson { Stamp = $"stamp-{i}" }));
        cache.Write(clean: null);

        using FileStream file = File.OpenRead(Path.Combine(workspace.Root, DerivationCache.FileName));
        Dictionary<string, DerivationJson> entries = System.Text.Json.JsonSerializer.Deserialize(file, DerivationCacheJsonContext.Default.DerivationCacheJson)!.Derivations["textures"];
        Assert.Equal(Count, entries.Count);
        Assert.All(Enumerable.Range(0, Count), i => Assert.Equal($"stamp-{i}", entries[$"Assets/t{i}.png"].Stamp));
    }

    // Concurrent lookups for the same assembly compute its build identity once.
    [Fact]
    public void ConcurrentToolBuildLookups_IdentifyEachAssemblyOnce()
    {
        int calls = 0;
        ToolBuilds tools = new(_ =>
        {
            Interlocked.Increment(ref calls);
            return "same-build";
        });

        string[] results = new string[32];
        Parallel.For(0, results.Length, i => results[i] = tools.Of(typeof(ToolBuilds).Assembly));

        Assert.Equal(1, calls);
        Assert.All(results, static value => Assert.Equal("same-build", value));
    }

    // A clean run leaves the cache untouched on a no-op repeat, and a stray output or deleted generated file breaks it.
    [Fact]
    public void AnUnchangedCleanRun_SkipsRewritingTheCache_AndStrayOrMissingOutputsInvalidateIt()
    {
        using ToolWorkspace workspace = Small();
        DateTime older = DateTime.UtcNow.AddSeconds(-2);
        foreach (string file in Directory.EnumerateFiles(workspace.Full("Assets"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, older);
        }

        workspace.Succeed();
        string cachePath = workspace.Full(ToolWorkspace.Out + "/" + DerivationCache.FileName);
        DateTime written = File.GetLastWriteTimeUtc(cachePath);

        workspace.Succeed();

        Assert.Equal(written, File.GetLastWriteTimeUtc(cachePath));

        string stray = workspace.Full(ToolWorkspace.Out + "/assets/stray.txt");
        File.WriteAllText(stray, "leftover");
        workspace.Succeed();

        Assert.False(File.Exists(stray));

        string generated = workspace.Full(ToolWorkspace.Out + "/CapsuleAssets.g.cs");
        File.Delete(generated);
        workspace.Succeed();

        Assert.True(File.Exists(generated));
    }

    // An importer that probes a missing file outside Assets still hits the clean path until that file appears.
    [Fact]
    public void AnExternalFileProbedAbsent_KeepsTheCleanPathUntilItAppears()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Scenes/room.probe", "source");
        File.SetLastWriteTimeUtc(workspace.Full("Assets/Scenes/room.probe"), DateTime.UtcNow.AddSeconds(-2));
        workspace.Configure = static build => build.AddImporter(new ProbeImporter());
        workspace.Succeed();
        string cachePath = workspace.Full(ToolWorkspace.Out + "/" + DerivationCache.FileName);
        DateTime written = File.GetLastWriteTimeUtc(cachePath);

        workspace.Succeed();

        Assert.Equal(written, File.GetLastWriteTimeUtc(cachePath));

        workspace.Write("extra.txt", "present");
        workspace.Succeed();

        Assert.Contains("import: Assets/Scenes/room.probe", workspace.Built);
    }

    // A texture and a scene, each shipping one file.
    private static ToolWorkspace Small()
    {
        ToolWorkspace workspace = new();
        workspace.WritePng(Hero, 4, 3);
        workspace.Write(Room, """{"entities": [ { "id": 1, "type": "crate", "x": 0, "y": 0, "hp": 3 } ]}""");

        return workspace;
    }

    private static DerivationCacheJson Cache(ToolWorkspace workspace)
    {
        using FileStream file = File.OpenRead(Path.Combine(workspace.Root, ToolWorkspace.Out, DerivationCache.FileName));

        return System.Text.Json.JsonSerializer.Deserialize(file, DerivationCacheJsonContext.Default.DerivationCacheJson)!;
    }

    // Rewrites the start the last run recorded.
    private static void Started(ToolWorkspace workspace, DateTime started)
    {
        DerivationCacheJson cache = Cache(workspace);
        cache.Started = started;
        using FileStream file = File.Create(Path.Combine(workspace.Root, ToolWorkspace.Out, DerivationCache.FileName));
        System.Text.Json.JsonSerializer.Serialize(file, cache, DerivationCacheJsonContext.Default.DerivationCacheJson);
    }

    // Copies the file it reads, which is saved again as soon as it is read.
    private sealed class SavingImporter(string read, Action save) : IAssetImporter
    {
        public IReadOnlyList<string> Extensions { get; } = [".note"];

        public void Import(AssetImportContext context)
        {
            string text = context.ReadAllText(read);
            save();
            context.Write(Path.ChangeExtension(context.AssetPath, ".scene.json"), text);
        }
    }

    private sealed class ProbeImporter : IAssetImporter
    {
        public IReadOnlyList<string> Extensions { get; } = [".probe"];

        public void Import(AssetImportContext context)
        {
            string flag = context.Exists("extra.txt") ? "1" : "0";
            context.Write(Path.ChangeExtension(context.AssetPath, ".scene.json"), $$"""{"entities": [], "flag": {{flag}}}""");
        }
    }
}
