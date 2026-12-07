using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

/// <summary>What a shell's entry point is built from: every referenced logic assembly's registry provider.</summary>
/// <param name="RuntimePresent">Whether the shell references the runtime, without which it gets no entry point.</param>
/// <param name="Providers">Every valid provider, sorted by assembly name.</param>
/// <param name="InvalidAssemblies">Every referenced assembly whose registry metadata is malformed.</param>
/// <param name="StringsPresent">Whether the shell sees a <c>CapsuleStrings</c> type, whose table its boot passes.</param>
internal readonly record struct BootModel(
    bool RuntimePresent,
    EquatableArray<RegistryProviderModel> Providers,
    EquatableArray<string> InvalidAssemblies,
    bool StringsPresent)
{
    /// <summary>The model of an assembly that is not a shell.</summary>
    internal static BootModel None => default;
}

/// <summary>One referenced logic assembly's registry provider, and every key the assembly claims.</summary>
/// <param name="QualifiedName">The fully qualified provider class the shell's entry point calls.</param>
internal readonly record struct RegistryProviderModel(
    string AssemblyName,
    string QualifiedName,
    EquatableArray<RegistryClaimModel> Claims);

/// <summary>
/// What a registry claim attribute claims a key for. A logic assembly writes the value as an int
/// and the shell reads it back.
/// </summary>
/// <remarks>A member's value never changes.</remarks>
internal enum RegistryClaimKind
{
    Entity = 0,
    SceneDocument = 1,
}

/// <summary>One key a referenced logic assembly claims, as its registry claim attribute records it.</summary>
/// <param name="DeclaringType">The claiming class, as a message names it.</param>
/// <param name="DeclaringAssembly">The assembly declaring that class.</param>
internal readonly record struct RegistryClaimModel(RegistryClaimKind Kind, string Key, string DeclaringType, string DeclaringAssembly)
{
    /// <summary>The claiming class with its assembly, as <c>Game.Door, Game.Logic</c>.</summary>
    internal string AssemblyQualified => DeclaringType + ", " + DeclaringAssembly;
}

/// <summary>What <c>CapsuleBoot.g.cs</c> holds: every logic assembly's registry, and the drivers and payloads the shell declares itself.</summary>
/// <param name="Generates">Whether the assembly gets the file at all: only a shell referencing the runtime does.</param>
/// <param name="Providers">Every referenced logic assembly's registry provider, sorted by assembly name.</param>
/// <param name="Drivers">Every sound input driver the shell declares, by qualified name.</param>
/// <param name="Payloads">Every sound scene payload the shell declares, by qualified name.</param>
/// <param name="Diagnostics">Every fault found resolving the plan.</param>
/// <param name="PassesStrings">Whether the entry point passes <c>CapsuleStrings.Table</c> to the engine.</param>
internal readonly record struct BootPlan(
    bool Generates,
    EquatableArray<RegistryProviderModel> Providers,
    EquatableArray<NamedClassModel> Drivers,
    EquatableArray<NamedClassModel> Payloads,
    EquatableArray<Diagnostic> Diagnostics,
    bool PassesStrings);

// Reads every referenced assembly's registry metadata: the provider a logic assembly declares, and the
// keys it claims. Only a shell that references the runtime is described.
internal static class BootDescriber
{
    internal static BootModel Describe(Compilation compilation)
    {
        ImmutableArray<RegistryProviderModel>.Builder providers = ImmutableArray.CreateBuilder<RegistryProviderModel>();
        ImmutableArray<string>.Builder invalid = ImmutableArray.CreateBuilder<string>();
        foreach (IAssemblySymbol assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            AttributeData? providerAttribute = null;
            ImmutableArray<RegistryClaimModel>.Builder claims = ImmutableArray.CreateBuilder<RegistryClaimModel>();
            bool malformed = false;

            foreach (AttributeData attribute in assembly.GetAttributes())
            {
                string attributeName = attribute.AttributeClass?.ToDisplayString() ?? string.Empty;
                if (string.Equals(attributeName, MetadataNames.RegistryProviderAttribute, StringComparison.Ordinal))
                {
                    if (providerAttribute is not null)
                    {
                        malformed = true;
                        break;
                    }

                    providerAttribute = attribute;
                }
                else if (string.Equals(attributeName, MetadataNames.RegistryClaimAttribute, StringComparison.Ordinal))
                {
                    if (Claim(attribute) is not { } claim)
                    {
                        malformed = true;
                        break;
                    }

                    claims.Add(claim);
                }
            }

            if (malformed)
            {
                invalid.Add(assembly.Name);
                continue;
            }

            if (providerAttribute is null)
            {
                continue;
            }

            if (providerAttribute.ConstructorArguments.Length != 1
                || providerAttribute.ConstructorArguments[0].Value is not INamedTypeSymbol providerType)
            {
                invalid.Add(assembly.Name);
                continue;
            }

            providers.Add(new RegistryProviderModel(assembly.Name, SymbolShape.QualifiedName(providerType), new(claims.ToImmutable())));
        }

        providers.Sort(static (left, right) => string.CompareOrdinal(left.AssemblyName, right.AssemblyName));

        return new BootModel(
            true,
            new(providers.ToImmutable()),
            new(invalid.ToImmutable()),
            StringsPresent: compilation.GetTypeByMetadataName(MetadataNames.CapsuleStrings) is not null);
    }

