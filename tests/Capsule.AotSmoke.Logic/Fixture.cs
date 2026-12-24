using System.Text.Json;
using System.Text.Json.Serialization;

namespace Capsule.AotSmoke.Logic;

// How many times the smoke has run over one saves directory: the document a second process reads
// back from the first, which is the whole persistence path under NativeAOT.
public sealed record RunCounter(int Runs);

// The game's own source-generated context, declared beside its keys. The store never sees it.
[JsonSerializable(typeof(RunCounter))]
public sealed partial class SmokeJsonContext : JsonSerializerContext;

public static class SmokeSaves
{
    public static readonly SaveKey<RunCounter> Runs = new("runs", SmokeJsonContext.Default.RunCounter, new RunCounter(0));
}

public static class FixtureInput
{
    public static readonly InputAction Quit = new("quit");
}

// The smoke's game scene, which binds its input as the run starts.
public sealed class FixtureGame : Scene
{
    protected override void OnStart() => Run.Input.Bind(FixtureInput.Quit, Key.Escape);
}

[TypeKey("scenes/fixture")]
public sealed class FixtureScene(SceneContent content) : Scene(content)
{
    // What the last scene start read, for the shell to check after the run: a fixture's static.
    public static int? RunsRead { get; private set; }

    protected override void OnStart()
    {
        Camera.ViewportSize = new Vector2(16f, 16f);
        Add(new FixtureLabel(new Vector2(-6f, -6f)));

        RunCounter counter = Run.Saves.Read(SmokeSaves.Runs);
        RunsRead = counter.Runs;
        Run.Saves.Write(SmokeSaves.Runs, new RunCounter(counter.Runs + 1));
    }

    protected override void OnStep(in StepContext context)
    {
        if (context.Input.WasPressed(FixtureInput.Quit))
        {
            Run.RequestExit();
        }
    }
}

// Two glyphs of the generated font registry, drawn under NativeAOT: the whole font path from the
// build-read '.fnt' to a shipped page.
public sealed class FixtureLabel : Entity
{
    public const string Text = "AB";

    public const int Glyphs = 2;

    public FixtureLabel(Vector2 position)
        : base(position) =>
        Add(new Label(CapsuleAssets.Fonts.MenuFont, Text));
}

// A scene whose only preload is the texture its own code names, which the assembly's generated module initializer
// records before the class first runs.
public sealed class NamingScene : Scene
{
    public static TextureHandle Named => CapsuleAssets.Textures.KeptTexture;
}

public sealed class FixtureEntity : Entity
{
    private static readonly Sprite Visual = new(CapsuleAssets.Textures.PixelTexture, new TextureRegion(0, 0, 1, 1));

    public FixtureEntity(EntitySpawn spawn)
        : base(spawn) =>
        Add(new SpriteRenderer(Visual));
}

// The authorable members NativeAOT can break: a private field and a generic base's member, which the generated
// [UnsafeAccessor] setters reach, a type read through the converter its declaration names, and an entity
// reference. The constructor reads every one of them but the reference, which OnStart reads.
public sealed class Beacon : Signal<string>
{
    public const string Expected = "cave>vault 3 12";

    [Authorable]
    private int _charge = 1;

    // What the last constructed beacon read, for the shell to check after the run.
    public static string? Read { get; private set; }

    // Whether the last started beacon held the entity its entry names and is nested in, for the shell to check after the run.
    public static bool Anchored { get; private set; }

    [Authorable(Required = true)]
    public Route Route { get; set; }

    [Authorable]
    public required FixtureEntity Anchor { get; set; }

    public Beacon(EntitySpawn spawn)
        : base(spawn) =>
        Read = FormattableString.Invariant($"{Route.From}>{Route.To} {Band} {_charge * 4}");

    protected override void OnStart() => Anchored = Anchor is not null && Anchor == Parent;
}

public abstract class Signal<T> : Entity
    where T : class
{
    [Authorable]
    public int Band { get; protected set; } = 1;

    protected Signal(EntitySpawn spawn)
        : base(spawn)
    {
    }
}

[JsonConverter(typeof(RouteConverter))]
public readonly record struct Route(string From, string To);

public sealed class RouteConverter : JsonConverter<Route>
{
    public override Route Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string[] ends = (reader.GetString() ?? string.Empty).Split('>');

        return ends.Length == 2 ? new Route(ends[0], ends[1]) : throw new JsonException("Write a route as from>to.");
    }

    public override void Write(Utf8JsonWriter writer, Route value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.From + ">" + value.To);
    }
}
