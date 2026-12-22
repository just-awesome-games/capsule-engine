using System.Text;
using Capsule.Assets;
using Capsule.Build.Registry;
using Capsule.Tiles;

namespace Capsule.Build.Tiles;

/// <summary>Writes a tile set's member: a class holding the key of each tile the set names. A misspelt tile is a compile error.</summary>
internal static class TileSetMembers
{
    internal static void Write(StringBuilder code, string indent, string identifier, Source source, TileSetFile set)
    {
        string[] names = Names.Of([.. set.Named.Select(static name => new Named(name))], identifier, "tiles");
        string member = GeneratedClass.Open(code, indent, $"The named tiles of <c>{source.Key}{TileSetFile.Extension}</c>.", identifier);
        foreach (string name in names)
        {
            code.Append(member).Append("/// <summary>The tile <c>").Append(name).AppendLine("</c>.</summary>");
            code.Append(member).Append("public static ").Append(GeneratedTypes.TileKey).Append(' ').Append(AssetPaths.Identifier(name))
                .Append(" => new ").Append(GeneratedTypes.TileKey).Append('(').Append(Literal.Of(source.Key)).Append(", ").Append(Literal.Of(name)).AppendLine(");");
        }

        GeneratedClass.Close(code, indent);
    }

    private sealed record Named(string? Name) : INamed;
}
