using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

// A placement sets the members its entity class marks [Authorable], the document's top-level keys those of the scene
// class composing it, and a member's JSON object those of the class it holds or constructs. Each [Authorable] member
// is kept with the reason it cannot be set, if any, and each other member only where it carries C#'s required.
internal static partial class PropertySchema
{
    // What a document object holding the member is: an entry, the scene, or an object a member holds.
    private enum Role
    {
        Entity,
        Scene,
        Object,
    }

    // Each class's members as FaultOf finds them, found once per compilation for all the [Authorable] members it declares.
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<INamedTypeSymbol, EquatableArray<PropertyModel>>> Checked = new();

    /// <summary>Whether a member of <paramref name="type"/> names another entry: an entity class or any interface.</summary>
    internal static bool IsReference(ITypeSymbol type, Compilation compilation) =>
        type.TypeKind == TypeKind.Interface
        || (type is INamedTypeSymbol { TypeKind: TypeKind.Class } named
            && (SymbolEqualityComparer.Default.Equals(named, compilation.GetTypeByMetadataName(MetadataNames.Entity)) || SymbolShape.DerivesFrom(named, compilation, MetadataNames.Entity)));

    /// <summary>
    /// Every type a member taking an entity of <paramref name="type"/> may declare: the class, its base classes and
    /// its interfaces, fully qualified.
    /// </summary>
    internal static EquatableArray<string> AssignableTo(INamedTypeSymbol type)
    {
        IEnumerable<INamedTypeSymbol> types = type.AllInterfaces.Append(type).Concat(SymbolShape.Ancestors(type));

        return new(types.Select(static assignable => assignable.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToImmutableArray());
    }

    /// <summary>
    /// Every field and property of <paramref name="type"/> and all its base classes, engine ones included, that a key
    /// could name, base classes first.
    /// </summary>
    /// <remarks>
    /// A member that a derived member the game can see hides is left out, as in C# member lookup. An override stands
    /// in for the member it overrides.
    /// </remarks>
    internal static EquatableArray<PropertyModel> Of(INamedTypeSymbol type, Compilation compilation) =>
        Of(type, compilation, null);

    /// <summary>
    /// What <see cref="Of(INamedTypeSymbol, Compilation)"/> finds, with every class a member's JSON object fills or
    /// constructs at any depth, each subclass a type key can name among them.
    /// </summary>
    internal static (EquatableArray<PropertyModel> Properties, EquatableArray<ObjectModel> Objects) WithObjects(INamedTypeSymbol type, Compilation compilation)
    {
        Dictionary<string, ObjectModel> objects = new(StringComparer.Ordinal);
        EquatableArray<PropertyModel> properties = Of(type, compilation, objects);

        return (properties, new([.. objects.Values.OrderBy(static model => model.QualifiedName, StringComparer.Ordinal)]));
    }

    // With objects, each object class a member reaches is described into it as well.
    private static EquatableArray<PropertyModel> Of(INamedTypeSymbol type, Compilation compilation, Dictionary<string, ObjectModel>? objects)
    {
        INamedTypeSymbol? authorable = compilation.GetTypeByMetadataName(MetadataNames.AuthorableAttribute);
        HashSet<string> hidden = new(StringComparer.Ordinal);
        List<PropertyModel> properties = [];
        foreach (INamedTypeSymbol current in SymbolShape.Ancestors(type).Prepend(type))
        {
            ImmutableArray<ISymbol> members = current.GetMembers();
            Role role = RoleOf(current, compilation);
            List<PropertyModel> declared = members
                .Where(static member => member is IPropertySymbol { IsIndexer: false } or IFieldSymbol && member.CanBeReferencedByName)
                .Where(member => !hidden.Contains(member.Name))
                .Select(member => Describe(member, authorable, compilation, role, objects))
                .OfType<PropertyModel>()
                .ToList();

            hidden.UnionWith(members
                .Where(member => compilation.IsSymbolAccessibleWithin(member, compilation.Assembly))
                .Select(static member => member.Name));
            properties.InsertRange(0, declared);
        }

        // The later of two authorable members taking one key is the compile error.
        for (int i = 0; i < properties.Count; i++)
        {
            PropertyModel later = properties[i];
            int earlier = properties.FindIndex(0, i, other => other.Authorable && other.Key == later.Key);
            if (later.Authorable && earlier >= 0)
            {
                properties[i] = later with { Clash = properties[earlier].Name };
            }
        }

        return new(properties.ToImmutableArray());
    }

    /// <summary>What is wrong with one [Authorable] member where it is declared, or null when nothing is.</summary>
    internal static AuthorableFault? FaultOf(ISymbol member, Compilation compilation)
    {
        DeclaredAt at = DeclaredAt.From(member.Locations.FirstOrDefault() ?? Location.None);
        PropertyModel model = Checked
            .GetValue(compilation, static _ => new(SymbolEqualityComparer.Default))
            .GetOrAdd(member.ContainingType, type => Of(type, compilation))
            .Items.FirstOrDefault(property => property.At == at);
        string name = $"{member.ContainingType.ToDisplayString()}.{member.Name}";

        return model.Refusal is not null || model.Clash is not null
            ? new AuthorableFault(at, name, model.Key, model.Refusal, model.Clash)
            : null;
    }

    private static Role RoleOf(INamedTypeSymbol type, Compilation compilation) =>
        IsOrDerives(type, compilation, MetadataNames.Scene) ? Role.Scene
        : IsOrDerives(type, compilation, MetadataNames.Entity) ? Role.Entity
        : Role.Object;

    private static bool IsOrDerives(INamedTypeSymbol type, Compilation compilation, string engineType) =>
        SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName(engineType)) || SymbolShape.DerivesFrom(type, compilation, engineType);
}

