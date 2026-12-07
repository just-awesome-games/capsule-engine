using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Capsule.Build.Shaders;

/// <summary>
/// The shader tools' native libraries, DXC's and SPIRV-Cross's, which the build calls inside its own process
/// in place of starting a command-line tool for each compile.
/// </summary>
/// <remarks>
/// A process loads them from one package, the first that <see cref="Use"/> names. A failure inside a
/// library ends the build's process, where a command-line tool's ended only that compile.
/// </remarks>
internal static class ShaderLibraries
{
    /// <summary>DXC, as <c>dxcompiler.dll</c>, <c>libdxcompiler.so</c> or <c>libdxcompiler.dylib</c>.</summary>
    internal const string Dxc = "dxcompiler";

    /// <summary>SPIRV-Cross's C API, as <c>spirv-cross-c-shared.dll</c> or <c>libspirv-cross-c-shared.so</c> or <c>.dylib</c>.</summary>
    internal const string SpirvCross = "spirv-cross-c-shared";

    // The command-line tools link a 10 MB stack, which a deeply nested shader needs. A .NET thread has 1.5 MB.
    private const int StackSize = 16 << 20;

    private static readonly Lock Gate = new();

    private static string? Package;

    [ThreadStatic]
    private static bool DeepStack;

    static ShaderLibraries() => NativeLibrary.SetDllImportResolver(typeof(ShaderLibraries).Assembly, Resolve);

    /// <summary>Names the package the libraries load from, before the first call into either.</summary>
    /// <exception cref="IOException">The package lacks a library for this host.</exception>
    internal static void Use(ShaderTools tools)
    {
        foreach (string library in (ReadOnlySpan<string>)[Dxc, SpirvCross])
        {
            if (!File.Exists(PathOf(tools.Package, library)))
            {
                throw new IOException($"The shader tool library '{PathOf(tools.Package, library)}' is missing. Restore the project, which downloads it for a game with shaders.");
            }
        }

        lock (Gate)
        {
            Package ??= tools.Package;
            if (Package != tools.Package)
            {
                throw new InvalidOperationException($"The shader tool libraries are loaded from '{Package}', and a process loads them once. '{tools.Package}' needs a process of its own.");
            }
        }
    }

    /// <summary>When each of the package's libraries for this host was last written, which tools built in place change.</summary>
    /// <remarks>DXC's command-line tool compiles through its library, which this stamps.</remarks>
    internal static string Stamp(ShaderTools tools) =>
        $"{File.GetLastWriteTimeUtc(PathOf(tools.Package, Dxc)).Ticks},{File.GetLastWriteTimeUtc(PathOf(tools.Package, SpirvCross)).Ticks}";

    /// <summary>Calls into a library on a thread whose stack is as deep as its command-line tool's.</summary>
    internal static T OnDeepStack<T>(Func<T> call)
    {
        if (DeepStack)
        {
            return call();
        }

        T result = default!;
        ExceptionDispatchInfo? thrown = null;
        Thread thread = new(
            () =>
            {
                DeepStack = true;
                try
                {
                    result = call();
                }
                catch (Exception ex)
                {
                    thrown = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    DeepStack = false;
                }
            },
            StackSize);
        thread.Start();
        thread.Join();
        thrown?.Throw();

        return result;
    }

    /// <summary>
    /// The package's folder for an operating system and architecture, which holds the command-line tools in
    /// <c>bin/</c> and, off Windows, the libraries in <c>lib/</c>. macOS has one universal folder.
    /// </summary>
    internal static string HostTools(string package, Architecture architecture)
    {
        string folder = architecture == Architecture.Arm64 ? "arm64" : "x64";
        string host = OperatingSystem.IsWindows() ? "win-" + folder
            : OperatingSystem.IsMacOS() ? "osx"
            : "linux-" + folder;

        return Path.Combine(package, "tools", host);
    }

    // Each library's file in the package. Windows keeps it beside the command-line tools in bin/, and Linux
    // and macOS in lib/. The library is the build process's own architecture, which an emulated build
    // differs from the machine's in.
    private static string PathOf(string package, string library)
    {
        string host = HostTools(package, RuntimeInformation.ProcessArchitecture);

        return OperatingSystem.IsWindows() ? Path.Combine(host, "bin", library + ".dll")
            : OperatingSystem.IsMacOS() ? Path.Combine(host, "lib", "lib" + library + ".dylib")
            : Path.Combine(host, "lib", "lib" + library + ".so");
    }

    private static nint Resolve(string library, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath) =>
        library is Dxc or SpirvCross && Package is { } package ? NativeLibrary.Load(PathOf(package, library)) : 0;
}
