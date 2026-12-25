using Capsule.Persistence;
using Capsule.Runtime;

namespace Capsule.Tests.Runtime;

// A platform whose content is a directory the spec shipped into, with a shader format of its own when one is
// named. A save storage is never asked for.
internal sealed class ContentPlatform(string root, string? shaderFormat = null) : HostPlatform
{
    protected internal override string? ShaderFormat => shaderFormat;

    protected internal override Stream OpenContent(string relativePath) => File.OpenRead(Path.Combine(root, relativePath));

    protected internal override ISaveStorage OpenSaveStorage(string localFolderName) => throw new NotSupportedException();
}
