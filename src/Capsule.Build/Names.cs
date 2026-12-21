using Capsule.Assets;
using Capsule.Build.Registry;

namespace Capsule.Build;

/// <summary>
/// One list of names a document declares, each of which becomes a generated member: non-empty, unique, an identifier,
/// and not the name of the generated class the member is declared on, which C# refuses (CS0542).
/// </summary>
/// <param name="reserved">The generated class the members are declared on.</param>
internal sealed class Names(string reserved)
{
    private readonly HashSet<string> _byName = new(StringComparer.Ordinal);
    private readonly NameTree<bool> _declared = new(reserved, string.Empty);

    /// <summary>Admits <paramref name="authored"/>, at <paramref name="position"/> as a refusal names it, and returns it.</summary>
    /// <exception cref="FormatException">The name is missing, repeated, no C# name, or the reserved class's.</exception>
    internal string Read(string? authored, string position)
    {
        if (authored is not { Length: > 0 } name)
        {
            throw new FormatException($"has {position} with no name. Each is reached by name. Give it a \"name\".");
        }

        if (!_byName.Add(name))
        {
            throw new FormatException(
                $"has {position} as a second \"{name}\". A game reaches each by name, and names are unique within their list. Rename one.");
        }

        if (AssetPaths.ToIdentifier(name) is not { } identifier)
        {
            throw new FormatException(
                $"has {position} named \"{name}\", which is no C# name. A name is letters, digits, '-' and '_', and does not start with a digit. Rename it.");
        }

        return _declared.Add([], identifier, name, true) switch
        {
            null => name,
            { Claimant: null } => throw new FormatException(
                $"has {position} named \"{name}\", which is the generated '{reserved}' class it would be declared on. Rename it."),
            { } refused => throw new FormatException(
                $"has {position} named \"{name}\" where \"{refused.Claimant}\" is already declared as '{identifier}'. Two names differing only in their separators are one C# name. Rename one."),
        };
    }
}
