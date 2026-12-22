using Capsule.Tests.Documents;

namespace Capsule.Tests.Build;

/// <summary>
/// A shader includes <c>.fxh</c> files of shared code by a path relative to itself, read as a C preprocessor reads them.
/// An error reports the file and line it is in, and changing an included file rebuilds every shader including it.
/// </summary>
public sealed class ShaderIncludeBuildTests
{
    private const string Luminance = """
        #pragma once
        float Amount;

        float Luminance(float3 color)
        {
            return dot(color, float3(0.299, 0.587, 0.114));
        }
        """;

    private const string Grey = """
        #include "Common/luminance.fxh"

        float4 Fragment(SpritePixel pixel)
        {
            float4 color = pixel.Texel * pixel.Tint;
            color.rgb = lerp(color.rgb, Luminance(color.rgb).xxx, Amount);
            return color;
        }
        """;

    // Two shaders share a file, one reaching it twice through another file, past comments, a continued condition and a
    // skipped branch naming a file that is not there. The shared file's parameters are each shader's own.
    [Fact]
    public void ShadersSharingAFile_EachBuildWithItsParameters()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/Common/luminance.fxh", Luminance);
        workspace.Write("Assets/Shaders/Common/tone.fxh", "#pragma once\n#include \"luminance.fxh\"\n\nfloat Tone(float3 color) { return Luminance(color) * Amount; }\n");
        workspace.Write("Assets/Shaders/grey.fx", Grey);
        workspace.Write("Assets/Shaders/Effects/tone.fx", """
            #include "../Common/luminance.fxh" /* the weights
               and the amount */
            /* shared */ #include "../Common/tone.fxh"
            #if 1 && \
                0
            #include "missing.fxh"
            /* optional */ #endif
            float4 Fragment(SpritePixel pixel) { return pixel.Texel * Tone(pixel.Tint.rgb); }
            """);

        workspace.Succeed();

        Assert.Contains("""new global::Capsule.Rendering.Shader("shaders/grey", new global::Capsule.Rendering.ShaderParameter("Amount", global::Capsule.Rendering.ShaderParameterKind.Float));""", workspace.Generated, StringComparison.Ordinal);
        Assert.Contains("""new global::Capsule.Rendering.Shader("shaders/effects/tone", new global::Capsule.Rendering.ShaderParameter("Amount", global::Capsule.Rendering.ShaderParameterKind.Float));""", workspace.Generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Common", string.Join('\n', workspace.Shipped), StringComparison.Ordinal);
    }

    // A shader and the file it includes, each saved as UTF-16 with its byte order mark, build as UTF-8 ones do on
    // Windows. DXC reads UTF-16 nowhere else.
    [Fact]
    public void AShaderAndItsIncludeInUtf16_BuildOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DXC reads UTF-16 only on Windows.");
        using ToolWorkspace workspace = new();
        Directory.CreateDirectory(workspace.Full("Assets/Shaders/Common"));
        File.WriteAllText(workspace.Full("Assets/Shaders/grey.fx"), Grey, System.Text.Encoding.Unicode);
        File.WriteAllText(workspace.Full("Assets/Shaders/Common/luminance.fxh"), Luminance, System.Text.Encoding.Unicode);

        workspace.Succeed();

        Assert.Contains("""new global::Capsule.Rendering.Shader("shaders/grey", new global::Capsule.Rendering.ShaderParameter("Amount", global::Capsule.Rendering.ShaderParameterKind.Float));""", workspace.Generated, StringComparison.Ordinal);
    }

    // An error inside an included file names that file and line, and one after a skipped include names the shader's own
    // line.
    [Theory]
    [InlineData("float Luminance(float3 color)\n{\n    return dot(color, Weights);\n}\n", "Assets/Shaders/Common/luminance.fxh(3,23): error : use of undeclared identifier 'Weights'")]
    [InlineData(Luminance, "Assets/Shaders/grey.fx(9,59): error : use of undeclared identifier 'Amount'")]
    public void AnError_IsReportedAtItsOwnFileAndLine(string included, string failure)
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/Common/luminance.fxh", included.Replace("float Amount;", string.Empty, StringComparison.Ordinal));
        workspace.Write("Assets/Shaders/Common/unused.fxh", "float Unused;\nfloat Twice;\n");
        workspace.Write("Assets/Shaders/grey.fx", "#if 0\n#include \"Common/unused.fxh\"\n#endif\n" + Grey);

        Assert.Contains(failure, workspace.Fail(), StringComparison.Ordinal);
    }

    [Fact]
    public void ChangingAnIncludedFile_RebuildsTheShader()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/Common/luminance.fxh", Luminance);
        workspace.Write("Assets/Shaders/grey.fx", Grey);
        workspace.Succeed();
        workspace.Succeed();
        Assert.Contains("shaders: 1 reused", workspace.Output, StringComparison.Ordinal);

        workspace.Write("Assets/Shaders/Common/luminance.fxh", Luminance + "\nfloat Unused;\n");
        workspace.Succeed();

        Assert.DoesNotContain("shaders: 1 reused", workspace.Output, StringComparison.Ordinal);
    }

    // A file includes the nearest of a name, beside itself before beside the shader.
    [Fact]
    public void ANearerIncludeAddedLater_RebuildsTheShader()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/luminance.fxh", Luminance);
        workspace.Write("Assets/Shaders/Common/tone.fxh", "#include \"luminance.fxh\"\n");
        workspace.Write("Assets/Shaders/grey.fx", Grey.Replace("luminance", "tone", StringComparison.Ordinal));
        workspace.Succeed();
        Assert.Contains("\"Amount\"", workspace.Generated, StringComparison.Ordinal);

        workspace.Write("Assets/Shaders/Common/luminance.fxh", Luminance.Replace("Amount;", "Nearer;\n#define Amount Nearer", StringComparison.Ordinal));
        workspace.Succeed();

        Assert.Contains("\"Nearer\"", workspace.Generated, StringComparison.Ordinal);
    }

    // A wrong spelling is refused by the build where the disk ignores case, and not found where it does not.
    [Theory]
    [InlineData("#include \"missing.fxh\"", "refused.fx(1,10): error : 'missing.fxh' file not found")]
    [InlineData("#include \"Common/Luminance.fxh\"", "Luminance.fxh")]
    [InlineData("#include \"other.fx\"", "refused.fx(1,1): error : includes the shader \"Assets/Shaders/other.fx\", which compiles on its own.")]
    [InlineData("#include \"Common/notes.hlsl\"", "refused.fx(1,1): error : includes \"Assets/Shaders/Common/notes.hlsl\", which is not a .fxh file.")]
    [InlineData("#include \"../../outside.fxh\"", "refused.fx(1,1): error : includes \"outside.fxh\", which lies outside Assets.")]
    [InlineData("#include \"Common/loop.fxh\"", "#include nested too deeply")]
    public void AnIncludeTheBuildCannotRead_FailsAtItsLineNamingTheFix(string include, string failure)
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/Common/luminance.fxh", Luminance);
        workspace.Write("Assets/Shaders/Common/notes.hlsl", Luminance);
        workspace.Write("Assets/Shaders/Common/loop.fxh", "#include \"loop.fxh\"\n");
        workspace.Write("outside.fxh", "float Outside;\n");
        workspace.Write("Assets/Shaders/other.fx", "float4 Fragment(SpritePixel pixel) { return pixel.Texel; }");
        workspace.Write("Assets/Shaders/refused.fx", include + "\nfloat4 Fragment(SpritePixel pixel) { return pixel.Texel; }");

        Assert.Contains(failure, workspace.Fail(), StringComparison.Ordinal);
    }
}
