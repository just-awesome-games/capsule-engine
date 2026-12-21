using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

// Writes CapsuleEntities.g.cs from a resolved plan. Entities/CapsuleEntities.sample.g.cs shows the file.
internal static class EntityRenderer
{
    private const string FileName = "CapsuleEntities.g.cs";

    private const string TileMapType = "global::" + MetadataNames.TileMap;

    // An applier's statements sit inside its method body.
    private const string StatementIndent = "            ";

    internal static void Emit(SourceProductionContext context, EntityPlan plan)
    {
        GeneratedFile.Report(context, plan.Diagnostics);

        if (plan.Generates)
        {
            GeneratedFile.Add(context, FileName, Render(plan));
        }
    }

    internal static string Render(EntityPlan plan)
    {
        List<RegisteredEntity> registrations = [.. plan.Registrations];
        List<string> claims = [.. registrations.Select(static entry =>
            GeneratedFile.ClaimAttribute(RegistryClaimKind.Entity, entry.Key, entry.Model.QualifiedName))];
        claims.AddRange(registrations
            .Where(static entry => entry.Model.AssignableTo.Items.Contains(TileMapType, StringComparer.Ordinal))
            .Select(static entry => GeneratedFile.TileMapAttribute(entry.Key)));
        Dictionary<string, EntityModel> applied = registrations
            .Where(static entry => entry.Model.Authored.Any())
            .ToDictionary(static entry => entry.Model.QualifiedName, static entry => entry.Model, StringComparer.Ordinal);
        Dictionary<string, (string? Ancestor, List<PropertyModel> Own)> chains = new(StringComparer.Ordinal);
        foreach (EntityModel model in applied.Values)
        {
            (string? ancestor, IEnumerable<PropertyModel> own) = PropertyReadRenderer.Inherited(
                [.. model.Authored],
                model.AssignableTo.Items
                    .Where(name => name != model.QualifiedName && applied.ContainsKey(name))
                    .Select(name => (name, (IReadOnlyList<PropertyModel>)[.. applied[name].Authored])));
            chains.Add(model.QualifiedName, (ancestor, [.. own]));
        }

        string ResolveApplier(string qualifiedName)
        {
            while (chains[qualifiedName] is ({ } ancestor, { Count: 0 }))
            {
                qualifiedName = ancestor;
            }

            return ApplierName(qualifiedName);
        }

        Dictionary<string, string> applierNames = applied.Keys.ToDictionary(static name => name, ResolveApplier, StringComparer.Ordinal);
        List<(EntityModel Model, string? Ancestor, List<PropertyModel> Own)> appliers = [];
        foreach (RegisteredEntity entry in registrations)
        {
            string name = entry.Model.QualifiedName;
            if (chains.TryGetValue(name, out (string? Ancestor, List<PropertyModel> Own) chain) && (chain.Ancestor is null || chain.Own.Count > 0))
            {
                appliers.Add((entry.Model, chain.Ancestor is null ? null : applierNames[chain.Ancestor], chain.Own));
            }
        }

        List<PropertyModel> authored = [.. registrations.SelectMany(static entry => entry.Model.Authored)];
        string members = string.Concat(registrations
                .Where(static entry => entry.Model.Required)
                .Select(static entry => EntityAccessorRenderer.Constructor(
                    entry.Model.QualifiedName, entry.Model.SpawnModifier + "global::Capsule.Scenes.EntitySpawn spawn")))
            + string.Concat(appliers.Select(static applier => Applier(applier.Model, applier.Ancestor, applier.Own)))
            + ObjectRenderer.Methods(plan.Objects, authored)
            + EntityAccessorRenderer.Accessors(authored.Concat(ObjectRenderer.Authored(plan.Objects)))
            + string.Concat(plan.Lookups.Items.Select(Lookup));

        return GeneratedFile.Write(claims, $$"""
                /// <summary>Every spawnable entity this assembly declares, as one registry.</summary>
                /// <remarks>Generated code. Do not edit.</remarks>
                {{GeneratedFile.ExcludeFromCodeCoverage}}
                public static class CapsuleEntities
                {
            {{GeneratedFile.Registrations("global::Capsule.Scenes.EntityRegistration", registrations.Select(entry => Registration(entry, applierNames)))}}

                    /// <summary>The registry a scene resolves its type keys through.</summary>
                    public static global::Capsule.Scenes.EntityRegistry Registry { get; } =
                        new global::Capsule.Scenes.EntityRegistry(Registrations);
            {{members}}    }
            """);
    }

