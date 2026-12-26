namespace Capsule.Tests.Build;

// One target of a project file, run by the dotnet these tests run under.
internal static class MsbuildRun
{
    // Whether the run succeeded, and what it wrote to each stream.
    internal static (bool Succeeded, string Output, string Errors) Of(string project, string target, params string[] options)
    {
        (int exitCode, string output, string errors) = DotnetRun.Of(TimeSpan.FromMinutes(1), ["msbuild", project, $"-t:{target}", .. options, "-nologo", "-nodeReuse:false"]);

        return (exitCode == 0, output, errors);
    }
}
