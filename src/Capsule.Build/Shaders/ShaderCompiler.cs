using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Capsule.Rendering;

namespace Capsule.Build.Shaders;

/// <summary>The one seam a shader stage's source becomes a container per GPU format through.</summary>
/// <remarks>
/// DXC compiles the HLSL to SPIR-V in SDL's binding layout. SPIRV-Cross writes that SPIR-V as MSL, and
/// as HLSL that DXC compiles to signed DXIL, each with the bindings the SPIR-V decorates, as SDL's own
/// shader tool does. A further format's tool compiles that HLSL. Both tools are native binaries for the
/// host's operating system and architecture, and a workstation installs nothing.
/// </remarks>
internal static partial class ShaderCompiler
{
    /// <summary>SPIR-V, which SDL's GPU API reads on Vulkan.</summary>
    internal const string Spirv = "spirv";

    /// <summary>DXIL, which SDL's GPU API reads on Direct3D 12.</summary>
    internal const string Dxil = "dxil";

    /// <summary>MSL 2.1 source, which SDL's GPU API reads on Metal.</summary>
    internal const string Msl = "msl";

    /// <summary>Every format the engine compiles a stage to.</summary>
    internal static readonly string[] Formats = [Spirv, Dxil, Msl];

    // SDL's descriptor sets: a stage's textures, samplers and storage in one, its uniform buffers in
    // the next. The material's uniform buffer is binding 0, the scene globals' binding 1, the picture's
    // binding 2 and the texture regions' binding 3. The sprite's texture is sampler 0, the light 1, the
    // fragment's own textures follow from FirstOwnTexture, and the picture comes after them.
    private const int FragmentResources = 2;
    private const int FragmentUniforms = 3;
    private const int VertexResources = 0;
    private const int VertexUniforms = 1;
    private const int FirstOwnTexture = 2;

    // The block DXC gathers a source's loose parameters into, as SPIR-V names its variable.
    private const string LooseParameters = "$Globals";

    private const string VertexUniformBlock = "CapsuleVertexUniforms";

    private const string VertexSprites = "CapsuleSprites";

    // The entry point SPIRV-Cross gives the HLSL it writes.
    private const string HlslEntryPoint = "main";