    private static string Registration(RegisteredEntity entry, Dictionary<string, string> applierNames)
    {
        EntityModel model = entry.Model;
        string spawner = model.Required
            ? $"static (global::Capsule.Scenes.EntitySpawn spawn) => {EntityAccessorRenderer.ConstructorName(model.QualifiedName)}(spawn)"
            : $"static (global::Capsule.Scenes.EntitySpawn spawn) => new {model.QualifiedName}(spawn)";
        string apply = applierNames.TryGetValue(model.QualifiedName, out string? applier) ? $", {applier}" : string.Empty;

        return $"new global::Capsule.Scenes.EntityRegistration({CodeText.Literal(entry.Key)}, {spawner}{apply})";
    }

    // The base constructor calls the applier before the derived body runs. Inherited members run through the
    // base's applier so shared array reads keep one element reader across subclasses.
    private static string Applier(EntityModel model, string? ancestor, List<PropertyModel> set)
    {
        string inherited = ancestor is null ? string.Empty : $"{StatementIndent}{ancestor}(placed, members);\n";

        return $$"""

                    private static void {{ApplierName(model.QualifiedName)}}(global::Capsule.Scenes.Entity placed, global::Capsule.Scenes.AuthoredMembers members)
                    {
            {{inherited}}{{StatementIndent}}{{model.QualifiedName}} entity = ({{model.QualifiedName}})placed;
            {{PropertyReadRenderer.Assignments(set, "entity", model.QualifiedName, StatementIndent)}}{{PropertyReadRenderer.Declares(model.Authored, StatementIndent)}}        }

            """;
    }

    // Game.Lamp's applier is Apply_Game_Lamp.
    private static string ApplierName(string qualifiedName) => "Apply_" + CodeText.TypeIdentifier(qualifiedName);

    // The method one asset type's reads resolve a key through: a search of the build's table, or null when the
    // compilation has none.
    internal static string Lookup(AssetLookup lookup) => $$"""

                private static {{lookup.Form.Type}}? {{lookup.Form.Lookup}}(string key) => {{(lookup.TableShipped ? $"global::{lookup.Form.Table}.{lookup.Form.Find}(key)" : "null")}};

        """;
}

// The [UnsafeAccessor] members CapsuleEntities and CapsuleScenes declare, for what generated code cannot reach in
// plain C#: a member the game cannot assign or read, and a constructor it cannot call or that C#'s required members guard.
internal static class EntityAccessorRenderer
{
    private const string UnsafeAccessor = "global::System.Runtime.CompilerServices.UnsafeAccessor";

    // C#'s required members are checked at a new expression. Generated code sets a class's required references
    // past construction. It calls the constructor through an accessor the check does not reach.
    internal static string Constructor(string qualifiedName, string parameter) => $$"""

                [{{UnsafeAccessor}}({{UnsafeAccessor}}Kind.Constructor)]
                private static extern {{qualifiedName}} {{ConstructorName(qualifiedName)}}({{parameter}});

        """;

