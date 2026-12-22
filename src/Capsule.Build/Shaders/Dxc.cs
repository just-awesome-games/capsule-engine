using System.Runtime.InteropServices;
using System.Text;

namespace Capsule.Build.Shaders;

/// <summary>DXC, the DirectX Shader Compiler, called through its COM interfaces as <c>dxcapi.h</c> declares them.</summary>
/// <remarks>
/// Safe to call concurrently. Each compile creates its own compiler on a thread of its own, and reads each file
/// its source includes through <see cref="DirectoryIncludes"/>.
/// </remarks>
internal static unsafe partial class Dxc
{
    // CLSID_DxcCompiler, IID_IDxcCompiler3 and IID_IDxcOperationResult.
    private static readonly Guid CompilerClass = new("73e22d93-e6ce-47f3-b5bf-f0664f39c1b0");
    private static readonly Guid CompilerInterface = new("228b4687-5a6a-4730-900c-9702b2203f54");
    private static readonly Guid ResultInterface = new("cedb484a-d4e9-445a-b991-ca21ca157dc2");

    // DXC_CP_ACP: text in the encoding its byte order mark names, and UTF-8 without one, as the command-line
    // tool reads a file.
    private const uint MarkedOrUtf8 = 0;

    /// <summary>
    /// Compiles <paramref name="source"/> in <paramref name="directory"/> with the command-line tool's
    /// <paramref name="options"/>, such as <c>-T ps_6_0</c>, or preprocesses it with <c>-P</c>.
    /// </summary>
    /// <param name="text">What <paramref name="source"/> holds, or null to read it.</param>
    /// <param name="missing">Told the full path of each file an include looked for and did not find, or null.</param>
    /// <returns>The compiled object or preprocessed text, or null when it failed, and the errors and warnings as the command-line tool prints them.</returns>
    /// <exception cref="FormatException">The file name is not ASCII, which crashes the library where the command-line tool only garbled it.</exception>
    internal static (byte[]? Object, string Messages) Compile(ShaderTools tools, string directory, string source, byte[]? text, Action<string>? missing, params string[] options)
    {
        if (!Ascii.IsValid(source))
        {
            throw new FormatException($"names the shader compiler the file '{source}', which it cannot take. Name a shader with ASCII letters, digits, '-' and '_'.");
        }

        ShaderLibraries.Use(tools);
        byte[] read = text ?? File.ReadAllBytes(Path.Combine(directory, source));

        // The path resolves lexically, as the build records and checks each include.
        byte[]? Include(string name)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                return File.ReadAllBytes(path);
            }

            missing?.Invoke(path);

