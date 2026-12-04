using System.Runtime.InteropServices;

namespace Capsule.Build.Shaders;

/// <summary>
/// SPIRV-Cross, called through its C API as <c>spirv_cross_c.h</c> declares it: a SPIR-V module written as
/// MSL or HLSL source, or reflected as JSON, with the options its command-line tool takes.
/// </summary>
/// <remarks>Safe to call concurrently. Each call owns a context, which owns everything the call creates.</remarks>
internal static unsafe class SpirvCross
{
    // SPVC_BACKEND_HLSL, SPVC_BACKEND_MSL and SPVC_BACKEND_JSON.
    private const int Hlsl = 2;
    private const int Msl = 3;
    private const int Json = 5;

    // SPVC_SUCCESS.
    private const int Success = 0;

    // SPVC_CAPTURE_MODE_TAKE_OWNERSHIP.
    private const int TakeOwnership = 1;

    // SPVC_COMPILER_OPTION_HLSL_BIT and SPVC_COMPILER_OPTION_MSL_BIT, which mark each backend's options.
    private const int HlslBit = 0x4000000;
    private const int MslBit = 0x8000000;

    // SPVC_COMPILER_OPTION_HLSL_SHADER_MODEL, SPVC_COMPILER_OPTION_MSL_VERSION and
    // SPVC_COMPILER_OPTION_MSL_ENABLE_DECORATION_BINDING.
    private const int HlslShaderModel = 13 | HlslBit;
    private const int MslVersion = 17 | MslBit;
    private const int MslEnableDecorationBinding = 49 | MslBit;

    /// <summary>The module's resources as JSON, as <c>spirv-cross --reflect</c> prints them.</summary>
    internal static (string? Text, string Error) Reflect(ShaderTools tools, byte[] spirv) => Write(tools, spirv, Json, []);

    /// <summary>
    /// The module as MSL 2.1, each resource at the index its binding decorates, as
    /// <c>spirv-cross --msl --msl-version 20100 --msl-decoration-binding</c> writes it.
    /// </summary>
    internal static (string? Text, string Error) WriteMsl(ShaderTools tools, byte[] spirv) =>
        Write(tools, spirv, Msl, [(MslVersion, 20100), (MslEnableDecorationBinding, 1)]);

    /// <summary>The module as shader model 6.0 HLSL, as <c>spirv-cross --hlsl --shader-model 60</c> writes it.</summary>
    internal static (string? Text, string Error) WriteHlsl(ShaderTools tools, byte[] spirv) =>
        Write(tools, spirv, Hlsl, [(HlslShaderModel, 60)]);

    // The text the backend writes, or null and the library's error.
    private static (string? Text, string Error) Write(ShaderTools tools, byte[] spirv, int backend, (int Option, uint Value)[] options)
    {
        ShaderLibraries.Use(tools);

        return ShaderLibraries.OnDeepStack(() => Write(spirv, backend, options));
    }

    private static (string? Text, string Error) Write(byte[] spirv, int backend, (int Option, uint Value)[] options)
    {
        nint context;
        if (spvc_context_create(&context) != Success)
        {
            throw new OutOfMemoryException("SPIRV-Cross could not create a context.");
        }

        try
        {
            nint parsed, compiler, compilerOptions;
            fixed (byte* words = spirv)
            {
                if (spvc_context_parse_spirv(context, (uint*)words, (nuint)(spirv.Length / sizeof(uint)), &parsed) != Success)
                {
                    return Failed(context);
                }
            }

            if (spvc_context_create_compiler(context, backend, parsed, TakeOwnership, &compiler) != Success
                || spvc_compiler_create_compiler_options(compiler, &compilerOptions) != Success)
            {
                return Failed(context);
            }

            foreach ((int option, uint value) in options)
            {
                if (spvc_compiler_options_set_uint(compilerOptions, option, value) != Success)
                {
                    return Failed(context);
                }
            }

            byte* text;
            if (spvc_compiler_install_compiler_options(compiler, compilerOptions) != Success
                || spvc_compiler_compile(compiler, &text) != Success)
            {
                return Failed(context);
            }

            // The text lives as long as the context.
            return (Marshal.PtrToStringUTF8((nint)text), string.Empty);
        }
        finally
        {
            spvc_context_destroy(context);
        }
    }

    // The context's last error.
    private static (string? Text, string Error) Failed(nint context) =>
        (null, Marshal.PtrToStringUTF8((nint)spvc_context_get_last_error_string(context)) ?? string.Empty);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_context_create(nint* context);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern void spvc_context_destroy(nint context);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern byte* spvc_context_get_last_error_string(nint context);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_context_parse_spirv(nint context, uint* spirv, nuint wordCount, nint* parsedIr);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_context_create_compiler(nint context, int backend, nint parsedIr, int mode, nint* compiler);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_compiler_create_compiler_options(nint compiler, nint* options);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_compiler_options_set_uint(nint options, int option, uint value);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_compiler_install_compiler_options(nint compiler, nint options);

    [DllImport(ShaderLibraries.SpirvCross, ExactSpelling = true)]
    private static extern int spvc_compiler_compile(nint compiler, byte** source);
}