/// <summary>A type a scene document writes in a JSON form of the engine's own.</summary>
/// <param name="Type">The type as the generator displays it fully qualified.</param>
/// <param name="Read">The <c>AuthoredMembers</c> method the spawner reads it with.</param>
internal sealed record BuiltInForm(string Type, string Read);

/// <summary>An asset type a scene document names by key, resolved at load through a generated lookup.</summary>
/// <param name="Type">The type as the generator displays it fully qualified.</param>
/// <param name="Read">The <c>AuthoredMembers</c> method the spawner reads it with, which also names its lookup.</param>
/// <param name="Table">The metadata name of the build's generated class that searches its keys.</param>
/// <param name="Find">The member of <paramref name="Table"/> that searches them.</param>
internal sealed record AssetForm(string Type, string Read, string Table, string Find)
{
    /// <summary>The generated method resolving a key to its asset.</summary>
    internal string Lookup => "Find" + Read;
}

// Every member type a scene document writes in a form of the engine's own, and how each is read.
internal static class PropertyForms
{
    // A new built-in type is one entry here and one read method of the same name on AuthoredMembers.
    internal static readonly BuiltInForm[] BuiltIns =
    [
        new("bool", "Bool"),
        new("int", "Int"),
        new("float", "Float"),
        new("string", "String"),
        new("global::System.Numerics.Vector2", "Vector2"),
        new("global::Capsule.Rendering.Rect", "Rect"),
        new("global::Capsule.Rendering.ColorRgba", "Color"),
        new("global::Capsule.Navigation.Path2D", "Path"),
    ];

    // A new asset type is one entry here, one read method of the same name on AuthoredMembers, and a search the
    // build writes. Lookups are generated in this order. Each searches data the build wrote, never a switch over
    // the keys: a game's assets reach thousands and its texts tens of thousands, and a string switch that long
    // takes minutes to compile.
    internal static readonly AssetForm[] Assets =
    [
        new("global::Capsule.Assets.TextureHandle", "Texture", MetadataNames.CapsuleAssetIndex, "FindTexture"),
        new("global::Capsule.Audio.AudioClip", "Sound", MetadataNames.CapsuleAssetIndex, "FindSound"),
        new("global::Capsule.Scenes.SceneKey", "Scene", MetadataNames.CapsuleAssetIndex, "FindScene"),
        new("global::Capsule.Localization.TextKey", "Text", MetadataNames.CapsuleStrings, "Table.Find"),
    ];

    /// <summary>Every member type a placement can set, as the refusal of any other type names them.</summary>
    internal static readonly string Supported =
        $"Use {string.Join(", ", BuiltIns.Select(static form => form.Type).Concat(Assets.Select(static asset => asset.Type)).Select(static type => type.Replace("global::", string.Empty)))}, "
        + "an enum or a nullable of one of those, an Entity class or an interface, a class declaring [Authorable] members, "
        + "an array of any type here but a nullable or an array, a ReadOnlyMemory of a built-in type, an enum, a definition or such a class, "
        + "a type declaring [JsonConverter(typeof(...))], or a readonly struct or a record class without settable members "
        + "whose public static readonly fields of its own type a document names";

    internal static BuiltInForm? BuiltIn(string type) => Array.Find(BuiltIns, form => form.Type == type);

    internal static AssetForm? Asset(string type) => Array.Find(Assets, form => form.Type == type);
}
