using System.Diagnostics;

namespace Capsule.Tests.Build;

// One command of the dotnet these tests run under.
internal static class DotnetRun
{
    // The run's exit code and what it wrote to each stream. A run that outlasts the limit fails the test. A
    // command that starts MSBuild passes -nodeReuse:false, since a node it left behind would hold its output
    // pipes open and the read to their end would never return.
    internal static (int ExitCode, string Output, string Errors) Of(TimeSpan limit, params string[] arguments)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process run = Process.Start(start)!;
        Task<string> output = run.StandardOutput.ReadToEndAsync();
        Task<string> errors = run.StandardError.ReadToEndAsync();
        if (!run.WaitForExit(limit))
        {
            run.Kill(entireProcessTree: true);
            Assert.Fail($"dotnet {arguments[0]} ran past {limit.TotalMinutes} minutes.");
        }

        return (run.ExitCode, output.Result, errors.Result);
    }
}