    /// <summary>Compiles a game's fragment, wrapped in the engine's template, to every format, lit and unlit.</summary>
    /// <remarks>A fragment that reads the picture compiles once, since the picture it reads is already lit.</remarks>
    /// <param name="tools">The downloaded tools, and the further formats.</param>
    /// <param name="basePath">Where the intermediate files are written and deleted, as a path without extension in a directory of its own.</param>
    /// <param name="fragment">The game's fragment.</param>
    /// <param name="fragmentPath">What an error inside the fragment is reported against.</param>
    internal static ShaderCompilation CompileFragment(ShaderTools tools, string basePath, string fragment, string fragmentPath)
    {
        basePath = Path.GetFullPath(basePath);
        List<ShaderDiagnostic> diagnostics = [];
        try
        {
            if (DirectRead(fragment) is { } direct)
            {
                return Failed(direct, diagnostics);
            }

            // The reflected compile reports the game's errors and reads the parameter table the bound
            // compile pairs samplers from.
            Write(basePath + ".fx", ShaderTemplate.Compose(fragment, fragmentPath));
            FragmentReflection reflected = ReflectFragment(tools, basePath, diagnostics);
            if (!reflected.Compiled)
            {
                return Failed(reflected.Failure, diagnostics);
            }

            Dictionary<string, (int, int)> places = new()
            {
                [LooseParameters] = (FragmentUniforms, 0),
                [ShaderTemplate.SceneGlobalsBlock] = (FragmentUniforms, 1),
                [ShaderTemplate.ScreenBlock] = (FragmentUniforms, 2),
                [ShaderTemplate.RegionsBlock] = (FragmentUniforms, 3),
                [ShaderTemplate.SpriteTexture] = (FragmentResources, 0),
                [ShaderTemplate.PairedSampler + ShaderTemplate.SpriteTexture] = (FragmentResources, 0),
                [ShaderTemplate.LightTexture] = (FragmentResources, 1),
                [ShaderTemplate.PairedSampler + ShaderTemplate.LightTexture] = (FragmentResources, 1),
                [ShaderTemplate.ScreenTexture] = (FragmentResources, FirstOwnTexture + reflected.Textures.Count),
                [ShaderTemplate.PairedSampler + ShaderTemplate.ScreenTexture] = (FragmentResources, FirstOwnTexture + reflected.Textures.Count),
            };

            List<ShaderBinding> table = [.. reflected.Constants];
            for (int index = 0; index < reflected.Textures.Count; index++)
            {
                string texture = reflected.Textures[index];
                int slot = FirstOwnTexture + index;
                places[texture] = (FragmentResources, slot);
                places[ShaderTemplate.PairedSampler + texture] = (FragmentResources, slot);
                table.Add(new ShaderBinding(texture, ShaderParameterKind.Texture, false, slot));
            }

            ShaderContainer layout = new(
                string.Empty,
                ShaderStage.Fragment,
                ShaderTemplate.EntryPoint,
                Samplers: FirstOwnTexture + reflected.Textures.Count + (reflected.ReadsScreen ? 1 : 0),
                StorageTextures: 0,
                StorageBuffers: 0,
                UniformBuffers: reflected.Textures.Count > 0 ? 4 : reflected.ReadsScreen ? 3 : reflected.HasGlobalsBuffer ? 2 : reflected.HasMaterialBuffer ? 1 : 0,
                [.. table],
                [],
                []);

            // The two forms compile side by side, and only the lit one's diagnostics are kept: the unlit one
            // compiles the same fragment.
            bool twoForms = !reflected.ReadsScreen;
            Write(basePath + ".bound.fx", ShaderTemplate.ComposeBound(fragment, fragmentPath, reflected.Textures, lit: twoForms));
            List<ShaderContainer> unlitShaders = [];
            List<ShaderDiagnostic> unlitDiagnostics = [];
            string? unlitFailure = null;
            Task<bool> unlitCompile = Task.FromResult(true);
            if (twoForms)
            {
                string unlitPath = basePath + "-unlit";
                Write(unlitPath + ".bound.fx", ShaderTemplate.ComposeBound(fragment, fragmentPath, reflected.Textures, lit: false));
                unlitCompile = Task.Run(() => CompileBound(tools, unlitPath, layout, places, unlitShaders, unlitDiagnostics, out unlitFailure));
            }

            List<ShaderContainer> shaders = [];
            bool litCompiled = CompileBound(tools, basePath, layout, places, shaders, diagnostics, out string? failure);
            bool unlitCompiled = unlitCompile.GetAwaiter().GetResult();
            if (!litCompiled)
            {
                return Failed(failure, diagnostics);
            }

            if (!unlitCompiled)
            {
                return Failed(unlitFailure, [.. diagnostics, .. unlitDiagnostics]);
            }

            if (twoForms)
            {
                shaders = [.. shaders.Select(lit => lit with { UnlitCode = unlitShaders.Single(unlit => unlit.Format == lit.Format).Code })];
            }

            ShaderParameter[] parameters = [.. table.Select(static parameter => new ShaderParameter(parameter.Name, parameter.Kind, parameter.Global))];

            return new ShaderCompilation([.. shaders], parameters, reflected.ReadsScreen, diagnostics, null);
        }
        finally
        {
            DeleteIntermediates(basePath);
        }
    }

