using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Capsule.Build.Shaders;
using Capsule.Rendering;
using Capsule.Runtime.Rendering;
using Capsule.Tests.Documents;

namespace Capsule.Tests.Build;

/// <summary>
/// A game's fragment reaches the game as a compiled shader per GPU format and a generated key, through
/// the native shader tools every desktop host restores.
/// </summary>
public sealed class ShaderBuildTests
{
    // A stone-statue look: the texel's luminance, mixed in by Amount and stained by a texture tiled at
    // the sprite's texel scale, with a parameter of every kind a Material sets.
    private const string Stone = """
        float Amount;
        float2 Scroll;
        float3 Stain;
        float4 Glow;
        Texture2D Grain;

        float4 Fragment(SpritePixel pixel)
        {
            float4 color = pixel.Texel * pixel.Tint;
            float grey = dot(color.rgb, float3(0.299, 0.587, 0.114));
            float2 uv = pixel.UV * pixel.TextureSize / TextureSize(Grain) + Scroll;
            float3 stone = grey * Stain * Sample(Grain, uv).r + Glow.rgb;
            color.rgb = lerp(color.rgb, stone, Amount);
            return color;
        }
        """;

    [Fact]
    public void AShader_ShipsCompiled_WithItsParameterTableInTheGeneratedKey_AndIsListed()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/Effects/Stone.fx", Stone);

        workspace.Succeed();

        Assert.Contains(
            """new global::Capsule.Rendering.Shader("shaders/effects/stone", new global::Capsule.Rendering.ShaderParameter("Amount", global::Capsule.Rendering.ShaderParameterKind.Float), new global::Capsule.Rendering.ShaderParameter("Scroll", global::Capsule.Rendering.ShaderParameterKind.Vector2), new global::Capsule.Rendering.ShaderParameter("Stain", global::Capsule.Rendering.ShaderParameterKind.Vector3), new global::Capsule.Rendering.ShaderParameter("Glow", global::Capsule.Rendering.ShaderParameterKind.Vector4), new global::Capsule.Rendering.ShaderParameter("Grain", global::Capsule.Rendering.ShaderParameterKind.Texture));""",
            workspace.Generated,
            StringComparison.Ordinal);
        Assert.Contains(
            """
                    internal static global::Capsule.Rendering.Shader[] All { get; } =
                    [
                        global::Capsule.Generated.CapsuleAssets.Shaders.Effects.StoneShader,
                    ];
            """.ReplaceLineEndings("\n"),
            workspace.Generated.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
        Assert.Equal(
            ["shaders/effects/stone.dxil.shader", "shaders/effects/stone.msl.shader", "shaders/effects/stone.spirv.shader"],
            workspace.Shipped);
    }

    // The tools are stamped by their folder, which a package names for its version. A shader built by one
    // version, or by tools in another folder of the same name, is rebuilt, never reused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OtherShaderTools_MissTheCache(bool sameName)
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/stone.fx", Stone);
        workspace.Succeed();
        workspace.Succeed();
        Assert.Contains("shaders: 1 reused", workspace.Output, StringComparison.Ordinal);

        string package = ToolWorkspace.ShaderTools.Package;
        workspace.Tools = new ShaderTools(sameName
            ? workspace.Full(Path.Combine("elsewhere", Path.GetFileName(Path.TrimEndingDirectorySeparator(package))))
            : Path.Combine(Path.GetDirectoryName(package)!, "0.0.0"));
        workspace.Run();

