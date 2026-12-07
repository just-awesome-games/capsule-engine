using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Generators;

/// <summary>One entity or component class and the traits the engine reads from it.</summary>
/// <remarks>Each part of a partial class with a base list makes the same model, and the renderer writes it once.</remarks>
/// <param name="Name">The class's fully qualified name, which orders the file.</param>
/// <param name="Registration">The expression naming the class to the engine, unbound where it is generic.</param>
/// <param name="Traits">The trait bits, as <c>ClassTraitsDescriber</c> defines them.</param>
internal readonly record struct ClassTraitsModel(string Name, string Registration, int Traits);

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

    internal static ClassTraitsModel? Describe(INamedTypeSymbol type, Compilation compilation)
    {
        if (type.IsAbstract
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

// Writes CapsuleClassTraits.g.cs. Its module initializer records each class's traits with the engine as the assembly
// initializes. A class built before then, by another module initializer, takes the fallback. The class is named for
// its assembly: the engine's assemblies share their internals with the tests, and two classes of one name would collide
// there. Its comments are plain, which keeps it out of an engine assembly's shipped documentation.
// ClassTraits/CapsuleClassTraits.sample.g.cs shows the file.
internal static class ClassTraitsRenderer
{
    internal const string FileName = "CapsuleClassTraits.g.cs";

    internal static void Emit(SourceProductionContext context, (EquatableArray<ClassTraitsModel> Classes, string AssemblyName) inputs)
    {
        if (!inputs.Classes.Items.IsEmpty)
        {
            GeneratedFile.Add(context, FileName, Render(inputs.Classes, inputs.AssemblyName));
        }
    }

    internal static string Render(EquatableArray<ClassTraitsModel> classes, string assemblyName) => GeneratedFile.Write([], $$"""
            // What the engine reads from each entity and component class in this assembly before building one.
            // Generated code. Do not edit.
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal static class {{TypeNaming.ClassTraitsName(assemblyName)}}
            {
                [global::System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Register()
                {
        {{string.Concat(classes.Items.Distinct().OrderBy(static model => model.Name, StringComparer.Ordinal).Select(Entry))}}        }
            }
        """);

    private static string Entry(ClassTraitsModel model) =>
        $"            global::Capsule.Scenes.ClassTraits.Register({model.Registration}, {model.Traits}); // {Spelled(model.Traits)}\n";

    private static string Spelled(int traits) =>
        traits == 0 ? "none"
        : string.Join(", ", new[] { (Bit: ClassTraitsDescriber.Step, Hook: "OnStep"), (Bit: ClassTraitsDescriber.LateStep, Hook: "OnLateStep") }
            .Where(trait => (traits & trait.Bit) != 0)
            .Select(static trait => trait.Hook));
}
