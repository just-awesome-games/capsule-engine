using System.ComponentModel;

namespace Capsule.Build.Configuration;

[Description("What a derived file came from: the tool, the source's path and its hash.")]
internal sealed class SourceJson
{
    [Description("The tool that derived the file.")]
    public string? Tool { get; set; }

    [Description("The source's path.")]
    public string? Path { get; set; }

    [Description("The source's hash.")]
    public string? Hash { get; set; }
}
