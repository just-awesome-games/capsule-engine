using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Generators;

/// <summary>One class a <see cref="NamedRegistry"/> considered, and the name its command-line option reaches it by.</summary>
/// <param name="TypeName">The simple class name, which is the key the option takes.</param>
/// <param name="At">Where a fault about this model is reported.</param>
internal readonly record struct NamedClassModel(
    string QualifiedName,
    string DisplayName,
    string TypeName,
    bool Accessible,
    DeclaredAt At);

/// <summary>Every class one <see cref="NamedRegistry"/> registers, whether the assembly's own registry or the shell's entry point holds them.</summary>
/// <param name="Registered">Every sound class by qualified name, each accessible to generated code and claiming a name no other class claims.</param>
/// <param name="Diagnostics">Every fault found resolving the plan, reported by whichever file holds the classes.</param>
internal readonly record struct NamedClassPlan(
    EquatableArray<NamedClassModel> Registered,
    EquatableArray<Diagnostic> Diagnostics);

// Reads one declared class as a named registry sees it.
internal static class NamedClassDescriber
{
    // The generated registry constructs the class a command line names with no arguments. A class that takes
    // arguments is left unregistered.
    internal static NamedClassModel? Describe(INamedTypeSymbol type, TypeDeclarationSyntax declaration, Compilation compilation, NamedRegistry registry)
    {
        if (!SymbolShape.IsConcreteClass(type)
            || !SymbolShape.HasPublicParameterlessConstructor(type)
            || !SymbolShape.Implements(type, compilation, registry.Interface))
        {
            return null;
        }

        return new NamedClassModel(
            SymbolShape.QualifiedName(type),
            type.ToDisplayString(),
            type.Name,
            SymbolShape.IsAccessibleFromGeneratedCode(type),
            DeclaredAt.From(declaration.Identifier.GetLocation()));
    }
}

// Refuses an inaccessible class and a second class claiming a taken name.
internal static class NamedClassResolver
{
    // The first class by qualified name keeps a taken name.
    internal static NamedClassPlan Resolve(EquatableArray<NamedClassModel> models, NamedRegistry registry)
    {
        List<Diagnostic> diagnostics = [];
        List<NamedClassModel> sound = [];
        Dictionary<string, NamedClassModel> claimed = new(StringComparer.Ordinal);

        RegistryPass.ValidateAndOrder(
            diagnostics,
            models.Items,
            static model => model.QualifiedName,
            static model => model.DisplayName,
            static model => model.At,
            static model => model.Accessible ? null : Diagnostics.InaccessibleRegisteredType,
            model =>
            {
                if (claimed.TryGetValue(model.TypeName, out NamedClassModel previous))
                {
                    diagnostics.Add(Diagnostic.Create(
                        registry.Duplicate,
                        model.At.Location(),
                        previous.DisplayName,
                        model.DisplayName,
                        model.TypeName));

                    return;
                }

                claimed.Add(model.TypeName, model);
                sound.Add(model);
            });

        return new NamedClassPlan(new([.. sound]), new([.. diagnostics]));
    }
}

/// <summary>
/// A registry of classes a command line names by their simple class name, which generated code constructs with no
/// arguments: the input drivers <c>--driver</c> takes and the scene payloads <c>--payload</c> takes. One pipeline
/// describes, resolves and writes each.
/// </summary>
/// <param name="Interface">The metadata name of the engine interface a registered class implements.</param>
/// <param name="ClassName">The class a logic assembly's registry is generated as, which also names its file.</param>
/// <param name="Noun">What the generated summary calls one registered class.</param>
/// <param name="Duplicate">The diagnostic a second class claiming a taken name raises.</param>
/// <param name="Plan">The tracking name of the registry's plan step.</param>
internal sealed record NamedRegistry(
    string Interface,
    string ClassName,
    string Noun,
    DiagnosticDescriptor Duplicate,
    string Plan)
{
    // A driver that takes arguments is left unregistered and reaches a run through WithInputDriver.
    internal static NamedRegistry InputDrivers { get; } = new(
        MetadataNames.InputDriver,
        "CapsuleInputDrivers",
        "input driver",
        Diagnostics.DuplicateInputDriverName,
        "InputDriverPlan");

    // A payload that takes arguments is left unregistered, which keeps a base payload out while its presets register.
    internal static NamedRegistry ScenePayloads { get; } = new(
        MetadataNames.ScenePayload,
        "CapsuleScenePayloads",
        "scene payload",
        Diagnostics.DuplicateScenePayloadName,
        "ScenePayloadPlan");

    /// <summary>The fully qualified registration type each entry constructs.</summary>
    internal string Registration => $"global::Capsule.Scenes.FactoryRegistration<global::{Interface}>";

    /// <summary>The fully qualified registry type the shell's entry point builds.</summary>
    internal string Registry => $"global::Capsule.Scenes.FactoryRegistry<global::{Interface}>";
}

// Writes a named registry's file, the registry a logic assembly hands the shell its classes through. A class the shell
// declares itself goes straight into CapsuleBoot. Drivers/CapsuleInputDrivers.sample.g.cs and
// Payloads/CapsuleScenePayloads.sample.g.cs show the two files.
internal static class NamedClassRenderer
{
    internal static void Emit(SourceProductionContext context, (NamedClassPlan Plan, bool IsLogicAssembly) inputs, NamedRegistry registry)
    {
        if (!inputs.IsLogicAssembly)
        {
            return;
        }

        GeneratedFile.Report(context, inputs.Plan.Diagnostics);

        GeneratedFile.Add(context, registry.ClassName + ".g.cs", Render(inputs.Plan, registry));
    }

    internal static string Render(NamedClassPlan plan, NamedRegistry registry) => GeneratedFile.Write([], $$"""
            /// <summary>Every {{registry.Noun}} this assembly declares.</summary>
            /// <remarks>Generated code. Do not edit.</remarks>
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal static class {{registry.ClassName}}
            {
        {{GeneratedFile.Registrations(registry.Registration, plan.Registered.Items.Select(model => Registration(model, registry)))}}
            }
        """);

    // One registration's construction, written the same way in a logic assembly's registry and in the
    // shell's entry point.
    internal static string Registration(NamedClassModel model, NamedRegistry registry) =>
        $"new {registry.Registration}({CodeText.Literal(model.TypeName)}, static () => new {model.QualifiedName}())";
}
