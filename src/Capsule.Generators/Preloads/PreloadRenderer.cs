using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

/// <summary>The <c>CapsuleAssets</c> members one declaration of a scene, entity or component class reads in its own code.</summary>
/// <remarks>Each part of a partial class is a model of its own, and the resolver joins them.</remarks>
/// <param name="TypeOfName">The class as <c>typeof</c> names it, unbound where it is generic.</param>
/// <param name="Reads">Each member read, fully qualified, once each in source order.</param>
internal readonly record struct PreloadModel(string TypeOfName, EquatableArray<string> Reads);

/// <summary>Every class whose own code reads a preloaded <c>CapsuleAssets</c> member, with its parts joined.</summary>
/// <param name="Classes">One model per class by <c>typeof</c> name, its reads sorted and each once.</param>
internal readonly record struct PreloadPlan(EquatableArray<PreloadModel> Classes);

// Joins the parts of each partial class.
internal static class PreloadResolver
{
    internal static PreloadPlan Resolve(EquatableArray<PreloadModel> models) =>
        new(new([.. models.Items
            .GroupBy(static model => model.TypeOfName, StringComparer.Ordinal)
            .OrderBy(static parts => parts.Key, StringComparer.Ordinal)
            .Select(static parts => new PreloadModel(
                parts.Key,
                new([.. parts.SelectMany(static part => part.Reads.Items)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static read => read, StringComparer.Ordinal)])))]));
}

// Writes CapsulePreloads.g.cs. Its module initializer records each class's reads with the engine before any of the
// assembly's code runs. Every collection of the class's objects sees them, a scene built with new included.
// Preloads/CapsulePreloads.sample.g.cs shows the file.
internal static class PreloadRenderer
{
    private const string FileName = "CapsulePreloads.g.cs";

    internal static void Emit(SourceProductionContext context, (PreloadPlan Plan, bool IsLogicAssembly) inputs)
    {
        if (inputs.IsLogicAssembly && !inputs.Plan.Classes.Items.IsEmpty)
        {
            GeneratedFile.Add(context, FileName, Render(inputs.Plan));
        }
    }

    internal static string Render(PreloadPlan plan) => GeneratedFile.Write([], $$"""
            /// <summary>The assets each scene, entity and component class in this assembly reads in its own code.</summary>
            /// <remarks>Generated code. Do not edit.</remarks>
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal static class CapsulePreloads
            {
                [global::System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Register()
                {
        {{string.Concat(plan.Classes.Items.Select(Entry))}}        }
            }
        """);

    private static string Entry(PreloadModel model) =>
        $"            global::Capsule.Assets.AssetCollection.RegisterClassAssets(typeof({model.TypeOfName}), static assets =>\n"
        + "            {\n"
        + string.Concat(model.Reads.Items.Select(static read => $"                assets.Add({read});\n"))
        + "            });\n";
}