    /// <summary>Compiles the engine's vertex stage to every format.</summary>
    /// <param name="tools">The downloaded tools, and the further formats.</param>
    /// <param name="basePath">Where the intermediate files are written and deleted, as a path without extension in a directory of its own.</param>
    internal static ShaderCompilation CompileVertex(ShaderTools tools, string basePath)
    {
        basePath = Path.GetFullPath(basePath);
        List<ShaderDiagnostic> diagnostics = [];
        try
        {
            Write(basePath + ".bound.fx", $"#line 1 \"{ShaderTemplate.VertexFile}\"\n{ShaderTemplate.VertexStage}");
            ShaderContainer layout = new(string.Empty, ShaderStage.Vertex, ShaderTemplate.VertexEntryPoint, 0, 0, StorageBuffers: 1, UniformBuffers: 1, [], [], []);
            List<ShaderContainer> shaders = [];
            Dictionary<string, (int, int)> places = new()
            {
                [VertexSprites] = (VertexResources, 0),
                [VertexUniformBlock] = (VertexUniforms, 0),
            };
            return CompileBound(tools, basePath, layout, places, shaders, diagnostics, out string? failure)
                ? new ShaderCompilation([.. shaders], [], false, diagnostics, null)
                : Failed(failure, diagnostics);
        }
        finally
        {
            DeleteIntermediates(basePath);
        }
    }

    /// <summary>Whether DXIL carries the validator's hash, without which Direct3D 12 refuses it.</summary>
    internal static bool Signed(ReadOnlySpan<byte> dxil) => dxil.Length >= 20 && dxil[4..20].ContainsAnyExcept((byte)0);

    // Compiles basePath + ".bound.fx" to SPIR-V, places its resources, derives every other format from
    // it, and adds a container per format to shaders, each a copy of layout. Returns whether it
    // compiled, and else why it failed where no diagnostic anchors it.
    private static bool CompileBound(ShaderTools tools, string basePath, ShaderContainer layout, IReadOnlyDictionary<string, (int, int)> places, List<ShaderContainer> shaders, List<ShaderDiagnostic> diagnostics, out string? failure)
    {
        string directory = Path.GetDirectoryName(basePath)!;
        string name = Path.GetFileName(basePath);
        string stage = layout.Stage == ShaderStage.Vertex ? "vertex" : "fragment";
        string profile = layout.Stage == ShaderStage.Vertex ? "vs_6_0" : "ps_6_0";
        string spirv = name + ".bound.spv";

        // A fragment keeps its whole interface. Direct3D 12 links a pixel stage to the vertex stage by register, and one
        // that ignores an input, such as the tint, would otherwise move every input after it and fail to link. The
        // optimizer drops such an input whatever the flag says, and it stays off here. Each GPU format's own compiler
        // optimizes after it.
        string[] keepInterface = layout.Stage == ShaderStage.Vertex ? [] : ["-fspv-preserve-interface", "-O0"];
        (int exit, string output, string errors) = Run(Binary(tools, "dxc"), directory, ["-spirv", .. keepInterface, "-T", profile, "-E", layout.EntryPoint, "-Fo", spirv, name + ".bound.fx"]);
        if (exit != 0)
        {
            List<ShaderDiagnostic> errorsOnly = [.. Diagnostics(output + '\n' + errors).Where(static diagnostic => !diagnostic.Warning).Select(Paired)];
            diagnostics.AddRange(errorsOnly);
            failure = errorsOnly.Count > 0 ? null : "the shader compiler failed: " + Flatten(output + errors);
            return false;
        }

        byte[] module = File.ReadAllBytes(Path.Combine(directory, spirv));
        if (SpirvBindings.Place(module, places) is { } unplaced)
        {
            failure = $"binds '{unplaced}', a resource the engine does not place. Declare parameters and textures at file scope, and scene globals in the {ShaderTemplate.SceneGlobalsBlock} block.";
            return false;
        }

        File.WriteAllBytes(Path.Combine(directory, spirv), module);
        shaders.Add(layout with { Format = Spirv, Code = module });

        string crossCompiler = Binary(tools, "spirv-cross");
        Task<(int, string, string)> msl = Task.Run(() => Run(crossCompiler, directory, spirv, "--msl", "--msl-version", "20100", "--msl-decoration-binding"));
        string? dxilFailure = CompileDxil(tools, directory, name, profile, crossCompiler, layout, shaders);
        (exit, output, errors) = msl.GetAwaiter().GetResult();
        failure = dxilFailure;
        if (failure is not null)
        {
            return false;
        }

        if (exit != 0)
        {
            failure = "the shader cross-compiler could not write it as MSL: " + Flatten(output + errors);
            return false;
        }

        shaders.Add(layout with { Format = Msl, Code = Encoding.UTF8.GetBytes(output.ReplaceLineEndings("\n")) });

        foreach (ShaderFormatTool further in tools.Further)
        {
            string compiled = name + "." + further.Format;
            (exit, output, errors) = Run(further.Tool, directory, "--stage", stage, "--entry", HlslEntryPoint, "--hlsl", name + ".bound.hlsl", "--spirv", spirv, "--out", compiled);
            if (exit != 0 || !File.Exists(Path.Combine(directory, compiled)))
            {
                failure = $"the {further.Format} shader tool failed: " + Flatten(output + errors);
                return false;
            }

            shaders.Add(layout with { Format = further.Format, EntryPoint = HlslEntryPoint, Code = File.ReadAllBytes(Path.Combine(directory, compiled)) });
        }

        return true;
    }

