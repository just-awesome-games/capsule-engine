using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

/// <summary>One entity class registered under the key it claims.</summary>
internal readonly record struct RegisteredEntity(string Key, EntityModel Model);

/// <summary>The lookup one asset type an authored member takes resolves its keys through.</summary>
/// <param name="TableShipped">Whether the compilation sees the form's <see cref="AssetForm.Table"/>.</param>
internal readonly record struct AssetLookup(AssetForm Form, bool TableShipped);

/// <summary>One object class with the subclasses a type key constructs, each by the key it claims.</summary>
internal readonly record struct KeyedObject(ObjectModel Model, EquatableArray<(string Key, string Type)> Types);

/// <summary>What <c>CapsuleEntities.g.cs</c> holds, resolved from every entity class and every faulted claim.</summary>
/// <param name="Generates">Whether the assembly gets the file at all: only a logic assembly does.</param>
/// <param name="Registered">Every sound class by key, one per key, a class only code can place included.</param>
/// <param name="ClaimedKeys">Every key any entity class claims, faulted or not, sorted.</param>
/// <param name="Objects">Every class the registered classes' members read a JSON object into, at any depth.</param>
/// <param name="Lookups">The asset lookups the registered classes' authored members read through.</param>
/// <param name="Diagnostics">Every fault found resolving the plan.</param>
internal readonly record struct EntityPlan(
    bool Generates,
    EquatableArray<RegisteredEntity> Registered,
    EquatableArray<string> ClaimedKeys,
    EquatableArray<KeyedObject> Objects,
    EquatableArray<AssetLookup> Lookups,
    EquatableArray<Diagnostic> Diagnostics)
{
    /// <summary>Every class a scene document places, which the file registers and claims.</summary>
    internal IEnumerable<RegisteredEntity> Registrations => Registered.Items.Where(static entry => !entry.Model.CodeOnly);
}

// Keys every entity class, refuses faulted and colliding claims, and reports each refusal.
internal static class EntityResolver
{
    internal static EntityPlan Resolve(EntityInputs inputs)
    {
        if (!inputs.Shared.IsLogicAssembly)
        {
            return default;
        }

        ImmutableArray<EntityModel> models = inputs.EngineTileMap is { } engine ? inputs.Models.Items.Add(engine) : inputs.Models.Items;

        // Every class's key, faulted ones included, which a document still names as claimed.
        Dictionary<string, string?> keys = new(StringComparer.Ordinal);
        foreach (EntityModel model in models)
        {
            if (!keys.ContainsKey(model.QualifiedName))
            {
                keys.Add(model.QualifiedName, RegistryPass.KeyOf(model, inputs.Shared.RootNamespace));
            }
        }

        List<Diagnostic> diagnostics = [];
        List<RegisteredEntity> sound = [];
        RegistryPass.ValidateAndOrder(
            diagnostics,
            models,
            static model => model.QualifiedName,
            static model => model.DisplayName,
            static model => model.At,
            static model => Reported(model.Fault),
            model =>
            {
                if (RegistryPass.Claimed(diagnostics, model, keys[model.QualifiedName]) is { } key)
                {
                    sound.Add(new RegisteredEntity(key, model));
                }
            });

        List<RegisteredEntity> registered = RegistryPass.RejectDuplicateKeys(
            diagnostics,
            sound,
            static (left, right) =>
            {
                int byType = string.CompareOrdinal(left.Key, right.Key);

                return byType != 0 ? byType : string.CompareOrdinal(left.Model.QualifiedName, right.Model.QualifiedName);
            },
            static entry => entry.Key,
            static entry => entry.Model.DisplayName,
            static entry => entry.Model.At,
            Diagnostics.DuplicateTypeKey);

        ImmutableArray<string> claimed = [.. keys.Values
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static key => key, StringComparer.Ordinal)];

        List<EntityModel> placed = [.. registered.Where(static entry => !entry.Model.CodeOnly).Select(static entry => entry.Model)];
        EquatableArray<KeyedObject> objects = ObjectRenderer.Keyed(placed.SelectMany(static model => model.Objects.Items), inputs.Shared.RootNamespace, diagnostics);
        ObjectRenderer.RefuseSceneReadsInShared(placed.SelectMany(static model => model.Authored), objects, diagnostics);
        IEnumerable<PropertyModel> authored = placed.SelectMany(static model => model.Authored).Concat(ObjectRenderer.Authored(objects));

        return new EntityPlan(
            Generates: true,
            new([.. registered]),
            new(claimed),
            objects,
            Lookups(authored, inputs.Shared),
            new([.. diagnostics]));
    }

    private static DiagnosticDescriptor? Reported(EntityFault fault) => fault switch
    {
        EntityFault.NotAConcreteEntity => Diagnostics.NotAConcreteEntity,
        EntityFault.MissingSpawnConstructor => Diagnostics.MissingSpawnConstructor,
        EntityFault.BlankTypeKey => Diagnostics.BlankTypeKey,
        EntityFault.InaccessibleType => Diagnostics.InaccessibleRegisteredType,
        EntityFault.AmbiguousSpawnConstructors => Diagnostics.AmbiguousEntityConstructors,
        EntityFault.SpawnNotPassedToBase => Diagnostics.SpawnNotPassedToBase,
        _ => null,
    };

    // One lookup per asset type an authored member takes, in PropertyForms.Assets order.
    internal static EquatableArray<AssetLookup> Lookups(IEnumerable<PropertyModel> authored, RegistryInputs shared) =>
        new([.. PropertyForms.Assets
            .Where(form => authored.Any(property => property.Kind == PropertyKind.Asset && property.Type == form.Type))
            .Select(form => new AssetLookup(form, TableShipped: shared.ShippedTables.Items.Contains(form.Table)))]);
}
