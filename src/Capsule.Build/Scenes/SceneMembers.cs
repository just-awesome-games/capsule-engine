using System.Text;
using Capsule.Build.Registry;
using Capsule.Scenes;

namespace Capsule.Build.Scenes;

/// <summary>
/// Writes a scene document's member: a <c>SceneKey</c> constant carrying the attribute the generator
/// composes the scene registry from.
/// </summary>
internal static class SceneMembers
{
    internal static void Write(StringBuilder code, string indent, string identifier, Source document, string attribute)
    {
        code.Append(indent).Append("/// <summary>The scene document <c>").Append(document.Key).AppendLine("</c>.</summary>");
        code.Append(indent).Append('[').Append(attribute).AppendLine("]");
        code.Append(indent).Append("public static ").Append(GeneratedTypes.SceneKey).Append(' ').Append(identifier)
            .Append(" => new ").Append(GeneratedTypes.SceneKey).Append('(').Append(Literal.Of(document.Key)).AppendLine(");");
    }

    /// <summary>The attribute marking one document's key member: its key, and the baseScene it names.</summary>
    internal static string Attribute(SceneDocument scene, string key) =>
        $"{GeneratedAttributes.SceneDocumentName}(Key = {Literal.Of(key)}{(scene.BaseScene is { } baseScene ? $", BaseScene = {Literal.Of(baseScene)}" : string.Empty)})";
}
