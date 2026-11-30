using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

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
