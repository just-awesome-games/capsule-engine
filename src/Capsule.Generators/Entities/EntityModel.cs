namespace Capsule.Generators;

internal enum EntityFault
{
    None,
    NotAConcreteEntity,
    MissingSpawnConstructor,
    BlankTypeKey,
    InaccessibleType,
    AmbiguousSpawnConstructors,
    SpawnNotPassedToBase,
}

/// <summary>One class the entity registry considered, with the key it claims or the fault it carries.</summary>
/// <param name="Declared">The key <c>[TypeKey]</c> names, or null when the type claims one by convention.</param>
/// <param name="At">Where a fault about this model is reported.</param>
/// <param name="Properties">What a document entry's keys may name, as <see cref="PropertySchema.Of"/> finds it.</param>
/// <param name="Objects">Every class a member's JSON object fills or constructs, as <see cref="PropertySchema.WithObjects"/> finds it.</param>
/// <param name="AssignableTo">What a reference member naming this entity may declare, as <see cref="PropertySchema.AssignableTo"/> finds it.</param>
/// <param name="SpawnParameters">The spawn constructor's parameters, as <see cref="SymbolShape.Parameters"/> writes them.</param>
internal readonly record struct EntityModel(
    string QualifiedName,
    string DisplayName,
    string ContainingNamespace,
    string TypeName,
    string? Declared,
    EntityFault Fault,
    DeclaredAt At,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<ObjectModel> Objects,
    EquatableArray<string> AssignableTo,
    string SpawnParameters) : IClaimingClass
{
    // Only code satisfies C#'s required on a member no placement sets. Only code places such a class.
    internal bool CodeOnly => Properties.Items.Any(static property => property.CodeOnly);

    // A class whose placement sets C#'s required members is constructed past the compiler's check.
    internal bool Required => Properties.Items.Any(static property => property.RequiredKeyword);

    /// <summary>Every member a placement sets.</summary>
    internal IEnumerable<PropertyModel> Authored => PropertyModel.AuthoredIn(Properties);
}

/// <summary>How generated code constructs an object class.</summary>
internal enum ObjectConstruction
{
    // Abstract, with no parameterless constructor, or with C#'s required members. A document fills an instance a
    // member holds, or names a subclass.
    None,

    // A parameterless constructor generated code can call.
    New,

    // A non-public parameterless constructor, which generated code reaches through an accessor.
    Accessor,
}

/// <summary>One class a member's JSON object fills or constructs, with what the object's keys may name.</summary>
/// <param name="QualifiedName">The class, fully qualified.</param>
/// <param name="Declared">The key <c>[TypeKey]</c> names, or null when the class claims one by convention.</param>
/// <param name="Properties">What the object's keys may name, as <see cref="PropertySchema.Of"/> finds it.</param>
/// <param name="Subclasses">
/// Every class deriving from it that generated code can name, fully qualified, deepest first. Each has an
/// <see cref="ObjectModel"/> of its own.
/// </param>
internal readonly record struct ObjectModel(
    string QualifiedName,
    string DisplayName,
    string ContainingNamespace,
    string TypeName,
    string? Declared,
    DeclaredAt At,
    ObjectConstruction Construction,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<string> Subclasses) : IClaimingClass
{
    /// <summary>Every member the object's keys set.</summary>
    internal IEnumerable<PropertyModel> Authored => PropertyModel.AuthoredIn(Properties);
}

internal enum PropertyKind
{
    // One of PropertyForms.BuiltIns, read by the method its entry names.
    BuiltIn,

    // An enum member or a definition, read as a name the generated switch matches.
    Named,

    // A type declaring [JsonConverter], read through that converter at load.
    Converted,

    // An entity class or an interface, written as the id of another entry and set once every entry is constructed.
    Reference,

    // A [Flags] enum, read as member names joined by commas, each matched by the generated switch.
    Flags,

    // One of PropertyForms.Assets, read as a key its generated lookup resolves to a CapsuleAssets member.
    Asset,

