using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Capsule.Build.Shaders;

/// <summary>Reads the <c>.fxh</c> files a shader includes into the one source its fragment compiles from.</summary>
/// <remarks>
/// The compiler's preprocessor reads each beside the file naming it, and <c>#pragma once</c> and conditionals work as in
/// any C preprocessor. Every file it read must be a <c>.fxh</c> under the asset root, spelled as the disk spells it.
/// Line directives name each file as the walk spells it, and an error reports the file and line it is in.
/// </remarks>
internal static partial class ShaderIncludes
{
    /// <summary>The extension of a file of shader code that shaders include and that never compiles on its own.</summary>
    internal const string Extension = ".fxh";

    /// <summary>The source of the shader at <paramref name="path"/>, with every file it includes read in.</summary>
    /// <remarks>A shader that names no include is its own text, and runs no preprocessor.</remarks>
    /// <param name="project">The full path of the project directory, which <paramref name="path"/> is relative to.</param>
    /// <param name="path">The shader as the walk spells it.</param>
    /// <param name="text">The shader's own text.</param>
    /// <param name="reads">Records each file the shader includes, and each its includes looked for and did not find, where a file added later would be read instead.</param>
    /// <param name="failures">Gains why the source could not be read, at the file and line of each cause.</param>
    /// <returns>The source, or null when <paramref name="failures"/> gained a failure.</returns>
    internal static string? Preprocess(ShaderTools tools, string project, string path, string text, BuildRequests requests, Action<string> reads, List<ShaderDiagnostic> failures)
    {
        if (!Include().IsMatch(text))
        {
            return text;
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(path, project))!;
        (byte[]? preprocessed, string messages) = Dxc.Compile(tools, directory, Path.GetFileName(path), text: null, missing: reads, "-P");
        failures.AddRange(ShaderCompiler.Diagnostics(messages).Where(static diagnostic => !diagnostic.Warning).Select(diagnostic => diagnostic with { File = Walked(project, directory, diagnostic.File) }));
        if (failures.Count > 0 || preprocessed is null)
        {
            return null;
        }

        string source = Encoding.UTF8.GetString(preprocessed).TrimEnd('\0');

        // A directive's first line enters a file the line before it includes, and any other returns to one.
        StringBuilder walked = new();
        HashSet<string> checkedFiles = new(StringComparer.Ordinal);
        string current = path;
        int next = 1;
        foreach (string line in source.ReplaceLineEndings("\n").Split('\n'))
        {
            if (LineDirective().Match(line) is not { Success: true } directive)
            {
                walked.Append(line).Append('\n');
                next++;
                continue;
            }

            int number = int.Parse(directive.Groups["line"].Value, CultureInfo.InvariantCulture);
            string file = Walked(project, directory, directive.Groups["file"].Value);
            if (number == 1 && !string.Equals(file, path, StringComparison.Ordinal) && checkedFiles.Add(file))
            {
                if (Refusal(file, requests) is { } refusal)
                {
                    failures.Add(new ShaderDiagnostic(current, next, 1, false, refusal));
                }
                else
                {
                    reads(file);
                }
            }

            current = file;
            next = number;
            walked.Append(CultureInfo.InvariantCulture, $"#line {number} \"{file.Replace("\"", "\\\"", StringComparison.Ordinal)}\"\n");
        }

        return failures.Count > 0 ? null : walked.ToString();
    }

    // Why the build cannot read an included file into a shader, or null when it can.
    private static string? Refusal(string file, BuildRequests requests)
    {
        if (file.EndsWith(AssetType.Shaders.Extensions[0], StringComparison.OrdinalIgnoreCase))
        {
            return $"includes the shader \"{file}\", which compiles on its own. Move what the shaders share into a {Extension} file and include that.";
        }

        if (!file.EndsWith(Extension, StringComparison.Ordinal))
        {
            return $"includes \"{file}\", which is not a {Extension} file. Give shared shader code the {Extension} extension.";
        }

        foreach (Request source in requests.Sources)
        {
            if (source.Root is null && string.Equals(source.Path, file, StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(source.Path, file, StringComparison.Ordinal)
                    ? null
                    : $"includes \"{file}\", and the file is spelled \"{source.Path}\". Spell the include as the file is, which every platform's build needs.";
            }
        }

        return $"includes \"{file}\", which lies outside {requests.AssetRoot}. Keep shared shader code under {requests.AssetRoot}.";
    }

    // A path the preprocessor wrote, relative to the shader's directory or absolute, as the walk spells it.
    private static string Walked(string project, string directory, string written) =>
        BuildRequests.Relative(project, Path.GetFullPath(written.Replace("\\\\", "\\", StringComparison.Ordinal), directory));

    [GeneratedRegex(@"#\s*include\b")]
    private static partial Regex Include();

    [GeneratedRegex(@"^#line (?<line>\d+) ""(?<file>(?:[^""\\]|\\.)*)""$")]
    private static partial Regex LineDirective();
}