            return null;
        }

        return ShaderLibraries.OnDeepStack(() => Compile(Include, read, [.. options, source]));
    }

    private static (byte[]? Object, string Messages) Compile(Func<string, byte[]?> include, byte[] text, string[] arguments)
    {
        nint[] wide = [.. arguments.Select(Wide)];
        IDxcUtils* utils = null;
        IDxcIncludeHandler.Vtable includeMethods = DirectoryIncludes.Vtable;
        DirectoryIncludes includes = new() { Methods = &includeMethods, Read = GCHandle.Alloc(include) };
        IDxcCompiler3* compiler = null;
        IDxcOperationResult* result = null;
        IDxcBlob* errors = null;
        IDxcBlob* compiled = null;
        try
        {
            Guid compilerClass = CompilerClass;
            Guid compilerInterface = CompilerInterface;
            Guid resultInterface = ResultInterface;
            Guid utilsClass = UtilsClass;
            Guid utilsInterface = UtilsInterface;
            Check(DxcCreateInstance(&compilerClass, &compilerInterface, (void**)&compiler));
            Check(DxcCreateInstance(&utilsClass, &utilsInterface, (void**)&utils));
            includes.Utils = utils;

            fixed (byte* bytes = text)
            fixed (nint* pointers = wide)
            {
                DxcBuffer buffer = new() { Ptr = bytes, Size = (nuint)text.Length, Encoding = MarkedOrUtf8 };
                Check(compiler->Methods->Compile(compiler, &buffer, pointers, (uint)wide.Length, &includes, &resultInterface, (void**)&result));
            }

            int status;
            Check(result->Methods->GetStatus(result, &status));
            Check(result->Methods->GetErrorBuffer(result, &errors));
            string messages = errors is null ? string.Empty : Encoding.UTF8.GetString(Bytes(errors)).TrimEnd('\0');
            if (status < 0)
            {
                return (null, messages);
            }

            Check(result->Methods->GetResult(result, &compiled));

            return (compiled is null ? null : Bytes(compiled).ToArray(), messages);
        }
        finally
        {
            if (compiled is not null)
            {
                compiled->Methods->Release(compiled);
            }

            if (errors is not null)
            {
                errors->Methods->Release(errors);
            }

            if (result is not null)
            {
                result->Methods->Release(result);
            }

            if (compiler is not null)
            {
                compiler->Methods->Release(compiler);
            }

            if (utils is not null)
            {
                utils->Methods->Release(utils);
            }

            includes.Read.Free();

            foreach (nint argument in wide)
            {
                Marshal.FreeHGlobal(argument);
            }
        }
    }

    // A null-terminated wchar_t string, which is UTF-16 on Windows and UTF-32 elsewhere.
    private static nint Wide(string text)
    {
        byte[] bytes = (OperatingSystem.IsWindows() ? Encoding.Unicode : Encoding.UTF32).GetBytes(text + '\0');
        nint memory = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, memory, bytes.Length);

        return memory;
    }

    // A blob's bytes, which live as long as the blob.
    private static ReadOnlySpan<byte> Bytes(IDxcBlob* blob) =>
        new(blob->Methods->GetBufferPointer(blob), checked((int)blob->Methods->GetBufferSize(blob)));

    private static void Check(int hresult)
    {
        if (hresult < 0)
        {
            throw new IOException($"The shader compiler library failed with HRESULT 0x{hresult:X8}. Build again, and restore the shader tools if it fails the same way.");
        }
    }

    [DllImport(ShaderLibraries.Dxc, ExactSpelling = true)]
    private static extern int DxcCreateInstance(Guid* rclsid, Guid* riid, void** ppv);

    // Each interface as dxcapi.h declares it: a pointer to its methods, IUnknown's three first, then its own in order.
    // DXC fills every field.
#pragma warning disable CS0649

    private struct DxcBuffer
    {
        public void* Ptr;
        public nuint Size;
        public uint Encoding;
    }

    private struct IDxcCompiler3
    {
        public Vtable* Methods;

        public struct Vtable
        {
            public nint QueryInterface;
            public nint AddRef;
            public delegate* unmanaged<IDxcCompiler3*, nuint> Release;
            public delegate* unmanaged<IDxcCompiler3*, DxcBuffer*, nint*, uint, void*, Guid*, void**, int> Compile;
        }
    }

    private struct IDxcOperationResult
    {
        public Vtable* Methods;

        public struct Vtable
        {
            public nint QueryInterface;
            public nint AddRef;
            public delegate* unmanaged<IDxcOperationResult*, nuint> Release;
            public delegate* unmanaged<IDxcOperationResult*, int*, int> GetStatus;
            public delegate* unmanaged<IDxcOperationResult*, IDxcBlob**, int> GetResult;
            public delegate* unmanaged<IDxcOperationResult*, IDxcBlob**, int> GetErrorBuffer;
        }
    }

    // GetErrorBuffer's IDxcBlobEncoding begins as IDxcBlob does, which is all this reads of it.
    private struct IDxcBlob
    {
        public Vtable* Methods;

        public struct Vtable
        {
            public nint QueryInterface;
            public nint AddRef;
            public delegate* unmanaged<IDxcBlob*, nuint> Release;
            public delegate* unmanaged<IDxcBlob*, void*> GetBufferPointer;
            public delegate* unmanaged<IDxcBlob*, nuint> GetBufferSize;
        }
    }
#pragma warning restore CS0649
}