    // A class declaring authorable members, read as a JSON object of them into the instance the member holds,
    // or into a new instance of the class or of the subclass its type key names.
    Object,
}

/// <summary>
/// One field or property of a class a document object's key may name: an authorable member it sets, or one with the
/// reason it cannot, or a member only code can set because it carries C#'s <c>required</c>.
/// </summary>
/// <param name="Key">The member's name camel-cased, a field's leading underscore dropped, which is its JSON key.</param>
/// <param name="Required">
/// Whether every placement must set it: <c>[Authorable(Required = true)]</c>, or C#'s <c>required</c> on an entity reference.
/// </param>
/// <param name="RequiredKeyword">Whether the member carries C#'s <c>required</c>.</param>
/// <param name="Direct">Whether generated code assigns it in plain C#, where otherwise an accessor sets it.</param>
/// <param name="Readable">Whether generated code reads it in plain C#, where otherwise an accessor reads it.</param>
/// <param name="Gettable">Whether it can be read at all. An object read into a set-only property fills no held instance.</param>
/// <param name="Held">Whether it has no setter and a document fills the object it holds in place.</param>
/// <param name="Mutable">Whether code can set it once its object is built: a property with a <c>set</c> accessor, or a field that is not <c>readonly</c>.</param>
/// <param name="Declaring">
/// The fully qualified type declaring the member, which its accessor takes. A generic type is written with
/// its own type parameters.
/// </param>
/// <param name="TypeParameters">The declaring type's type parameters, outer types' first, or empty.</param>
/// <param name="TypeArguments">What the entity's base closes those parameters with, fully qualified.</param>
/// <param name="Constraints">The <c>where</c> clauses on those parameters, fully qualified, or empty.</param>
/// <param name="Type">The fully qualified type, or an array's element type, without the <c>?</c> of a nullable one.</param>
/// <param name="Nullable">Whether a JSON null is accepted.</param>
/// <param name="Array">Whether the member holds many of <paramref name="Type"/>, an array written as a JSON array or a tile map.</param>
/// <param name="TileMap">Whether the member is a tile map file, whose set lists tiles of <paramref name="Type"/> that every composition of one document shares.</param>
/// <param name="Names">An enum's members or a type's definitions, each with its JSON name.</param>
/// <param name="Converter">The fully qualified converter a converted type declares.</param>
/// <param name="Refusal">Why a placement cannot set the member and the fix, or null when it can.</param>
/// <param name="Clash">An earlier authorable member taking the same key, or null.</param>
internal readonly record struct PropertyModel(
    string Name,
    string Key,
    bool Authorable,
    bool Required,
    bool RequiredKeyword,
    bool Field,
    bool Direct,
    bool Readable,
    bool Gettable,
    bool Held,
    bool Mutable,
    PropertyKind Kind,
    string Declaring,
    string TypeParameters,
    string TypeArguments,
    string Constraints,
    string Type,
    bool Nullable,
    bool Array,
    bool TileMap,
    EquatableArray<(string Json, string Member)> Names,
    string? Converter,
    string? Refusal,
    string? Clash,
    DeclaredAt At)
{
    internal bool Settable => Refusal is null && Clash is null;

    /// <summary>The member's type as C# declares it, fully qualified.</summary>
    internal string Declared => (TileMap ? "global::" + MetadataNames.TileMapFile : Type + (Array ? "[]" : string.Empty)) + (Nullable ? "?" : string.Empty);

    /// <summary>Every member of <paramref name="properties"/> a document sets: authorable and settable.</summary>
    internal static IEnumerable<PropertyModel> AuthoredIn(EquatableArray<PropertyModel> properties) =>
        properties.Items.Where(static property => property.Authorable && property.Settable);

    // C#'s required on anything but an [Authorable] entity reference or array of them, which only code can satisfy.
    internal bool CodeOnly => RequiredKeyword && !(Authorable && Kind == PropertyKind.Reference);
}

/// <summary>An [Authorable] member no placement can set, or the later of two taking one key.</summary>
internal readonly record struct AuthorableFault(DeclaredAt At, string Member, string Key, string? Refusal, string? Clash);
