using System.Collections.Immutable;
using System.Reflection;
using Capsule.Build;
using Capsule.Build.Shaders;
using Capsule.Build.Textures;
using Capsule.Tests.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Capsule.Tests.Build;

/// <summary>
/// A game's project directory as the build sees it: files authored under <c>Assets/</c>, one run on the
/// command line the targets would pass, and what that run left under <c>obj/capsule/</c>.
/// </summary>
/// <remarks>
/// The directory is a temporary one of its own, which every run names as its project directory. No run reads the
/// working directory, and workspaces run in parallel.
/// </remarks>
internal sealed class ToolWorkspace : IDisposable
{
    /// <summary>The output directory every run names, relative to the workspace.</summary>
    internal const string Out = "obj/capsule";

    internal const string Imported = Out + "/imported/";

    /// <summary>The shader tools this test project restored, which every run names as the targets do.</summary>
    internal static readonly ShaderTools ShaderTools = new(Metadata("CapsuleShaderTools"));

    // The engine assemblies generated source names, beside the platform's.
    private static readonly ImmutableArray<MetadataReference> GameReferences =
        GeneratorHarness.Referenced(null, typeof(Capsule.Rendering.Sprite).Assembly, typeof(Capsule.Scenes.SceneKey).Assembly, typeof(object).Assembly);

    private readonly TempWorkspace _workspace = new("capsule-build-");

    /// <summary>The full path of the workspace, the project directory every run resolves its paths against.</summary>
    internal string Root => _workspace.Root;

    /// <summary>The asset root every run names, relative to the workspace.</summary>
    internal string Assets { get; set; } = "Assets";

    /// <summary>The shader tools every run names, which the targets would pass.</summary>
    internal ShaderTools Tools { get; set; } = ShaderTools;

    /// <summary>What the game's build project configures on every run.</summary>
    internal Func<CapsuleBuild, CapsuleBuild> Configure { get; set; } = static build => build;

    /// <summary>Called with each line the run writes to its output stream, as the run writes it.</summary>
    internal Action<string>? Watch { get; set; }

    /// <summary>What the last run wrote to its error stream.</summary>
    internal string Errors { get; private set; } = string.Empty;

    /// <summary>What the last run wrote to its output stream.</summary>
    internal string Output { get; private set; } = string.Empty;

    /// <summary>The <c>CapsuleAssets</c> source the last successful run generated.</summary>
    internal string Generated => File.ReadAllText(Full(Out + "/CapsuleAssets.g.cs"));

    /// <summary>The name of every derivation the last run ran, as <c>textures: Assets/hero.png</c>, in the order it ran them.</summary>
    internal string[] Built =>
        [.. Output.Split(Environment.NewLine)
            .Select(static line => line.Split(": built ", 2))
            .Where(static parts => parts.Length == 2)
            .Select(static parts => $"{parts[0]}: {parts[1]}")];

    /// <summary>Every shipped path, as the game finds it below <c>assets/</c>.</summary>
    internal string[] Shipped =>
        Path.Combine(Root, Out, "assets") is var shipped && Directory.Exists(shipped)
            ? [.. Directory.EnumerateFiles(shipped, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(shipped, path).Replace('\\', '/'))
                .Order(StringComparer.Ordinal)]
            : [];

    /// <summary>The full path of <paramref name="relativePath"/> inside the workspace, which a test reads, writes or names to code outside the build.</summary>
    /// <remarks>It creates nothing on disk, and a test can assert a directory is absent.</remarks>
    internal string Full(string relativePath) => Path.GetFullPath(relativePath, Root);

    /// <summary>Writes <paramref name="text"/> at <paramref name="name"/> inside the workspace and returns its full path.</summary>
    internal string Write(string name, string text) => _workspace.Write(name, text);

    /// <summary>Writes <paramref name="bytes"/> at <paramref name="name"/> inside the workspace and returns its full path.</summary>
    internal string Write(string name, byte[] bytes)
    {
        string path = _workspace.PathTo(name);
        File.WriteAllBytes(path, bytes);

        return path;
    }

