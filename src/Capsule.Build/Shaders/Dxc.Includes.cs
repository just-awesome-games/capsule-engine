using System.Runtime.InteropServices;
using System.Text;

namespace Capsule.Build.Shaders;

// The include handler DXC reads every file a source includes through.
internal static unsafe partial class Dxc
{
    // CLSID_DxcUtils, IID_IDxcUtils, IID_IDxcIncludeHandler and IID_IUnknown.
    private static readonly Guid UtilsClass = new("6245d6af-66e0-48fd-80b4-4d271796748c");
    private static readonly Guid UtilsInterface = new("4605c4cb-2019-492a-ada4-65f20bb7d67f");
    private static readonly Guid IncludeHandlerInterface = new("7f61fc7d-950d-467f-b3e3-3c02fb49187c");
    private static readonly Guid UnknownInterface = new("00000000-0000-0000-c000-000000000046");

    // E_NOINTERFACE, and HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND).
    private const int NoInterface = unchecked((int)0x80004002);
    private const int FileNotFound = unchecked((int)0x80070002);

    // A null-terminated wchar_t string as Wide writes one.
    private static string FromWide(void* text)
    {
        if (OperatingSystem.IsWindows())
        {
            return new string((char*)text);
        }

        int length = 0;
        while (((uint*)text)[length] != 0)
        {
            length++;
        }

        return Encoding.UTF32.GetString((byte*)text, length * sizeof(uint));
    }

    /// <summary>
    /// An include handler that reads each file a source includes relative to the source's directory, as the
    /// command-line tool did from its working directory. No machine path reaches the compiler.
    /// </summary>
    /// <remarks>
    /// It lives on the compiling thread's stack for one compile, beside its methods, and so counts no
    /// references. Its fields after <see cref="Methods"/> are its own, which DXC never reads.
    /// </remarks>
    private struct DirectoryIncludes
    {
        public IDxcIncludeHandler.Vtable* Methods;
        public IDxcUtils* Utils;
        public GCHandle Directory;

        public static IDxcIncludeHandler.Vtable Vtable => new()
        {
            QueryInterface = &QueryInterface,
            AddRef = &AddRef,
            Release = &Release,
            LoadSource = &LoadSource,
        };

        [UnmanagedCallersOnly]
        private static int QueryInterface(IDxcIncludeHandler* self, Guid* id, void** instance)
        {
            bool known = *id == IncludeHandlerInterface || *id == UnknownInterface;
            *instance = known ? self : null;

            return known ? 0 : NoInterface;
        }

        // ULONG, which is 64-bit off Windows.
        [UnmanagedCallersOnly]
        private static nuint AddRef(IDxcIncludeHandler* self) => 1;

        [UnmanagedCallersOnly]
        private static nuint Release(IDxcIncludeHandler* self) => 1;

        // The file at fileName, which DXC names relative to the source's directory as the source spells it,
        // or absolute. The path resolves lexically, as the build records and checks each include.
        [UnmanagedCallersOnly]
        private static int LoadSource(IDxcIncludeHandler* self, void* fileName, IDxcBlob** source)
        {
            *source = null;
            DirectoryIncludes* includes = (DirectoryIncludes*)self;
            try
            {
                string path = Path.Combine((string)includes->Directory.Target!, FromWide(fileName));
                if (!File.Exists(path))
                {
                    return FileNotFound;
                }

                byte[] text = File.ReadAllBytes(path);
                fixed (byte* bytes = text)
                {
                    return includes->Utils->Methods->CreateBlob(includes->Utils, bytes, (uint)text.Length, MarkedOrUtf8, source);
                }
            }
            catch (Exception ex)
            {
                // No exception crosses back into the library.
                return ex.HResult < 0 ? ex.HResult : FileNotFound;
            }
        }
    }

#pragma warning disable CS0649
    private struct IDxcIncludeHandler
    {
        public Vtable* Methods;

        public struct Vtable
        {
            public delegate* unmanaged<IDxcIncludeHandler*, Guid*, void**, int> QueryInterface;
            public delegate* unmanaged<IDxcIncludeHandler*, nuint> AddRef;
            public delegate* unmanaged<IDxcIncludeHandler*, nuint> Release;
            public delegate* unmanaged<IDxcIncludeHandler*, void*, IDxcBlob**, int> LoadSource;
        }
    }

    // CreateBlob copies the bytes into a blob of DXC's, whose IDxcBlobEncoding begins as IDxcBlob does.
    private struct IDxcUtils
    {
        public Vtable* Methods;

        public struct Vtable
        {
            public nint QueryInterface;
            public nint AddRef;
            public delegate* unmanaged<IDxcUtils*, nuint> Release;
            public nint CreateBlobFromBlob;
            public nint CreateBlobFromPinned;
            public nint MoveToBlob;
            public delegate* unmanaged<IDxcUtils*, void*, uint, uint, IDxcBlob**, int> CreateBlob;
        }
    }
#pragma warning restore CS0649
}