    // The accessors the authored members need, one per member however many classes inherit it: a setter where
    // generated code cannot assign the member, and a getter where it cannot read an object the member holds. A member
    // of a generic class is reached through a generic class of accessors whose type parameters match that class's.
    internal static string Accessors(IEnumerable<PropertyModel> authored) => string.Concat(authored
        .Where(static property => Sets(property) || Gets(property))
        .Select(static property => property with { TypeArguments = string.Empty })
        .Distinct()
        .GroupBy(static property => AccessorClass(property, property.TypeParameters))
        .Select(static owner => owner.Key.Length == 0
            ? $"\n{string.Join("\n\n", owner.Select(static property => Accessor(property, "        ", "private")))}\n"
            : $$"""

                    private static class {{owner.Key}}{{owner.First().Constraints}}
                    {
            {{string.Join("\n\n", owner.Select(static property => Accessor(property, "            ", "internal")))}}
                    }

            """));

    /// <summary>How an assignment names the accessor setting <paramref name="property"/>, through its class of accessors if it has one.</summary>
    internal static string SetterReference(PropertyModel property)
    {
        string owner = AccessorClass(property, property.TypeArguments);

        return owner.Length == 0 ? SetterName(property) : $"{owner}.{SetterName(property)}";
    }

    /// <summary>How a read names the accessor getting <paramref name="property"/>, through its class of accessors if it has one.</summary>
    internal static string GetterReference(PropertyModel property)
    {
        string owner = AccessorClass(property, property.TypeArguments);

        return owner.Length == 0 ? GetterName(property) : $"{owner}.{GetterName(property)}";
    }

    // Game.Door's constructor accessor is New_Game_Door.
    internal static string ConstructorName(string qualifiedName) => "New_" + CodeText.TypeIdentifier(qualifiedName);

    // A held field that generated code cannot read is read through the reference its setter accessor returns.
    private static bool Sets(PropertyModel property) => !property.Direct && (!property.Held || property is { Field: true, Readable: false });

    // A property holding an object whose getter generated code cannot call. A field's setter accessor reads it too.
    private static bool Gets(PropertyModel property) => property is { Kind: PropertyKind.Object, Array: false, Readable: false, Gettable: true, Field: false };

    // The setter, the getter or both that one member needs.
    private static string Accessor(PropertyModel property, string indent, string access)
    {
        string setter = Sets(property) ? Setter(property, indent, access) : string.Empty;
        string getter = Gets(property)
            ? $"{indent}[{UnsafeAccessor}({UnsafeAccessor}Kind.Method, Name = \"get_{property.Name}\")]\n"
                + $"{indent}{access} static extern {property.Declared} {GetterName(property)}({property.Declaring} owner);"
            : string.Empty;

        return setter.Length > 0 && getter.Length > 0 ? setter + "\n\n" + getter : setter + getter;
    }

    // The accessor that sets one member: a field's returns a reference to it, a property's calls its setter.
    private static string Setter(PropertyModel property, string indent, string access) => property.Field
        ? $"{indent}[{UnsafeAccessor}({UnsafeAccessor}Kind.Field, Name = \"{property.Name}\")]\n"
            + $"{indent}{access} static extern ref {property.Declared} {SetterName(property)}({property.Declaring} owner);"
        : $"{indent}[{UnsafeAccessor}({UnsafeAccessor}Kind.Method, Name = \"set_{property.Name}\")]\n"
            + $"{indent}{access} static extern void {SetterName(property)}({property.Declaring} owner, {property.Declared} value);";

    // Set or Get and the member's key capitalized: _tuning is set by SetTuning. A class's keys are unique and never
    // start with a capital. Its accessor names are unique too.
    private static string SetterName(PropertyModel property) => "Set" + Capitalized(property.Key);

    private static string GetterName(PropertyModel property) => "Get" + Capitalized(property.Key);

    private static string Capitalized(string key) => key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key.Substring(1);

    // The class of accessors for a member of a generic type, named for that type and taking the given type
    // arguments: a member of Game.Held<T> is set through Game_HeldAccessors<T>. Empty for any other member.
    private static string AccessorClass(PropertyModel property, string arguments) => property.TypeParameters.Length == 0
        ? string.Empty
        : $"{CodeText.TypeIdentifier(property.Declaring.Substring(0, property.Declaring.IndexOf('<')))}Accessors<{arguments}>";
}