    /// <summary>An opaque PNG whose texels are a fixed function of position and seed.</summary>
    internal string WritePng(string name, int width, int height, int seed = 1)
    {
        byte[] texels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            texels[i * 4] = (byte)(i * seed);
            texels[(i * 4) + 3] = 255;
        }

        return WritePng(name, texels, width, height);
    }

    /// <summary>A PNG of straight-alpha RGBA <paramref name="texels"/>.</summary>
    internal string WritePng(string name, byte[] texels, int width, int height)
    {
        using MemoryStream png = new();
        PngWriter.Write(texels, width, height, 4, png);

        return Write(name, png.ToArray());
    }

    /// <summary>An 8-bit greyscale PNG, as an r8 texture is authored.</summary>
    internal string WriteGreyPng(string name, int width, int height)
    {
        byte[] values = [.. Enumerable.Range(0, width * height).Select(static i => (byte)(i * 17))];
        using MemoryStream png = new();
        PngWriter.Write(values, width, height, 1, png);

        return Write(name, png.ToArray());
    }

    /// <summary>A workspace holding each file at its path under <c>Assets/</c>, a null text as a one-texel PNG.</summary>
    internal static ToolWorkspace Authored(params IEnumerable<(string Path, string? Text)> files)
    {
        ToolWorkspace workspace = new();
        foreach ((string path, string? text) in files)
        {
            _ = text is null ? workspace.WritePng("Assets/" + path, 1, 1) : workspace.Write("Assets/" + path, text);
        }

        return workspace;
    }

    /// <summary>Runs the build once over <paramref name="files"/>, as <see cref="Authored"/> writes them, and hands back what its failure reported.</summary>
    internal static string Refused(params IEnumerable<(string Path, string? Text)> files)
    {
        using ToolWorkspace workspace = Authored(files);

        return workspace.Fail();
    }

    /// <summary>Generated <paramref name="sources"/> compiled with no warning and loaded as the game runs them. A member hands back what it declares.</summary>
    internal static Assembly Loaded(params string[] sources)
    {
        CSharpCompilation game = CSharpCompilation.Create(
            "GeneratedSpecs",
            [.. sources.Select(static source => CSharpSyntaxTree.ParseText(source))],
            GameReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(game.GetDiagnostics().Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));

        return GeneratorHarness.Loaded(game);
    }

    /// <summary>Runs the build over <c>Assets/</c>, with <paramref name="options"/> between the paths and the shader tools and formats the targets always pass.</summary>
    /// <returns>The run's exit code.</returns>
    internal int Run(params string[] options)
    {
        StringWriter output = new WatchedWriter(Watch);
        StringWriter error = new();
        CapsuleBuild build = Configure(CapsuleBuild.Configure(["--assets", Path.GetFullPath(Assets, Root), "--out", Out, .. options, "--shader-tools", Tools.Package, .. Tools.Further.SelectMany(static further => (string[])["--shader-format", $"{further.Format}={further.Tool}"])]));
        build.ProjectDirectory = Root;
        int exitCode = build.Run(output, error);
        Output = output.ToString();
        Errors = error.ToString();

        return exitCode;
    }

    /// <summary>Runs, and asserts the run succeeded.</summary>
    internal void Succeed(params string[] options) =>
        Assert.True(Run(options) == 0, Errors);

    /// <summary>Runs, asserts the run failed, and hands back what it reported.</summary>
    internal string Fail(params string[] options)
    {
        Assert.Equal(1, Run(options));

        return Errors;
    }

    /// <summary>The value of the test assembly's metadata <paramref name="key"/>, which the test project sets.</summary>
    internal static string Metadata(string key) =>
        typeof(ToolWorkspace).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value!;

    public void Dispose() => _workspace.Dispose();

    private sealed class WatchedWriter(Action<string>? watch) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            watch?.Invoke(value ?? string.Empty);
        }
    }
}
