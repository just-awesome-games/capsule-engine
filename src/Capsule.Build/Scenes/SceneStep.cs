using System.IO.Compression;
using Capsule.Build.Caching;
using Capsule.Build.Registry;
using Capsule.Scenes;

namespace Capsule.Build.Scenes;

/// <summary>
/// Every scene document, authored or imported, validated and re-emitted compact and gzipped
/// where it ships, and each key declared as a constant.
/// </summary>
internal static class SceneStep
{
    private const string Step = "scenes";

    /// <summary>How documents and tile files compress. A publish spends the time to ship the smallest, and any other build compresses fastest.</summary>
    internal static CompressionLevel Compression(PipelinePass pass) =>
        pass.Requests.Shipping ? CompressionLevel.SmallestSize : CompressionLevel.Fastest;

    internal static void Run(PipelinePass pass)
    {
        CompressionLevel level = Compression(pass);
        foreach ((Source document, string attribute) in pass.Each(
            Step,
            pass.Of(AssetType.Scenes),
            source => Derivation.Of(source, $"gzip={level}"),
            (source, files) =>
            {
                // Reading it as text drops any byte order mark an editor added.
                SceneDocument document = SceneDocument.Parse(File.ReadAllText(pass.Full(source.Path)));
                files.Write(source.Key + ShippedSceneDocument.Extension, path => ShippedSceneDocument.Write(document, path, level));

                return SceneMembers.Attribute(document, source.Key);
            },
            DerivationCacheJsonContext.Default.String))
        {
            pass.Assets.Beside(GeneratedAttributes.SceneDocumentDeclaration);
            pass.Assets.Index.Scene(document);
            pass.Declare(document, attribute, SceneMembers.Write);
        }
    }
}
