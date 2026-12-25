using System.Buffers.Binary;
using System.Text;

namespace Capsule.Rendering;

// The pipeline stage a compiled shader runs in.
internal enum ShaderStage : byte
{
    Vertex,
    Fragment,
}

// One parameter as a compiled shader binds it: a value at its byte offset in its uniform buffer, the
// scene globals' when Global and else the material's, or a texture at its sampler slot, the sprite's
// being 0 and the light's 1.
internal readonly record struct ShaderBinding(string Name, ShaderParameterKind Kind, bool Global, int Location);

// One stage of one shader compiled to one GPU format, as the asset build ships it at
// {name}.{format}.shader: the code, its entry point, the resource counts SDL's GPU API creates a shader
// with, and the parameter table the host binds a material through. The material's uniform buffer is
// slot 0, the scene globals' slot 1 and a screen read's slot 2. A screen read's texture is its last sampler.
// A fragment's Code multiplies its colour by the light. Its UnlitCode does not, and a draw that binds no light
// takes it. UnlitCode is empty for a vertex stage and for a fragment that reads the picture, whose one form never
// multiplies. Both forms share the layout.
internal sealed record ShaderContainer(
    string Format,
    ShaderStage Stage,
    string EntryPoint,
    int Samplers,
    int StorageTextures,
    int StorageBuffers,
    int UniformBuffers,
    ShaderBinding[] Parameters,
    byte[] Code,
    byte[] UnlitCode)
{
    // The layout version this file reads and writes. A change to the layout bumps it, and every shader rebuilds.
    internal const byte Version = 4;

    // The extension every container ships under, after its format.
    internal const string Extension = ".shader";

    // The folder of asset names the engine's own stages ship under in a platform's further format.
    internal const string EngineStages = "capsule/";

    private static ReadOnlySpan<byte> Magic => "CSHD"u8;

    // The file name suffix of a container in format, as .spirv.shader.
    internal static string Suffix(string format) => "." + format + Extension;

    internal byte[] Write()
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write((byte)Stage);
        WriteString(writer, Format);
        WriteString(writer, EntryPoint);
        writer.Write(checked((ushort)Samplers));
        writer.Write(checked((ushort)StorageTextures));
        writer.Write(checked((ushort)StorageBuffers));
        writer.Write(checked((ushort)UniformBuffers));
        writer.Write(checked((ushort)Parameters.Length));
        foreach (ShaderBinding parameter in Parameters)
        {
            WriteString(writer, parameter.Name);
            writer.Write((byte)parameter.Kind);
            writer.Write(parameter.Global);
            writer.Write(checked((ushort)parameter.Location));
        }

        writer.Write(Code.Length);
        writer.Write(Code);
        writer.Write(UnlitCode.Length);
        writer.Write(UnlitCode);
        writer.Flush();

        return stream.ToArray();
    }

    // Reads a container Write wrote. A refusal names the file as name.
    internal static ShaderContainer Read(ReadOnlySpan<byte> bytes, string name)
    {
        if (bytes.Length < 6 || !bytes[..4].SequenceEqual(Magic) || bytes[4] != Version)
        {
            throw new InvalidDataException($"Shader '{name}' is not a version {Version} Capsule shader. Rebuild the game so the shipped shader and the engine agree.");
        }

        ShaderStage stage = (ShaderStage)bytes[5];
        int at = 6;
        string format = ReadString(bytes, ref at);
        string entryPoint = ReadString(bytes, ref at);
        int samplers = ReadUInt16(bytes, ref at);
        int storageTextures = ReadUInt16(bytes, ref at);
        int storageBuffers = ReadUInt16(bytes, ref at);
        int uniformBuffers = ReadUInt16(bytes, ref at);

        ShaderBinding[] parameters = new ShaderBinding[ReadUInt16(bytes, ref at)];
        for (int i = 0; i < parameters.Length; i++)
        {
            string parameter = ReadString(bytes, ref at);
            ShaderParameterKind kind = (ShaderParameterKind)bytes[at];
            bool global = bytes[at + 1] != 0;
            at += 2;
            parameters[i] = new ShaderBinding(parameter, kind, global, ReadUInt16(bytes, ref at));
        }

        byte[] code = ReadCode(bytes, ref at);
        byte[] unlitCode = ReadCode(bytes, ref at);

        return new ShaderContainer(format, stage, entryPoint, samplers, storageTextures, storageBuffers, uniformBuffers, parameters, code, unlitCode);
    }

    private static byte[] ReadCode(ReadOnlySpan<byte> bytes, ref int at)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
        at += sizeof(int);
        byte[] code = bytes.Slice(at, length).ToArray();
        at += length;

        return code;
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(checked((ushort)bytes.Length));
        writer.Write(bytes);
    }

    private static string ReadString(ReadOnlySpan<byte> bytes, ref int at)
    {
        int length = ReadUInt16(bytes, ref at);
        string value = Encoding.UTF8.GetString(bytes.Slice(at, length));
        at += length;

        return value;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, ref int at)
    {
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
        at += sizeof(ushort);

        return value;
    }
}
