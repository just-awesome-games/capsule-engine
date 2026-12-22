using Capsule.Assets;
using Capsule.Build.Registry;

namespace Capsule.Build;

/// <summary>A part of a document that its list reaches by name.</summary>
internal interface INamed
{
    string? Name { get; }
}

/// <summary>The names a document's list declares, each of which becomes a generated member.</summary>
internal static class Names
{
    /// <summary>
    /// Every name <paramref name="declared"/> gives, in order: each non-empty, unique, an identifier, and not the name of
    /// the generated class the member is declared on, which C# refuses (CS0542).
    /// </summary>
    /// <param name="declared">The list, no item of which may be null. A null list declares nothing.</param>
    /// <param name="reserved">The generated class the members are declared on.</param>
    /// <param name="list">The list's member in the document, as a refusal names it.</param>
    /// <exception cref="FormatException">An item is null, or its name is missing, repeated, no C# name, or the reserved class's.</exception>
    internal static string[] Of<T>(IReadOnlyList<T?>? declared, string reserved, string list)
        where T : class, INamed
    {
        HashSet<string> byName = new(StringComparer.Ordinal);
        NameTree<bool> members = new(reserved, string.Empty);
        string[] names = new string[declared?.Count ?? 0];
        for (int i = 0; i < names.Length; i++)
        {
            string position = $"{list}[{i}]";
            T item = declared![i] ?? throw new FormatException($"has {position} as null. Each of \"{list}\" is an object. Write it, or remove the null.");
            if (item.Name is not { Length: > 0 } name)
            {
                throw new FormatException($"has {position} with no name. Each is reached by name. Give it a \"name\".");
            }

            if (!byName.Add(name))
            {
                throw new FormatException(
                    $"has {position} as a second \"{name}\". A game reaches each by name, and names are unique within their list. Rename one.");
            }

            if (AssetPaths.ToIdentifier(name) is not { } identifier)
            {
                throw new FormatException(
                    $"has {position} named \"{name}\", which is no C# name. A name is letters, digits, '-' and '_', and does not start with a digit. Rename it.");
            }

            if (members.Add([], identifier, name, true) is { } refused)
            {
                throw new FormatException(refused.Claimant is null
                    ? $"has {position} named \"{name}\", which is the generated '{reserved}' class it would be declared on. Rename it."
                    : $"has {position} named \"{name}\" where \"{refused.Claimant}\" is already declared as '{identifier}'. Two names differing only in their separators are one C# name. Rename one.");
            }

            names[i] = name;
        }

        return names;
    }
}
