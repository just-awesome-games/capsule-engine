using System.Collections.Immutable;
using System.Text;
using Capsule.Assets;
using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

/// <summary>One scene class registered, with the document it claims, if any.</summary>
/// <param name="DocumentName">The document the class composes, or null for a scene with no document.</param>
internal readonly record struct RegisteredScene(string? DocumentName, SceneModel Model);

/// <summary>One shipped document no class claims, composed by the engine's Scene or by a generated subclass of its baseScene.</summary>
internal readonly record struct DocumentOnlyScene(string DocumentName, GeneratedBase? Base);

/// <summary>The internal sealed scene a document's baseScene generates.</summary>
/// <param name="Base">The abstract scene it derives.</param>
internal readonly record struct GeneratedBase(string ClassName, SceneModel Base);

/// <summary>What <c>CapsuleScenes.g.cs</c> holds, resolved from every scene class and every shipped document.</summary>
/// <param name="Generates">Whether the assembly gets the file at all: only a logic assembly does.</param>
/// <param name="Registered">Every sound scene class, one per document, those with no document first.</param>
/// <param name="DocumentOnly">Every document no class claims, sorted by key.</param>
/// <param name="Applied">
/// Every scene class an applier is emitted for, sorted by name: each class generated code can name, the engine's
/// plain Scene among them, plus each class a document composes.
/// </param>
/// <param name="Objects">Every class the applied scenes' members read a JSON object into, at any depth.</param>
/// <param name="Lookups">The asset lookups the composing classes' authored members read through.</param>
/// <param name="Diagnostics">Every fault found resolving the plan.</param>
internal readonly record struct ScenePlan(
    bool Generates,
    EquatableArray<RegisteredScene> Registered,
    EquatableArray<DocumentOnlyScene> DocumentOnly,
    EquatableArray<SceneModel> Applied,
    EquatableArray<KeyedObject> Objects,
    EquatableArray<AssetLookup> Lookups,
    EquatableArray<Diagnostic> Diagnostics);

// Refuses a shipped document that names a baseScene when a class already claims the document. The
// document would then name two bases for one scene. This is not a question of which one wins.
internal static class DocumentClaimCheck
{
    internal static void Run(SourceProductionContext context, (ScenePlan Scenes, EquatableArray<SceneDocumentModel> Shipped) inputs)
    {
        Dictionary<string, SceneDocumentModel> documents = new(StringComparer.Ordinal);
        foreach (SceneDocumentModel document in inputs.Shipped.Items)
        {
            documents[document.Key] = document;
        }

        foreach (RegisteredScene entry in inputs.Scenes.Registered.Items)
        {
            if (entry.DocumentName is { } name
                && documents.TryGetValue(name, out SceneDocumentModel claimed)
                && claimed.BaseScene is { } conflicting)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.DocumentBaseSceneConflictsWithAClaim,
                    entry.Model.At.Location(),
                    name,
                    conflicting,
                    entry.Model.DisplayName));
            }
        }
    }
}

// Keys every scene class, matches each shipped document to the class composing it and its baseScene,
// and reports each refusal.
internal static class SceneResolver
{
    internal static ScenePlan Resolve(SceneInputs inputs)
    {
        if (!inputs.Shared.IsLogicAssembly)
        {
            return default;
        }

        List<Diagnostic> diagnostics = [];

        // A baseScene can name any Scene-deriving class. KeyedBaseScenes below keys every model.
        // Registration is narrower: only a class the describer found eligible at all.
        ImmutableArray<SceneModel> registrable = [.. inputs.Models.Items.Where(static model => model.Registrable)];

        List<(string? DocumentName, SceneModel Model)> sound = [];
        RegistryPass.ValidateAndOrder(
            diagnostics,
            registrable,
            static model => model.QualifiedName,
            static model => model.DisplayName,
            static model => model.At,
            static model => Reported(model.Fault),
            model => Claim(diagnostics, sound, model, inputs.Shared.RootNamespace));

        // Scenes with no document sort first and never collide.
        List<(string? DocumentName, SceneModel Model)> registered = RegistryPass.RejectDuplicateKeys(
            diagnostics,
            sound,
            static (left, right) =>
            {
                int byDocument = string.CompareOrdinal(left.DocumentName ?? string.Empty, right.DocumentName ?? string.Empty);

                return byDocument != 0 ? byDocument : string.CompareOrdinal(left.Model.QualifiedName, right.Model.QualifiedName);
            },
            static entry => entry.DocumentName,
            static entry => entry.Model.DisplayName,
            static entry => entry.Model.At,
            Diagnostics.DuplicateSceneDocumentName);

        HashSet<string> claimed = new(registered.Select(static entry => entry.DocumentName).OfType<string>(), StringComparer.Ordinal);
        Dictionary<string, SceneModel> baseScenes = KeyedBaseScenes(diagnostics, inputs.Models.Items, inputs.Shared.RootNamespace);

        List<(string DocumentName, GeneratedBase? Base)> unclaimed = [];
        foreach (SceneDocumentModel document in inputs.Shared.Documents.Items)
        {
            if (!claimed.Contains(document.Key))
            {
                unclaimed.Add((document.Key, ResolveBase(diagnostics, document, baseScenes)));
            }
        }

        unclaimed.Sort(static (left, right) => string.CompareOrdinal(left.DocumentName, right.DocumentName));

        // A class no document names gets an applier too. A test composing it by class sets its members. The
        // engine's plain Scene gets one for every class that adds no member to it.
        IEnumerable<SceneModel> applied = inputs.Models.Items.Where(static model => model.Applied)
            .Concat(inputs.EngineScene is { } engine ? [engine] : [])
            .GroupBy(static model => model.QualifiedName, StringComparer.Ordinal)
            .Select(static models => models.First())
            .OrderBy(static model => model.QualifiedName, StringComparer.Ordinal);

        SceneModel[] appliedModels = [.. applied];
        EquatableArray<KeyedObject> objects = ObjectRenderer.Keyed(
            appliedModels.SelectMany(static model => model.Objects.Items),
            inputs.Shared.RootNamespace,
            diagnostics);
        ObjectRenderer.RefuseSceneReadsInShared(appliedModels.SelectMany(static model => model.Authored), objects, diagnostics);
        EquatableArray<AssetLookup> lookups = EntityResolver.Lookups(
            appliedModels.SelectMany(static model => model.Authored).Concat(ObjectRenderer.Authored(objects)),
            inputs.Shared);

        return new ScenePlan(
            Generates: true,
            new([.. registered.Select(static entry => new RegisteredScene(entry.DocumentName, entry.Model))]),
            new([.. unclaimed.Select(static entry => new DocumentOnlyScene(entry.DocumentName, entry.Base))]),
            new([.. appliedModels]),
            objects,
            lookups,
            new([.. diagnostics]));
    }

