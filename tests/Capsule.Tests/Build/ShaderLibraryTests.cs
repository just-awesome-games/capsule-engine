using Capsule.Build.Shaders;
using Capsule.Rendering;
using Capsule.Tests.Documents;

namespace Capsule.Tests.Build;

/// <summary>
/// DXC and SPIRV-Cross run inside the build as libraries, and report as their command-line tools did.
/// </summary>
public sealed class ShaderLibraryTests
{
    // The compiler library takes the host's wide strings, which are UTF-32 off Windows, and reports in
    // UTF-8. The file name comes back whole at the head of its report, and so does a line directive's
    // name past ASCII. A file name the library cannot take is refused as the source's defect, never
    // handed to it.
    [Fact]
    public void TheCompilerLibrary_ReportsAgainstTheWholeFileName_AndIsHandedNoNameItCannotTake()
    {
        using TempWorkspace workspace = new("capsule-shader-library-");
        const string Source = "shade-stone_2.fx";
        workspace.Write(Source, "float4 main() : SV_Target { return undeclared; }");

        (byte[]? compiled, string messages) = Dxc.Compile(ToolWorkspace.ShaderTools, workspace.Root, Source, text: null, missing: null, "-spirv", "-T", "ps_6_0", "-E", "main");

        Assert.Null(compiled);
        Assert.StartsWith(Source + ":1:", messages, StringComparison.Ordinal);
        Assert.Contains("'undeclared'", messages, StringComparison.Ordinal);

        const string Named = "stöne-𝄞.fx";
        workspace.Write(Source, $$"""
            #line 1 "{{Named}}"
            float4 main() : SV_Target { return undeclared; }
            """);
        (compiled, messages) = Dxc.Compile(ToolWorkspace.ShaderTools, workspace.Root, Source, text: null, missing: null, "-spirv", "-T", "ps_6_0", "-E", "main");
        Assert.Null(compiled);
        Assert.StartsWith(Named + ":1:", messages, StringComparison.Ordinal);

        Assert.Throws<FormatException>(() => Dxc.Compile(ToolWorkspace.ShaderTools, workspace.Root, "shade-é.fx", text: null, missing: null, "-spirv", "-T", "ps_6_0", "-E", "main"));
    }

    // A module SPIRV-Cross cannot read comes back as its error, read before the call frees it.
    [Fact]
    public void TheCrossCompilerLibrary_ReportsAModuleItCannotRead()
    {
        (string? msl, string error) = SpirvCross.WriteMsl(ToolWorkspace.ShaderTools, [0x07, 0x23, 0x02, 0x03, 0, 0, 0, 0]);

        Assert.Null(msl);
        Assert.Equal("SPIRV file too small.", error);
    }

    // Without further format tools, compiling both stages writes no intermediate file.
    [Fact]
    public void CompilingWithoutFurtherFormats_WritesNoIntermediateFile()
    {
        using TempWorkspace workspace = new("capsule-shader-memory-");

        ShaderCompilation fragment = ShaderCompiler.CompileFragment(ToolWorkspace.ShaderTools, Path.Combine(workspace.Root, "fragment", "grained"), ShaderBuildTests.Grained, "grained.fx");
        ShaderCompilation vertex = ShaderCompiler.CompileVertex(ToolWorkspace.ShaderTools, Path.Combine(workspace.Root, "vertex", "vertex"));

        Assert.Null(fragment.Failure);
        Assert.Null(vertex.Failure);
        Assert.Equal(ShaderCompiler.Formats.Length, Assert.IsType<ShaderContainer[]>(fragment.Shaders).Length);
        Assert.Equal(ShaderCompiler.Formats.Length, Assert.IsType<ShaderContainer[]>(vertex.Shaders).Length);
        Assert.Empty(Directory.EnumerateFileSystemEntries(workspace.Root));
    }

    // A nested call runs on the deep-stack thread it is already on, and spawns no other.
    [Fact]
    public void ANestedDeepStackCall_ReusesTheDeepStackThread()
    {
        int caller = Environment.CurrentManagedThreadId;

        (int outer, int inner) = ShaderLibraries.OnDeepStack(() =>
            (Environment.CurrentManagedThreadId, ShaderLibraries.OnDeepStack(() => Environment.CurrentManagedThreadId)));

        Assert.NotEqual(caller, outer);
        Assert.Equal(outer, inner);
    }
}
