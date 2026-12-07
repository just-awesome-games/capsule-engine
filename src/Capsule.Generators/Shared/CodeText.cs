using System.Text;
using Capsule.Assets;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Capsule.Generators;

// How a name or a value is spelled in generated C#.
internal static class CodeText
{
    /// <summary>The text as a quoted C# string literal.</summary>
    internal static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    /// <summary>The name as an identifier, escaped with <c>@</c> when it is a keyword.</summary>
    internal static string Identifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>The text with every character but a letter or digit replaced by an underscore: <c>Game.Door</c> is <c>Game_Door</c>.</summary>
    internal static string Underscored(string text) =>
        new(text.Select(static character => char.IsLetterOrDigit(character) ? character : '_').ToArray());

    /// <summary>
    /// A fully qualified type name as one identifier, distinct for each name: <c>global::Game.Door</c> is
    /// <c>Game_Door</c>, and <c>global::Game_Door</c> is <c>Game_0Door</c>.
    /// </summary>
    /// <remarks>
    /// A dot is an underscore, and an underscore is <c>_0</c>, which no dot can make since no name starts with a digit.
    /// A keyword's escaping <c>@</c> is dropped.
    /// </remarks>
    internal static string TypeIdentifier(string qualifiedName)
    {
        StringBuilder identifier = new();
        foreach (char character in qualifiedName.Substring("global::".Length))
        {
            _ = character switch
            {
                '_' => identifier.Append("_0"),
                '@' => identifier,
                _ => identifier.Append(char.IsLetterOrDigit(character) ? character : '_'),
            };
        }

        return identifier.ToString();
    }
}

internal static class TypeNaming
{
    // One leading segment an entity, camera, tile type or baseScene key drops, whichever kind the type
    // is. A shared list keeps every kind's key on the one rule scenes.md states.
    private static readonly string[] DomainSegments = ["Entities", "Cameras", "Tiles", "Scenes"];

    // The key an entity, camera, tile type or baseScene class claims: its namespace under the root, minus a
    // leading domain segment and a trailing segment repeating its own name, kebab-cased per segment
    // and joined with '/'. A type outside the root namespace claims just its kebab-cased name.
    internal static string KeyFor(string containingNamespace, string typeName, string rootNamespace) =>
        KeyFor(containingNamespace, typeName, rootNamespace, dropsDomain: true);

    // The document a scene class claims keeps its leading segment, since its namespace under the root
    // is the document's path under Assets/.
    internal static string DocumentKeyFor(string containingNamespace, string typeName, string rootNamespace) =>
        KeyFor(containingNamespace, typeName, rootNamespace, dropsDomain: false);

    private static string KeyFor(string containingNamespace, string typeName, string rootNamespace, bool dropsDomain)
    {
        string name = AssetPaths.FromTypeName(typeName);
        if (Relative(containingNamespace, rootNamespace) is not { } relative)
        {
            return name;
        }

        int start = dropsDomain && relative.Length > 0 && Array.IndexOf(DomainSegments, relative[0]) >= 0 ? 1 : 0;
        int end = relative.Length;

        // A type in a folder of its own name keys to that folder, not a level below it.
        if (end > start && string.Equals(relative[end - 1], typeName, StringComparison.Ordinal))
        {
            end--;
        }

        if (end <= start)
        {
            return name;
        }

        StringBuilder key = new();
        for (int i = start; i < end; i++)
        {
            key.Append(AssetPaths.FromTypeName(relative[i])).Append('/');
        }

        return key.Append(name).ToString();
    }

    // The namespace segments below the root, or null when the type is not under the root.
    private static string[]? Relative(string containingNamespace, string rootNamespace)
    {
        if (rootNamespace.Length == 0 || containingNamespace.Length == 0)
        {
            return null;
        }

        if (string.Equals(containingNamespace, rootNamespace, StringComparison.Ordinal))
        {
            return [];
        }

        return containingNamespace.Length > rootNamespace.Length
            && containingNamespace[rootNamespace.Length] == '.'
            && containingNamespace.StartsWith(rootNamespace, StringComparison.Ordinal)
                ? containingNamespace.Substring(rootNamespace.Length + 1).Split('.')
                : null;
    }

    internal static string RegistryProviderName(string assemblyName) => PerAssembly("CapsuleRegistryProvider", assemblyName);

    internal static string ClassTraitsName(string assemblyName) => PerAssembly("CapsuleClassTraits", assemblyName);

    // A generated class's name made unique to its assembly. The hash keeps two assembly names that underscore alike apart.
    private static string PerAssembly(string prefix, string assemblyName)
    {
        uint hash = 2166136261;
        foreach (char character in assemblyName)
        {
            hash ^= character;
            hash *= 16777619;
        }

        return $"{prefix}_{CodeText.Underscored(assemblyName)}_{hash.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)}";
    }
}
