using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Generators;

// Reads what the engine needs to know of each entity and component class before it builds one, by symbol. Every
// project runs it, whatever its role, since the engine's own classes need their traits too.
internal static class ClassTraitsDescriber
{
    // The bits Capsule.Scenes.ClassTraits reads, those of its StepWalks.
    internal const int Step = 1;
    internal const int LateStep = 2;

    // Syntax only. A class that derives anything names it in the base list of one of its parts. Entity derives nothing
    // and is built as a plain marker.
    internal static bool MayHaveTraits(SyntaxNode node) =>
        node is ClassDeclarationSyntax { BaseList: not null } or ClassDeclarationSyntax { Identifier.ValueText: "Entity" };

    internal static ClassTraitsModel? Describe(GeneratorSyntaxContext context, CancellationToken cancellation)
    {
        Compilation compilation = context.SemanticModel.Compilation;
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, cancellation) is not INamedTypeSymbol type
            || type.IsAbstract
            || type.IsStatic
            || Root(type, compilation) is not { } root
            || Named(type) is not { } named)
        {
            return null;
        }

        int traits = (Overrides(type, root, "OnStep") ? Step : 0) | (Overrides(type, root, "OnLateStep") ? LateStep : 0);

        return new ClassTraitsModel(SymbolShape.QualifiedName(type.OriginalDefinition), named, traits);
    }

    // Entity or Component, whichever the class is or derives.
    private static INamedTypeSymbol? Root(INamedTypeSymbol type, Compilation compilation)
    {
        foreach (string name in new[] { MetadataNames.Entity, MetadataNames.Component })
        {
            if (compilation.GetTypeByMetadataName(name) is { } root
                && (SymbolEqualityComparer.Default.Equals(type, root) || SymbolShape.Inherits(type, root)))
            {
                return root;
            }
        }

        return null;
    }

    // Whether a class between this one and the root overrides the root's hook. An overload, or a method hiding the
    // hook with new, leaves the root's hook in place.
    private static bool Overrides(INamedTypeSymbol type, INamedTypeSymbol root, string hook)
    {
        for (INamedTypeSymbol? current = type; current is not null && !SymbolEqualityComparer.Default.Equals(current, root); current = current.BaseType)
        {
            foreach (ISymbol member in current.GetMembers(hook))
            {
                if (member is IMethodSymbol { IsOverride: true } method && OverridesRoot(method, root))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool OverridesRoot(IMethodSymbol method, INamedTypeSymbol root)
    {
        IMethodSymbol current = method;
        while (current.OverriddenMethod is { } overridden)
        {
            current = overridden;
        }

        return SymbolEqualityComparer.Default.Equals(current.ContainingType, root);
    }

    // The expression the registration names the class by: typeof where generated code can reach it, and otherwise a
    // nested lookup from the nearest class it can, which NativeAOT resolves from the literal. Type.GetType would cost a
    // shipped game its type-name parser. A class inside a file-local one has no such path and goes unrecorded.
    private static string? Named(INamedTypeSymbol type) =>
        SymbolShape.IsAccessibleFromGeneratedCode(type) ? $"typeof({SymbolShape.TypeOfName(type)})"
        : type.ContainingType is { } containing && Named(containing) is { } outer
            ? $"{outer}.GetNestedType(\"{type.MetadataName}\", {NestedFlags})!"
            : null;

    private const string NestedFlags =
        "global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic";
}
