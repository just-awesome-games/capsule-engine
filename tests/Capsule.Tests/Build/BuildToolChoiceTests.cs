using System.Text.Json;

namespace Capsule.Tests.Build;

// Which program builds a game's assets: Capsule's own, or the one build project its logic project references.
public sealed class BuildToolChoiceTests
{
    private const string Release = "1.0.0-rc.1";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGame_RunsCapsulesProgram_UnlessItReferencesABuildProject(bool fromClone)
    {
        Assert.Equal("Capsule.BuildTool", Chosen(Check(fromClone)));
        Assert.Equal("Game.Build", Chosen(Check(fromClone, ("Game.Build", Release))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASecondBuildProject_IsRefused(bool fromClone)
    {
        (bool succeeded, string log) = Check(fromClone, ("Game.Build", Release), ("Second.Build", Release));

        Assert.False(succeeded);
        Assert.Contains("runs one asset build and found 2", log, StringComparison.Ordinal);
    }

    // Two prereleases of one version differ only in the text their assemblies carry.
    [Fact]
    public void ABuildProject_OnAnotherReleaseThanTheGame_IsRefused()
    {
        (bool succeeded, string log) = Check(fromClone: false, ("Game.Build", "1.0.0-rc.2"));

        Assert.False(succeeded);
        Assert.Contains("are on two releases of Capsule", log, StringComparison.Ordinal);
    }

    private static string? Chosen((bool Succeeded, string Log) run)
    {
        Assert.True(run.Succeeded, run.Log);

        return Assert.Single(JsonElement.Parse(run.Log).GetProperty("Items").GetProperty("CapsuleBuildTool").EnumerateArray()).GetProperty("Filename").GetString();
    }

    // Checks the build tool of a logic project on an engine clone or on the package of `Release`, which references
    // each build project named, on the release beside it. The stand-in target hands back each one's assembly as
    // the SDK's does.
    private static (bool Succeeded, string Log) Check(bool fromClone, params (string Name, string Release)[] buildProjects)
    {
        using TempWorkspace workspace = new("capsule-choice-");
        workspace.Write("package/build/Capsule.Assets.targets", File.ReadAllText(Path.Combine(ToolWorkspace.Metadata("CapsuleCheckout"), "build", "Capsule.Assets.targets")));
        workspace.Write("package/lib/net10.0/Capsule.dll", Release);
        workspace.Write("package/tools/build/Capsule.dll", Release);
        foreach ((string name, string release) in buildProjects)
        {
            workspace.Write($"{name}/Capsule.dll", release);
        }

        string logic = workspace.Write("Logic.proj", $"""
            <Project>
              <PropertyGroup>
                <CapsuleGameLogic>true</CapsuleGameLogic>
                <CapsuleSourceRoot>{(fromClone ? workspace.Root : string.Empty)}</CapsuleSourceRoot>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="Library/Library.csproj" />
                {string.Concat(buildProjects.Select(static project => $"""<ProjectReference Include="{project.Name}/{project.Name}.csproj" OutputItemType="CapsuleBuildTool" />"""))}
              </ItemGroup>
              <Import Project="package/build/Capsule.Assets.targets" />
              <Target Name="ResolveProjectReferences">
                <ItemGroup>
                  <CapsuleBuildTool Include="@(ProjectReference->WithMetadataValue('OutputItemType', 'CapsuleBuildTool')->'%(RelativeDir)%(Filename).dll')" />
                </ItemGroup>
              </Target>
            </Project>
            """);

        (bool succeeded, string output, string errors) = MsbuildRun.Of(logic, "CapsuleCheckBuildTool", "-getItem:CapsuleBuildTool");

        return (succeeded, output + errors);
    }
}