    // The claim GeneratedFile.ClaimAttribute wrote, or null for an attribute of any other shape.
    private static RegistryClaimModel? Claim(AttributeData attribute) =>
        attribute.ConstructorArguments is { Length: 3 } arguments
        && arguments[0].Value is int kind and ((int)RegistryClaimKind.Entity or (int)RegistryClaimKind.SceneDocument)
        && arguments[1].Value is string key
        && arguments[2].Value is INamedTypeSymbol declaringType
            ? new RegistryClaimModel((RegistryClaimKind)kind, key, declaringType.ToDisplayString(), declaringType.ContainingAssembly?.Name ?? string.Empty)
            : null;
}

// Checks the logic assemblies a shell references against each other: each registry is readable, there is
// at least one, and no two claim one key.
internal static class BootResolver
{
    // The drivers and payloads are the ones the shell declares itself.
    internal static BootPlan Resolve(BootModel model, NamedClassPlan drivers, NamedClassPlan payloads)
    {
        if (!model.RuntimePresent)
        {
            return default;
        }

        List<Diagnostic> diagnostics = [];
        foreach (string assemblyName in model.InvalidAssemblies.Items)
        {
            diagnostics.Add(Diagnostic.Create(Diagnostics.InvalidRegistryProvider, Location.None, assemblyName));
        }

        // A shell with no logic assembly to take scenes from is a wiring mistake. Catch it at build
        // time instead of at the first RunScene.
        if (model.Providers.Items.IsEmpty && model.InvalidAssemblies.Items.IsEmpty)
        {
            diagnostics.Add(Diagnostic.Create(Diagnostics.ShellRoleMissingLogic, Location.None));
        }

        RejectDuplicateClaims(diagnostics, model.Providers);
        diagnostics.AddRange(drivers.Diagnostics.Items);
        diagnostics.AddRange(payloads.Diagnostics.Items);

        return new BootPlan(Generates: true, model.Providers, drivers.Registered, payloads.Registered, new([.. diagnostics]), model.StringsPresent);
    }

    // Each logic assembly refused its own duplicates. Two assemblies claiming one key are caught only here.
    private static void RejectDuplicateClaims(List<Diagnostic> diagnostics, EquatableArray<RegistryProviderModel> providers)
    {
        Dictionary<(RegistryClaimKind Kind, string Key), RegistryClaimModel> claimed = [];
        foreach (RegistryProviderModel provider in providers.Items)
        {
            foreach (RegistryClaimModel claim in provider.Claims.Items)
            {
                if (!claimed.TryGetValue((claim.Kind, claim.Key), out RegistryClaimModel previous))
                {
                    claimed.Add((claim.Kind, claim.Key), claim);
                    continue;
                }

                // Every logic assembly claims the engine's tile map for the same class, which is no conflict. Two
                // assemblies may each declare a class of one name, which is.
                if (previous.AssemblyQualified == claim.AssemblyQualified)
                {
                    continue;
                }

                diagnostics.Add(Diagnostic.Create(
                    claim.Kind == RegistryClaimKind.Entity ? Diagnostics.DuplicateTypeKey : Diagnostics.DuplicateSceneDocumentName,
                    Location.None,
                    previous.AssemblyQualified,
                    claim.AssemblyQualified,
                    claim.Key));
            }
        }
    }
}
