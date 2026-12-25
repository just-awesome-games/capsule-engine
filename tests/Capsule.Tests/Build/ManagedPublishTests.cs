namespace Capsule.Tests.Build;

// A shell's shipping publish fails when nothing chose whether it uses NativeAOT.
public sealed class ManagedPublishTests
{
    [Theory]
    [InlineData("", true, true)]
    [InlineData("true", true, false)]
    [InlineData("false", true, false)]
    [InlineData("", false, false)]
    public void APublish_IsRefused_OnlyWhenItShipsAndNeverChoseNativeAot(string publishAot, bool shipping, bool fails)
    {
        using TempWorkspace workspace = new("capsule-publish-");
        string shell = workspace.Write("Shell.proj", $"""
            <Project>
              <PropertyGroup>
                <CapsuleGameShell>true</CapsuleGameShell>
                <CapsuleShipping>{shipping}</CapsuleShipping>
                <PublishAot>{publishAot}</PublishAot>
              </PropertyGroup>
              <Import Project="{Path.Combine(ToolWorkspace.Metadata("CapsuleCheckout"), "build", "Capsule.Publish.targets")}" />
              <Target Name="PrepareForPublish" />
            </Project>
            """);

        (bool succeeded, string output, _) = MsbuildRun.Of(shell, "PrepareForPublish");

        Assert.Equal(!fails, succeeded);
        Assert.Equal(fails, output.Contains("this publish leaves PublishAot unset", StringComparison.Ordinal));
    }
}
