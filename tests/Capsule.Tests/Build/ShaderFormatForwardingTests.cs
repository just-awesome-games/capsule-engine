using System.Diagnostics;
using System.Text.Json;

namespace Capsule.Tests.Build;

// A shell hands its platform module's shader formats to the projects it references.
public sealed class ShaderFormatForwardingTests
{
    private static readonly TimeSpan EvaluateLimit = TimeSpan.FromMinutes(1);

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
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in (string[])["msbuild", project, "-t:CapsuleForwardShaderFormats", "-getItem:ProjectReference", "-nologo", "-nodeReuse:false"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process evaluate = Process.Start(start)!;
        Task<string> output = evaluate.StandardOutput.ReadToEndAsync();
        Task<string> errors = evaluate.StandardError.ReadToEndAsync();
        if (!evaluate.WaitForExit(EvaluateLimit))
        {
            evaluate.Kill(entireProcessTree: true);
            Assert.Fail($"dotnet msbuild ran past {EvaluateLimit.TotalMinutes} minute.");
        }

        Assert.True(evaluate.ExitCode == 0, $"dotnet msbuild failed.{Environment.NewLine}{output.Result}{errors.Result}");
        using JsonDocument items = JsonDocument.Parse(output.Result);

        return items.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray().ToDictionary(
            static item => item.GetProperty("Filename").GetString() + item.GetProperty("Extension").GetString(),
            static item => item.TryGetProperty("AdditionalProperties", out JsonElement properties) && properties.GetString()!.Contains("CapsuleShaderFormatTools=console=convert", StringComparison.Ordinal));
    }
}