    // Writes the placed SPIR-V as HLSL and compiles that to DXIL, adding its container to shaders.
    // Returns why it failed, or null.
    private static string? CompileDxil(ShaderTools tools, string directory, string name, string profile, string crossCompiler, ShaderContainer layout, List<ShaderContainer> shaders)
    {
        (int exit, string output, string errors) = Run(crossCompiler, directory, name + ".bound.spv", "--hlsl", "--shader-model", "60", "--output", name + ".bound.hlsl");
        if (exit != 0)
        {
            return "the shader cross-compiler could not write it as HLSL: " + Flatten(output + errors);
        }

        string dxil = name + "." + Dxil;
        (exit, output, errors) = Run(Binary(tools, "dxc"), directory, "-T", profile, "-E", HlslEntryPoint, "-Fo", dxil, name + ".bound.hlsl");
        if (exit != 0)
        {
            return "the shader compiler could not compile it to DXIL: " + Flatten(output + errors);
        }

        byte[] signed = File.ReadAllBytes(Path.Combine(directory, dxil));
        if (!Signed(signed))
        {
            return "the shader compiler wrote DXIL without the validator's signature, which Direct3D 12 refuses. Restore the shader tools, whose DXC validates and signs on every host.";
        }

        shaders.Add(layout with { Format = Dxil, EntryPoint = HlslEntryPoint, Code = signed });

        return null;
    }

    // An undeclared paired sampler means Sample was handed something other than a texture parameter, and
    // an undeclared size means TextureSize was.
    private static ShaderDiagnostic Paired(ShaderDiagnostic diagnostic) =>
        diagnostic.Message.Contains($"'{ShaderTemplate.PairedSampler}", StringComparison.Ordinal)
            || diagnostic.Message.Contains($"'{ShaderTemplate.Region}", StringComparison.Ordinal) ? diagnostic with { Message = "samples a texture that is not a texture parameter. Call Sample(texture, uv) or Texel(texture, xy) with the parameter itself, not a function argument holding it." }
        : diagnostic.Message.Contains($"'{ShaderTemplate.Texels}", StringComparison.Ordinal) ? diagnostic with { Message = "sizes a texture that is not a texture parameter. Call TextureSize(texture) with the parameter itself, not a function argument holding it." }
        : diagnostic;

    // Why a fragment that reads a texture past Sample and TextureSize cannot ship, or null. Such a read
    // takes the texture bound for the parameter, which is a whole atlas page when the build packed the
    // texture.
    private static string? DirectRead(string fragment)
    {
        string code = Comment().Replace(fragment, " ");
        const string Fix = "Read a texel with Texel(texture, xy) and a size with TextureSize(texture), which read a texture packed into an atlas as its own";
        if (TextureMethod().Match(code) is { Success: true } method)
        {
            return $"reads a texture with {method.Groups["name"].Value}, which reads past the texture's own texels when an atlas holds it. {Fix}.";
        }

        // Every name a texture is declared under, one or several to a declaration and with or without a texel
        // type. An index may follow the name past the parentheses that wrap it.
        IEnumerable<string> names = TextureNames().Matches(code)
            .SelectMany(static declared => declared.Groups["names"].Value.Split(','))
            .Select(static declared => Identifier().Match(declared).Value)
            .Where(static name => name.Length > 0)
            .Prepend(ShaderTemplate.SpriteTexture)
            .Distinct(StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (Regex.IsMatch(code, $@"\b{Regex.Escape(name)}[\s)]*\["))
            {
                return $"indexes the texture '{name}', which reads past the texture's own texels when an atlas holds it. {Fix}.";
            }
        }

        return null;
    }

