using System.Diagnostics;

namespace Capsule.Tests.Build;

// One target of a project file, run by the dotnet these tests run under.
internal static class MsbuildRun
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    // Whether the run succeeded, and what it wrote to each stream. A run that outlasts the limit fails the test.
    internal static (bool Succeeded, string Output, string Errors) Of(string project, string target, params string[] options)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in (string[])["msbuild", project, $"-t:{target}", .. options, "-nologo", "-nodeReuse:false"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process run = Process.Start(start)!;
        Task<string> output = run.StandardOutput.ReadToEndAsync();
        Task<string> errors = run.StandardError.ReadToEndAsync();
        if (!run.WaitForExit(Limit))
        {
            run.Kill(entireProcessTree: true);
            Assert.Fail($"dotnet msbuild ran past {Limit.TotalMinutes} minute.");
        }

        return (run.ExitCode == 0, output.Result, errors.Result);
    }
}