    private static DiagnosticDescriptor? Reported(SceneFault fault) => fault switch
    {
        SceneFault.TypeKeyRequiresContentConstructor => Diagnostics.TypeKeyRequiresContentConstructor,
        SceneFault.InaccessibleType => Diagnostics.InaccessibleRegisteredType,
        SceneFault.AmbiguousConstructors => Diagnostics.AmbiguousSceneConstructors,
        _ => null,
    };

    // The document a sound class composes. The key comes from where the type is declared. It is not
    // settled until the assembly's root namespace is known.
    private static void Claim(
        List<Diagnostic> diagnostics,
        List<(string? DocumentName, SceneModel Model)> sound,
        SceneModel model,
        string rootNamespace)
    {
        if (!model.Documented)
        {
            sound.Add((null, model));

            return;
        }

        // An explicit claim is normalized like the document's path. Any spelling of the claim
        // meets the document at the key it ships under.
        string? documentName = model.Declared is { } declared
            ? Normalized(diagnostics, model, declared)
            : TypeNaming.DocumentKeyFor(model.ContainingNamespace, model.TypeName, rootNamespace);

        if (documentName is null)
        {
            return;
        }

        if (AssetPaths.IsKey(documentName))
        {
            sound.Add((documentName, model));

            return;
        }

        diagnostics.Add(Diagnostic.Create(
            Diagnostics.UnsafeSceneDocumentName, model.At.Location(), model.DisplayName, documentName));
    }

    private static string? Normalized(List<Diagnostic> diagnostics, SceneModel model, string declared)
    {
        if (string.IsNullOrWhiteSpace(declared))
        {
            diagnostics.Add(Diagnostic.Create(Diagnostics.BlankTypeKey, model.At.Location(), model.DisplayName));

            return null;
        }

        if (AssetPaths.NormalizeKey(declared, out string? rejected) is { } key)
        {
            return key;
        }

        diagnostics.Add(Diagnostic.Create(
            Diagnostics.UnnameableSceneDocumentSegment, model.At.Location(), model.DisplayName, rejected));

        return null;
    }

    // Every scene the assembly declares, by its baseScene key. Eligible classes claim keys first under the type key
    // rule and its refusals. An ineligible class then fills a free key so a baseScene naming it gets CAP028, not CAP030.
    private static Dictionary<string, SceneModel> KeyedBaseScenes(
        List<Diagnostic> diagnostics, ImmutableArray<SceneModel> models, string rootNamespace)
    {
        Dictionary<string, SceneModel> keyed = RegistryPass.Keyed(
            diagnostics, models.Where(static model => model.BaseFault == SceneFault.None), rootNamespace);

        List<SceneModel> ineligible = [.. models.Where(static model => model.BaseFault != SceneFault.None)];
        ineligible.Sort(static (left, right) =>
            DeclaredAt.Order(left.QualifiedName, left.At, right.QualifiedName, right.At));
        foreach (SceneModel model in ineligible)
        {
            if (RegistryPass.KeyOf(model, rootNamespace) is { } key && !keyed.ContainsKey(key))
            {
                keyed.Add(key, model);
            }
        }

        return keyed;
    }

    private static GeneratedBase? ResolveBase(
        List<Diagnostic> diagnostics, SceneDocumentModel document, Dictionary<string, SceneModel> baseScenes)
    {
        if (document.BaseScene is not { } key)
        {
            return null;
        }

        if (!baseScenes.TryGetValue(key, out SceneModel model))
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.UnclaimedSceneKey, Location.None, document.Key, "baseScene", key));

            return null;
        }

        if (model.BaseFault != SceneFault.None)
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.InvalidBaseScene, model.At.Location(), model.DisplayName, key));

            return null;
        }

        return new GeneratedBase(GeneratedSceneClassName(document.Key), model);
    }

    // The internal sealed scene a document's baseScene generates, named from the document's own key.
    // Each segment's identifier follows a '_', which no identifier contains. Two keys then share a
    // name only when they share every segment's identifier, and the build refuses that pair when it
    // declares the keys on CapsuleAssets.Scenes.
    private static string GeneratedSceneClassName(string documentKey)
    {
        StringBuilder name = new("CapsuleGeneratedScene");
        foreach (string part in documentKey.Split('/'))
        {
            name.Append('_').Append(AssetPaths.ToIdentifier(part));
        }

        return name.ToString();
    }
}