        Assert.DoesNotContain("shaders: 1 reused", workspace.Output, StringComparison.Ordinal);
    }

    // A texture parameter, a material value and a scene global, each read.
    internal const string Grained = """
        Texture2D Grain;
        float Amount;

        cbuffer SceneGlobals
        {
            float3 WorldAdd;
        };

        float4 Fragment(SpritePixel pixel)
        {
            float4 color = pixel.Texel * pixel.Tint * Sample(Grain, pixel.UV * Amount);
            color.rgb += WorldAdd * color.a;
            return color;
        }
        """;

    // Every format binds as SDL's GPU API reads it: each texture with a sampler at its own slot of the
    // fragment's resources, the sprite's at 0 and the light's at 1, then the material's uniforms in buffer 0, the
    // scene globals in buffer 1 and the regions of its textures in buffer 3. The DXIL is signed, without which
    // Direct3D 12 refuses it.
    [Fact]
    public void EveryFormat_BindsInSdlsLayout()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/grained.fx", Grained);
        workspace.Succeed();

        Dictionary<string, ShaderContainer> shaders = ShaderCompiler.Formats.ToDictionary(
            static format => format,
            format => ShaderContainer.Read(File.ReadAllBytes(workspace.Full($"{ToolWorkspace.Out}/assets/shaders/grained.{format}.shader")), format));
        foreach (ShaderContainer shader in shaders.Values)
        {
            Assert.Equal((ShaderStage.Fragment, 3, 4), (shader.Stage, shader.Samplers, shader.UniformBuffers));
            Assert.Equal(
                [new("Amount", ShaderParameterKind.Float, false, 0), new("WorldAdd", ShaderParameterKind.Vector3, true, 0), new ShaderBinding("Grain", ShaderParameterKind.Texture, false, 2)],
                shader.Parameters);
        }

        string reflection = Tool("spirv-cross", Write(workspace.Full("grained.spv"), shaders[ShaderCompiler.Spirv].Code), "--reflect");
        using JsonDocument spirv = JsonDocument.Parse(reflection);
        Assert.Equal(
            ["CapsuleLight 2:1", "CapsuleSampler_CapsuleLight 2:1", "CapsuleSampler_Grain 2:2", "CapsuleSampler_SpriteTexture 2:0", "Grain 2:2", "SpriteTexture 2:0", "type.$Globals 3:0", "type.CapsuleTextureRegions 3:3", "type.SceneGlobals 3:1"],
            ((string[])["separate_images", "separate_samplers", "ubos"])
                .SelectMany(kind => spirv.RootElement.GetProperty(kind).EnumerateArray())
                .Select(static resource => $"{resource.GetProperty("name").GetString()} {resource.GetProperty("set").GetInt32()}:{resource.GetProperty("binding").GetInt32()}")
                .Order(StringComparer.Ordinal));

        string dxil = Tool("dxc", "-dumpbin", Write(workspace.Full("grained.dxil"), shaders[ShaderCompiler.Dxil].Code));
        foreach (string register in (string[])["cb0,space3", "cb1,space3", "cb3,space3", "s0,space2", "s1,space2", "s2,space2", "t0,space2", "t1,space2", "t2,space2"])
        {
            Assert.Contains(register, dxil, StringComparison.Ordinal);
        }

        Assert.True(ShaderCompiler.Signed(shaders[ShaderCompiler.Dxil].Code));

        string msl = Encoding.UTF8.GetString(shaders[ShaderCompiler.Msl].Code);
        foreach (string binding in (string[])["CapsuleLight [[texture(1)]]", "Grain [[texture(2)]]", "CapsuleSampler_Grain [[sampler(2)]]", "[[buffer(0)]]", "[[buffer(1)]]", "[[buffer(3)]]"])
        {
            Assert.Contains(binding, msl, StringComparison.Ordinal);
        }
    }

    // A fragment that reads the picture says so in its key, which is how a frame knows to copy, and takes a sampler
    // and the third uniform buffer past its own in every format. One that doesn't read takes neither. Either
    // takes the fourth buffer, which places its texture.
    //
    // A reader's picture is already lit. It ships in one form the stage never multiplies, and it reads the light
    // only where its fragment calls SampleLight. Every other fragment ships a lit form and an unlit one, whose stage
    // neither reads nor multiplies the light unless its fragment calls SampleLight.
    [Fact]
    public void ReadingTheScreen_IsDeclared_AndBindsAfterTheFragmentsOwnTextures_AndIsNotLitAgain()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/reads.fx", "Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Sample(Grain, pixel.UV) * SampleScreen(pixel.Position / pixel.Size); }");
        workspace.Write("Assets/Shaders/keeps.fx", "Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Sample(Grain, pixel.UV); }");
        workspace.Write("Assets/Shaders/lights.fx", "float4 Fragment(SpritePixel pixel) { return SampleScreen(float2(0.0, 0.0)) * 0.5 + pixel.Texel * SampleLight(); }");
        workspace.Succeed();

        Assert.Contains("""Shader("shaders/reads", true, new""", workspace.Generated, StringComparison.Ordinal);
        Assert.Contains("""Shader("shaders/keeps", new""", workspace.Generated, StringComparison.Ordinal);
        foreach (string format in ShaderCompiler.Formats)
        {
            ShaderContainer reads = Shipped("reads", format);
            ShaderContainer keeps = Shipped("keeps", format);
            Assert.Equal((4, 4), (reads.Samplers, reads.UniformBuffers));
            Assert.Equal((3, 4), (keeps.Samplers, keeps.UniformBuffers));
        }

        string metal = Encoding.UTF8.GetString(Shipped("reads", ShaderCompiler.Msl).Code);
        foreach (string binding in (string[])["CapsuleScreen [[texture(3)]]", "CapsuleSampler_CapsuleScreen [[sampler(3)]]", "[[buffer(2)]]", "[[position]]"])
        {
            Assert.Contains(binding, metal, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("CapsuleLight", metal, StringComparison.Ordinal);
        Assert.Empty(Shipped("reads", ShaderCompiler.Msl).UnlitCode);
        Assert.Empty(Shipped("lights", ShaderCompiler.Msl).UnlitCode);
        Assert.DoesNotContain("CapsuleLight", Encoding.UTF8.GetString(Shipped("keeps", ShaderCompiler.Msl).UnlitCode), StringComparison.Ordinal);
        Assert.Contains("CapsuleLight [[texture(1)]]", Encoding.UTF8.GetString(Shipped("keeps", ShaderCompiler.Msl).Code), StringComparison.Ordinal);
        Assert.Contains("CapsuleLight [[texture(1)]]", Encoding.UTF8.GetString(Shipped("lights", ShaderCompiler.Msl).Code), StringComparison.Ordinal);

        ShaderContainer Shipped(string name, string format) =>
            ShaderContainer.Read(File.ReadAllBytes(workspace.Full($"{ToolWorkspace.Out}/assets/shaders/{name}.{format}.shader")), name);
    }

    // Direct3D 12 links the two stages by register and refuses a pipeline whose registers differ. A fragment ignoring
    // the tint, the quad, the offset from the pivot or the pixel's place must still take the rest where the vertex
    // stage writes them, and may leave off only what comes last. Metal links by name, and reads only what the vertex
    // stage writes.
    [Theory]
    [InlineData("float4 Fragment(SpritePixel pixel) { return pixel.Texel; }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return SampleScreen(float2(0.0, 0.0)); }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return pixel.Tint * SampleScreen(pixel.Position); }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return pixel.Texel * frac(pixel.FromPivot.y); }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return float4(pixel.WorldPosition, pixel.ScreenUV) + pixel.ScreenPosition.xyxy; }")]
    public void AFragmentIgnoringItsInputs_StillLinksToTheVertexStage(string fragment)
    {
        using TempWorkspace workspace = new("capsule-shader-");
        ShaderCompilation pixelStage = ShaderCompiler.CompileFragment(ToolWorkspace.ShaderTools, workspace.PathTo("fragment/fragment"), fragment, "fragment.fx");
        ShaderCompilation vertexStage = ShaderCompiler.CompileVertex(ToolWorkspace.ShaderTools, workspace.PathTo("vertex/vertex"));

        string[] reads = Registers(Tool("dxc", "-dumpbin", Write(workspace.PathTo("fragment.dxil"), In(pixelStage, ShaderCompiler.Dxil))), "; Input signature:");
        string[] writes = Registers(Tool("dxc", "-dumpbin", Write(workspace.PathTo("vertex.dxil"), In(vertexStage, ShaderCompiler.Dxil))), "; Output signature:");
        Assert.Equal(writes.Take(reads.Length), reads);

        Assert.Subset(UserLocations(In(vertexStage, ShaderCompiler.Msl)), UserLocations(In(pixelStage, ShaderCompiler.Msl)));

        static byte[] In(ShaderCompilation compiled, string format) => Assert.Single(compiled.Shaders!, shader => shader.Format == format).Code;

        static HashSet<string> UserLocations(byte[] msl) => [.. Regex.Matches(Encoding.UTF8.GetString(msl), @"user\(locn\d+\)").Select(static match => match.Value)];
    }

    // The vertex stage reads the runtime's sprite and uniforms where the runtime writes them, and
    // nothing else ties the two layouts.
    [Fact]
    public void TheVertexStage_ReadsTheRuntimesSpriteLayout()
    {
        using TempWorkspace workspace = new("capsule-shader-");
        ShaderCompilation vertex = ShaderCompiler.CompileVertex(ToolWorkspace.ShaderTools, workspace.PathTo("vertex/capsule-vertex"));
        ShaderContainer spirv = Assert.Single(Assert.IsType<ShaderContainer[]>(vertex.Shaders), static shader => shader.Format == ShaderCompiler.Spirv);
        using JsonDocument reflection = JsonDocument.Parse(Tool("spirv-cross", Write(workspace.PathTo("vertex.spv"), spirv.Code), "--reflect"));
        JsonElement[] types = [.. reflection.RootElement.GetProperty("types").EnumerateObject().Select(static type => type.Value)];
        JsonElement Type(string name) => types.Single(type => type.GetProperty("name").GetString() == name);
        static int[] Offsets(JsonElement type) => [.. type.GetProperty("members").EnumerateArray().Select(static member => member.GetProperty("offset").GetInt32())];
        static int[] Declared<T>(int count) => [.. typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public).Take(count).Select(static field => (int)Marshal.OffsetOf<T>(field.Name))];

        Assert.Equal(Unsafe.SizeOf<SpriteInstance>(), Type("type.StructuredBuffer.CapsuleSprite").GetProperty("members")[0].GetProperty("array_stride").GetInt32());
        Assert.Equal(Declared<SpriteInstance>(12), Offsets(Type("CapsuleSprite")));
        Assert.Equal(Declared<SpriteUniforms>(11), Offsets(Type("type.CapsuleVertexUniforms")));
    }

    // A DXIL container's hash follows its four-byte magic. All zero means no validator signed it.
    [Fact]
    public void DxilWithAZeroHash_IsUnsigned() =>
        Assert.False(ShaderCompiler.Signed([.. "DXBC"u8, .. new byte[16], 1, 0, 0, 0]));

    // A platform module's format compiles every stage through its tool, handed the stage as HLSL in
    // SDL's binding layout, and ships beside the engine's formats. The engine's own sprite stages ship
    // in it too, since the engine commits them only in its own formats. This tool ships the HLSL.
    [Fact]
    public void AFurtherFormat_CompilesEveryStageThroughItsTool()
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/grained.fx", Grained);
        string tool = OperatingSystem.IsWindows()
            ? workspace.Write("tool.cmd", "@echo off\r\nshift\r\nshift\r\nshift\r\nshift\r\nshift\r\ncopy /y %1 %5 >nul\r\n")
            : workspace.Write("tool.sh", "#!/bin/sh\ncp \"$6\" \"${10}\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, File.GetUnixFileMode(tool) | UnixFileMode.UserExecute);
        }

        workspace.Tools = ToolWorkspace.ShaderTools with { Further = [new ShaderFormatTool("console", tool)] };
        workspace.Succeed();

        Assert.Subset(
            new HashSet<string>(workspace.Shipped),
            new HashSet<string>(["shaders/grained.console.shader", "capsule/sprite.console.shader", "capsule/vertex.console.shader"]));
        ShaderContainer grained = ShaderContainer.Read(File.ReadAllBytes(workspace.Full($"{ToolWorkspace.Out}/assets/shaders/grained.console.shader")), "grained");
        Assert.Contains("Texture2D<float4> Grain : register(t2, space2);", Encoding.UTF8.GetString(grained.Code), StringComparison.Ordinal);
        Assert.Equal(ShaderStage.Vertex, ShaderContainer.Read(File.ReadAllBytes(workspace.Full($"{ToolWorkspace.Out}/assets/capsule/vertex.console.shader")), "vertex").Stage);
    }

    // A shader tool's output, run on a file at its full path. The tools' command-line forms read the
    // build's output independently of the libraries that wrote it. NuGet extracts them without the
    // executable bit.
    private static string Tool(string name, params string[] arguments)
    {
        string path = Path.Combine(ShaderLibraries.HostTools(ToolWorkspace.ShaderTools.Package, RuntimeInformation.OSArchitecture), "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }

        ProcessStartInfo start = new(path) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return output;
    }

    // Each row of a dumped signature as its name, index and register.
    private static string[] Registers(string dump, string heading)
    {
        string[] lines = dump.ReplaceLineEndings("\n").Split('\n');
        int first = Array.IndexOf(lines, heading) + 4;

        return [.. lines[first..].TakeWhile(static line => line.Length > 1).Select(static line =>
        {
            string[] columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            return $"{columns[1]} {columns[2]} {columns[4]}";
        })];
    }

    private static string Write(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);

        return path;
    }

    // Every format the engine compiles reads one texel by its place, asks a texture and the sprite's their
    // sizes and rounds, and a fragment doing so builds.
    [Theory]
    [InlineData("Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Texel(Grain, float2(2.0, 3.0)) * pixel.Texel; }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return Texel(SpriteTexture, pixel.UV * TextureSize(SpriteTexture)); }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return SampleSprite(pixel.UV + (1.0 / TextureSize(SpriteTexture))); }")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return pixel.Texel * round(pixel.UV.x * 4.0); }")]
    public void AReadEveryFormatHas_Builds(string source)
    {
        using TempWorkspace workspace = new("capsule-shader-");
        ShaderCompilation compiled = ShaderCompiler.CompileFragment(ToolWorkspace.ShaderTools, workspace.PathTo("read/read"), source, "read.fx");

        Assert.Null(compiled.Failure);
        Assert.Equal(ShaderCompiler.Formats.Length, Assert.IsType<ShaderContainer[]>(compiled.Shaders).Length);
    }

    // A fragment that does not compile fails at the game's file and line. The host binds the engine's
    // names, and a game parameter carrying their prefix fails rather than being bound as one. A read that
    // would take a whole atlas page for a texture packed into one fails too.
    [Theory]
    [InlineData("Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Grain.Load(int3(2, 3, 0)) * pixel.Texel; }", ": reads a texture with Load, which reads past the texture's own texels when an atlas holds it. Read a texel with Texel(texture, xy) and a size with TextureSize(texture)")]
    [InlineData("Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { uint w, h; Grain.GetDimensions(w, h); return Sample(Grain, pixel.UV) * w; }", ": reads a texture with GetDimensions, which")]
    [InlineData("Texture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Grain[uint2(2, 3)] * pixel.Texel; }", ": indexes the texture 'Grain', which")]
    [InlineData("Texture2D<float4> Grain;\nfloat4 Fragment(SpritePixel pixel) { return Grain[uint2(2, 3)] * pixel.Texel; }", ": indexes the texture 'Grain', which")]
    [InlineData("Texture2D Mask, Grain;\nfloat4 Fragment(SpritePixel pixel) { return (Grain)[uint2(2, 3)] * Sample(Mask, pixel.UV); }", ": indexes the texture 'Grain', which")]
    [InlineData("float4 Fragment(SpritePixel pixel) { return SpriteTexture[uint2(2, 3)]; }", ": indexes the texture 'SpriteTexture', which")]
    [InlineData("Texture2D Grain;\nfloat2 Extent(Texture2D source) { return TextureSize(source); }\nfloat4 Fragment(SpritePixel pixel) { return Sample(Grain, pixel.UV / Extent(Grain)); }", "(2,42): error : sizes a texture that is not a texture parameter. Call TextureSize(texture) with the parameter itself, not a function argument holding it.")]
    [InlineData("float4 Fragment(SpritePixel pixel)\n{\n    return pixel.Texel * Glow;\n}\n", "(3,26): error : use of undeclared identifier 'Glow'")]
    [InlineData("float2 CapsuleTextureSize1;\nTexture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Sample(Grain, pixel.UV / CapsuleTextureSize1) * pixel.Texel; }", ": declares parameter 'CapsuleTextureSize1', a name the engine reserves. Rename it without the Capsule prefix.")]
    [InlineData("Texture2D CapsuleGrain;\nTexture2D Grain;\nfloat4 Fragment(SpritePixel pixel) { return Sample(Grain, pixel.UV + Sample(CapsuleGrain, pixel.UV).rg) * pixel.Texel; }", ": declares texture 'CapsuleGrain', a name the engine reserves. Rename it without the Capsule prefix.")]
    [InlineData("Texture2D Grain;\nfloat4 Through(Texture2D source, float2 uv) { return Sample(source, uv); }\nfloat4 Fragment(SpritePixel pixel) { return Through(Grain, pixel.UV) * pixel.Texel; }", "(2,54): error : samples a texture that is not a texture parameter. Call Sample(texture, uv) or Texel(texture, xy) with the parameter itself, not a function argument holding it.")]
    public void AShaderTheBuildCannotShip_FailsAtTheGamesFileNamingTheFix(string source, string failure)
    {
        using ToolWorkspace workspace = new();
        workspace.Write("Assets/Shaders/refused.fx", source);

        Assert.Contains("Assets/Shaders/refused.fx" + failure, workspace.Fail(), StringComparison.Ordinal);
    }

    // The runtime embeds the committed sprite shader, its fragment lit and unlit and its vertex stage in each of
    // the engine's formats. A game drawing only with it needs no shader tools.
    [Fact]
    public void TheEnginesSpriteShader_IsCommittedAsTheTemplateCompilesIt()
    {
        using TempWorkspace workspace = new("capsule-shader-");
        ShaderCompilation sprite = ShaderCompiler.CompileFragment(ToolWorkspace.ShaderTools, workspace.PathTo("sprite/capsule-sprite"), ShaderTemplate.DefaultFragment, ShaderTemplate.DefaultFragmentFile);
        ShaderCompilation vertex = ShaderCompiler.CompileVertex(ToolWorkspace.ShaderTools, workspace.PathTo("vertex/capsule-vertex"));
        Dictionary<string, byte[]> compiled = new(StringComparer.Ordinal);
        foreach ((string stage, ShaderCompilation compilation) in (ReadOnlySpan<(string, ShaderCompilation)>)[("sprite", sprite), ("vertex", vertex)])
        {
            foreach (ShaderContainer shader in Assert.IsType<ShaderContainer[]>(compilation.Shaders))
            {
                compiled.Add(stage + ShaderContainer.Suffix(shader.Format), shader.Write());
            }
        }

        string committed = Path.Combine(ToolWorkspace.Metadata("CapsuleCheckout"), "src", "Capsule.Runtime", "Rendering", "Shaders");
        if (Environment.GetEnvironmentVariable("CAPSULE_UPDATE_ENGINE_SHADER") == "1")
        {
            foreach (string stale in Directory.EnumerateFiles(committed, "*" + ShaderContainer.Extension))
            {
                File.Delete(stale);
            }

            foreach ((string name, byte[] bytes) in compiled)
            {
                File.WriteAllBytes(Path.Combine(committed, name), bytes);
            }
        }

        const string Rerun = "The template, the shader compiler code or a shader tool version changed. Rerunning this test with CAPSULE_UPDATE_ENGINE_SHADER=1 rewrites the files. Review them and commit them.";
        Assert.True(
            compiled.Keys.Order(StringComparer.Ordinal).SequenceEqual(Directory.EnumerateFiles(committed, "*" + ShaderContainer.Extension).Select(Path.GetFileName).Order(StringComparer.Ordinal)),
            $"'{committed}' does not hold one file per stage and format. {Rerun}");
        foreach ((string name, byte[] bytes) in compiled)
        {
            Assert.True(File.ReadAllBytes(Path.Combine(committed, name)).AsSpan().SequenceEqual(bytes), $"'{name}' is not what the template compiles to. {Rerun}");
        }
    }
}
