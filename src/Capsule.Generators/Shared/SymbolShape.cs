using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Capsule.Generators;

// The questions every describer asks of a declared type.
internal static class SymbolShape
{
    internal static string QualifiedName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    /// <summary>The name <c>typeof</c> takes for the type, unbound where it is generic: <c>global::Game.Box&lt;&gt;</c>.</summary>
    internal static string TypeOfName(INamedTypeSymbol type)
    {
        string prefix = type.ContainingType is { } containing
            ? TypeOfName(containing) + "."
            : type.ContainingNamespace is { IsGlobalNamespace: false } space
                ? space.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "."
                : "global::";

        return prefix + CodeText.Identifier(type.Name) + (type.Arity > 0 ? "<" + new string(',', type.Arity - 1) + ">" : string.Empty);
    }

    /// <summary>The type's namespace as written, or empty for the global namespace.</summary>
    internal static string NamespaceOf(INamedTypeSymbol type) =>
        type.ContainingNamespace is { IsGlobalNamespace: false } containing ? containing.ToDisplayString() : string.Empty;

    internal static bool IsConcreteClass(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Class && !type.IsAbstract && !type.IsStatic && !type.IsGenericType;

    internal static bool DerivesFrom(INamedTypeSymbol type, Compilation compilation, string baseTypeName) =>
        compilation.GetTypeByMetadataName(baseTypeName) is { } baseType && Inherits(type, baseType);

    internal static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol baseType) => Depth(type, baseType) > 0;

    /// <summary>Every class the type derives from, its base first.</summary>
    internal static IEnumerable<INamedTypeSymbol> Ancestors(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    /// <summary>How many classes down from <paramref name="ancestor"/> the type is, or 0 when it does not derive from it.</summary>
    internal static int Depth(INamedTypeSymbol type, INamedTypeSymbol ancestor)
    {
        int depth = 0;
        foreach (INamedTypeSymbol current in Ancestors(type))
        {
            depth++;
            if (SymbolEqualityComparer.Default.Equals(current, ancestor))
            {
                return depth;
            }
        }

        return 0;
    }

    internal static bool Implements(INamedTypeSymbol type, Compilation compilation, string interfaceName) =>
        compilation.GetTypeByMetadataName(interfaceName) is { } contract
        && type.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default);

    /// <summary>The constructors a derived type in this assembly can call with the named type alone.</summary>
    internal static List<IMethodSymbol> ConstructorsTaking(INamedTypeSymbol type, Compilation compilation, string parameterTypeName) =>
        Binding(Taking(type, compilation, parameterTypeName));

    /// <summary>
    /// The constructors generated code can call with the named type alone, none when no public one is among them. An
    /// internal one counts beside a public one, since generated code sees both and could not choose.
    /// </summary>
    internal static List<IMethodSymbol> RegistrableConstructors(INamedTypeSymbol type, Compilation compilation, string parameterTypeName)
    {
        List<IMethodSymbol> binding = Binding(Taking(type, compilation, parameterTypeName).FindAll(static constructor =>
            constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal));

        return binding.Exists(static constructor => constructor.DeclaredAccessibility == Accessibility.Public) ? binding : [];
    }

    // One taking nothing else hides the rest, as C# resolves the call.
    private static List<IMethodSymbol> Binding(List<IMethodSymbol> callable)
    {
        List<IMethodSymbol> alone = callable.FindAll(static constructor => constructor.Parameters.Length == 1);

        return alone.Count > 0 ? alone : callable;
    }

    // Non-private constructors whose every parameter past the first is optional. The generated call site passes an lvalue,
    // which binds to any of these ref kinds.
    private static List<IMethodSymbol> Taking(INamedTypeSymbol type, Compilation compilation, string parameterTypeName)
    {
        INamedTypeSymbol? parameterType = compilation.GetTypeByMetadataName(parameterTypeName);

        return type.InstanceConstructors
            .Where(constructor => constructor.DeclaredAccessibility != Accessibility.Private
                && constructor.Parameters.Length > 0
                && constructor.Parameters.Skip(1).All(static parameter => parameter.IsOptional)
                && constructor.Parameters[0].RefKind is RefKind.None or RefKind.In or RefKind.RefReadOnlyParameter
                && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, parameterType))
            .ToList();
    }

    /// <summary>The constructor's parameters as generated code declares them again, defaults included.</summary>
    internal static string Parameters(IMethodSymbol constructor) => string.Join(", ", constructor.Parameters.Select(static parameter =>
        Modifier(parameter.RefKind)
        + QualifiedName(parameter.Type)
        + " " + CodeText.Identifier(parameter.Name)
        + (parameter.IsOptional ? " = " + Default(parameter) : string.Empty)));

    private static string Modifier(RefKind kind) => kind switch
    {
        RefKind.In => "in ",
        RefKind.RefReadOnlyParameter => "ref readonly ",
        _ => string.Empty,
    };

    // A constant is cast to its type, since its literal alone does not say a float or an enum. One of a nullable type is
    // cast to the type beneath, as only that is a constant.
    private static string Default(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is not { } value)
        {
            return "default!";
        }

        ITypeSymbol type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : parameter.Type;

        return $"({QualifiedName(type)})({SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false)})";
    }

    internal static bool HasPublicParameterlessConstructor(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0 && constructor.DeclaredAccessibility == Accessibility.Public);

    internal static bool IsAccessibleFromGeneratedCode(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal
                || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The key a class's <c>[TypeKey]</c> names, empty for a null argument, or null when the class carries none.</summary>
    internal static string? DeclaredTypeKey(INamedTypeSymbol type, Compilation compilation) =>
        Attribute(type, compilation, MetadataNames.TypeKeyAttribute) is { ConstructorArguments.Length: 1 } annotation
            ? annotation.ConstructorArguments[0].Value as string ?? string.Empty
            : null;

    internal static AttributeData? Attribute(INamedTypeSymbol type, Compilation compilation, string attributeTypeName) =>
        compilation.GetTypeByMetadataName(attributeTypeName) is { } marker
            ? type.GetAttributes().FirstOrDefault(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker))
            : null;
}
