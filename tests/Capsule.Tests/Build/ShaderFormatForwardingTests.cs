using System.Text.Json;

namespace Capsule.Tests.Build;

// A shell hands its platform module's shader formats to the projects it references.
public sealed class ShaderFormatForwardingTests
{
    // Every reference outside the engine's modules takes the formats, a game's own project named like an engine module
    // among them. The engine's modules, known by their path in the clone, take none.
    [Fact]
    public void AShell_ForwardsItsFormatsToEveryReferenceButTheEnginesModules()
    {
        string checkout = ToolWorkspace.Metadata("CapsuleCheckout");
        string modules = Path.Combine(checkout, "src") + Path.DirectorySeparatorChar;
        using TempWorkspace workspace = new("capsule-forward-");
        string shell = workspace.Write("Shell.proj", $"""
            <Project>
              <PropertyGroup>
                <CapsuleGameShell>true</CapsuleGameShell>
                <CapsuleSourceModulesDirectory>{modules}</CapsuleSourceModulesDirectory>
              </PropertyGroup>
              <ItemGroup>
                <CapsuleShaderFormat Include="console" Tool="convert" />
                <ProjectReference Include="Logic/Capsule.csproj" />
                <ProjectReference Include="{modules}Capsule.Runtime/Capsule.Runtime.csproj" />
              </ItemGroup>
              <Import Project="{Path.Combine(checkout, "build", "Capsule.Assets.targets")}" />
            </Project>
            """);

        Dictionary<string, bool> forwarded = References(shell);

        Assert.Equal(2, forwarded.Count);
        Assert.True(forwarded["Capsule.csproj"]);
        Assert.False(forwarded["Capsule.Runtime.csproj"]);
    }

    // Runs the forwarding target on `project`, and returns whether each reference, by file name, took the formats.
    private static Dictionary<string, bool> References(string project)
    {
        (bool succeeded, string output, string errors) = MsbuildRun.Of(project, "CapsuleForwardShaderFormats", "-getItem:ProjectReference");
        Assert.True(succeeded, output + errors);
        using JsonDocument items = JsonDocument.Parse(output);

        return items.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray().ToDictionary(
            static item => item.GetProperty("Filename").GetString() + item.GetProperty("Extension").GetString(),
            static item => item.TryGetProperty("AdditionalProperties", out JsonElement properties) && properties.GetString()!.Contains("CapsuleShaderFormatTools=console=convert", StringComparison.Ordinal));
    }
}
