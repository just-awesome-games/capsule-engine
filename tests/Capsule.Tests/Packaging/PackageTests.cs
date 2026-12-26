using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using Capsule.Scenes;
using Capsule.Tests.Build;

namespace Capsule.Tests.Packaging;

/// <summary>The engine's packages as pack writes them, from the build these tests run against.</summary>
public sealed class PackageTests
{
    private static readonly TimeSpan PackLimit = TimeSpan.FromMinutes(3);

    // The pure modules ship inside the package, and CapsuleReturnPureModules in its project hands them
    // to a referencing project. A module listed as a dependency would name a package that does not exist.
    // A shell's publish copies Capsule's license and its notices out of the package.
    [Fact]
    public void JagCapsule_DependsOnlyOnTheShaderTools_ShipsEveryModuleInLib_AndWhatAPublishCopiesIntoLicenses()
    {
        using ZipArchive package = Pack("Capsule", "JAG.Capsule");

        Assert.Equal(["JAG.Capsule.ShaderTools"], Dependencies(package, "JAG.Capsule").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Capsule.Core.dll", "Capsule.Physics.dll", "Capsule.Scenes.dll", "Capsule.dll"], Libraries(package));
        Assert.NotNull(package.GetEntry("LICENSE"));
        Assert.NotNull(package.GetEntry("THIRD-PARTY-NOTICES.md"));
    }

    // A game with no build project of its own runs this program from the package, on any build machine.
    [Fact]
    public void JagCapsule_CarriesTheAssetBuildWithEveryAssemblyItLoads()
    {
        using ZipArchive package = Pack("Capsule", "JAG.Capsule");

        Assert.Equal(
            ["Capsule.Build.dll", "Capsule.BuildTool.deps.json", "Capsule.BuildTool.dll", "Capsule.BuildTool.runtimeconfig.json", "Capsule.Core.dll", "Capsule.Physics.dll", "Capsule.Scenes.dll", "Capsule.dll", "StbTrueTypeSharp.dll"],
            package.Entries.Where(static entry => entry.FullName.StartsWith("tools/build/", StringComparison.Ordinal)).Select(static entry => entry.Name).Order(StringComparer.Ordinal));
    }

    // The library an importer references holds build-time code only. What every game runs is in JAG.Capsule,
    // which this package pins at its own release.
    [Fact]
    public void JagCapsuleBuild_ShipsOnlyTheBuildInLib_AndPinsJagCapsuleAtItsRelease()
    {
        using ZipArchive package = Pack("Capsule.Build", "JAG.Capsule.Build");

        Dictionary<string, string> dependencies = Dependencies(package, "JAG.Capsule.Build");
        Assert.Equal(["JAG.Capsule", "StbTrueTypeSharp"], dependencies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal($"[{Version(package, "JAG.Capsule.Build")}]", dependencies["JAG.Capsule"]);
        Assert.Equal(["Capsule.Build.dll"], Libraries(package));
        Assert.NotNull(package.GetEntry("lib/net10.0/Capsule.Build.xml"));
        Assert.DoesNotContain(package.Entries, static entry => entry.FullName.Split('/')[0] is "build" or "buildTransitive" or "tools" or "analyzers");
    }

    // Each dependency's id and version range, over every target framework group.
    private static Dictionary<string, string> Dependencies(ZipArchive package, string id) =>
        Nuspec(package, id).Descendants()
            .Where(static element => element.Name.LocalName == "dependency")
            .DistinctBy(static element => (string)element.Attribute("id")!)
            .ToDictionary(static element => (string)element.Attribute("id")!, static element => (string)element.Attribute("version")!);

    private static string Version(ZipArchive package, string id) =>
        Nuspec(package, id).Descendants().Single(static element => element.Name.LocalName == "version").Value;

    private static string[] Libraries(ZipArchive package) =>
        [.. package.Entries
            .Where(static entry => entry.FullName.StartsWith("lib/net10.0/", StringComparison.Ordinal) && entry.Name.EndsWith(".dll", StringComparison.Ordinal))
            .Select(static entry => entry.Name)
            .Order(StringComparer.Ordinal)];

    private static XDocument Nuspec(ZipArchive package, string id)
    {
        ZipArchiveEntry manifest = package.GetEntry($"{id}.nuspec")
            ?? throw new InvalidDataException($"The package holds no {id}.nuspec.");
        using Stream stream = manifest.Open();
        return XDocument.Load(stream);
    }

    // Packs the engine checkout's src/<project> without building it, in the configuration these tests
    // were built in.
    private static ZipArchive Pack(string project, string id)
    {
        string configuration = typeof(Scene).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string output = Directory.CreateTempSubdirectory("capsule-package-").FullName;

        (int exitCode, string log, string errors) = DotnetRun.Of(
            PackLimit,
            "pack", Path.Combine(ToolWorkspace.Metadata("CapsuleCheckout"), "src", project, $"{project}.csproj"),
            "--no-build", "--no-restore", "--configuration", configuration, "--output", output, "-nologo", "-nodeReuse:false");
        Assert.True(exitCode == 0, $"dotnet pack of {id} failed. Build the solution in {configuration} first.{Environment.NewLine}{log}{errors}");

        // Read whole. The directory goes before the assertions run.
        MemoryStream bytes = new(File.ReadAllBytes(Directory.EnumerateFiles(output, $"{id}.*.nupkg").Single()));
        Directory.Delete(output, recursive: true);
        return new ZipArchive(bytes, ZipArchiveMode.Read);
    }
}