    // DXC's 'file:line:column: error: message', or 'fatal error', one per diagnostic. The source excerpt and caret
    // lines that follow each one match nothing.
    internal static List<ShaderDiagnostic> Diagnostics(string output)
    {
        List<ShaderDiagnostic> diagnostics = [];
        foreach (string line in output.Split('\n'))
        {
            Match match = DiagnosticLine().Match(line.TrimEnd('\r'));
            if (match.Success)
            {
                diagnostics.Add(new ShaderDiagnostic(
                    match.Groups["file"].Value,
                    int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture),
                    match.Groups["severity"].Value == "warning",
                    match.Groups["message"].Value.Trim()));
            }
        }

        return diagnostics;
    }

    // The tool's binary for this host. The package lays a folder out per runtime identifier, macOS as
    // one universal binary. NuGet extracts without the executable bit. It is restored before the
    // first run.
    internal static string Binary(ShaderTools tools, string name)
    {
        string architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        string host = OperatingSystem.IsWindows() ? "win-" + architecture
            : OperatingSystem.IsMacOS() ? "osx"
            : "linux-" + architecture;
        string path = Path.Combine(tools.Package, "tools", host, "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);

        if (!File.Exists(path))
        {
            throw new IOException($"The shader tool '{path}' is missing. Restore the project, which downloads it for a game with shaders.");
        }

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            UnixFileMode mode = File.GetUnixFileMode(path);
            if ((mode & UnixFileMode.UserExecute) == 0)
            {
                File.SetUnixFileMode(path, mode | Execute);
            }
        }

        return path;
    }

    // Run beside the sources and handed their bare names. No machine path reaches a diagnostic's
    // anchor or a shipped file.
    internal static (int ExitCode, string Output, string Errors) Run(string executable, string workingDirectory, params string[] arguments)
    {
        ProcessStartInfo start = new(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)
            ?? throw new IOException($"The shader tool '{executable}' did not start. Restore the project, and check that the tool runs on this host.");

        Task<string> errors = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        string error = errors.GetAwaiter().GetResult();
        process.WaitForExit();

        return (process.ExitCode, output, error);
    }

    private static void Write(string path, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source);
    }

    // Every file a compile wrote. Its directory is its own, and holds no other shader's files.
    private static void DeleteIntermediates(string basePath)
    {
        string directory = Path.GetDirectoryName(basePath)!;
        if (Directory.Exists(directory))
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                File.Delete(file);
            }
        }
    }

    private static ShaderCompilation Failed(string? failure, IReadOnlyList<ShaderDiagnostic> diagnostics) =>
        new(null, [], false, diagnostics, failure);

    private static string Flatten(string output) => output.Trim().ReplaceLineEndings(" ");

    [GeneratedRegex(@"^(?<file>.+?):(?<line>\d+):(?<column>\d+):\s*(?:fatal\s+)?(?<severity>error|warning):\s*(?<message>.*)$")]
    private static partial Regex DiagnosticLine();

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    // The members that read a texture without the engine's Sample. No other HLSL type has them.
    [GeneratedRegex(@"\.\s*(?<name>Load|GetDimensions|Gather\w*|mips)\b")]
    private static partial Regex TextureMethod();

    [GeneratedRegex(@"\bTexture2D\s*(?:<[^>]*>)?\s*(?<names>[^;(){}=]+)")]
    private static partial Regex TextureNames();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Identifier();
}
