using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Generators;

internal enum SceneFault
{
    None,
    TypeKeyRequiresContentConstructor,
    InaccessibleType,
    AmbiguousConstructors,
    NotAbstract,
    AmbiguousBaseConstructors,
    GenericBase,
}

/// <summary>
/// One class deriving <see cref="Capsule.Scenes.Scene"/>, abstract included, described once for
/// both keys a scene document can resolve to it.
/// </summary>
/// <remarks>
/// A document's own key composes it when <see cref="Registrable"/> and <see cref="Fault"/> is
/// <see cref="SceneFault.None"/>. A document's <c>baseScene</c> key names it when <see cref="BaseFault"/> is
/// <see cref="SceneFault.None"/>.
/// </remarks>
/// <param name="Documented">Whether a document composes this scene.</param>
/// <param name="Declared">The key <c>[TypeKey]</c> names, or null when the type claims one by convention.</param>
/// <param name="Fault">Why a registration candidate cannot register.</param>
/// <param name="Registrable">Whether this class is a registration candidate at all.</param>
/// <param name="Abstract">Whether the class is abstract, the shape a baseScene's generated subclass needs.</param>
/// <param name="Generic">Whether the class declares type parameters, which generated code cannot name it without.</param>
/// <param name="DerivableContentConstructors">Constructors a derived type in this assembly can call with <c>SceneContent</c> alone.</param>
/// <param name="AccessibleType">Whether the class itself is reachable from generated code.</param>
/// <param name="At">Where a fault about this model is reported.</param>
/// <param name="Properties">What a document's top-level keys may name, as <see cref="PropertySchema.Of"/> finds it.</param>
/// <param name="Objects">Every class a member's JSON object fills or constructs, as <see cref="PropertySchema.WithObjects"/> finds it.</param>
/// <param name="ContentParameters">The content constructor's parameters, as <see cref="SymbolShape.Parameters"/> writes them.</param>
/// <param name="Bases">Every class the scene derives from, fully qualified, nearest first.</param>
internal readonly record struct SceneModel(
    string QualifiedName,
    string DisplayName,
    string ContainingNamespace,
    string TypeName,
    bool Documented,
    string? Declared,
    SceneFault Fault,
    bool Registrable,
    bool Abstract,
    bool Generic,
    int DerivableContentConstructors,
    bool AccessibleType,
    DeclaredAt At,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<ObjectModel> Objects,
    string ContentParameters,
    EquatableArray<string> Bases) : IClaimingClass
{
    /// <summary>Every member a document's top-level keys set, the engine's own Scene members included.</summary>
    internal IEnumerable<PropertyModel> Authored => PropertyModel.AuthoredIn(Properties);

    /// <summary>The engine's plain Scene, whose applier serves every class that adds no authorable member to it.</summary>
    internal const string EngineScene = "global::" + MetadataNames.Scene;

    /// <summary>
    /// Whether generated code emits and registers an applier for the class: code can name it, and it or a game base
    /// declares an authorable member.
    /// </summary>
    internal bool Applied => AccessibleType && !Generic && Authored.Any(static property => property.Declaring != EngineScene);

    /// <summary>The class whose applier composes this one: itself, or the engine's Scene when it adds no member.</summary>
    internal string Composing => Applied ? QualifiedName : EngineScene;

    /// <summary>
    /// Whether generated code constructs the class past C#'s required check: its required members are all
    /// entity references the document sets. A class with any other required member stays the compiler's error.
    /// </summary>
    internal bool Required =>
        Properties.Items.Any(static property => property.RequiredKeyword)
        && !Properties.Items.Any(static property => property.CodeOnly);

    /// <summary>Why a document's baseScene cannot name this class, or <see cref="SceneFault.None"/> when it can.</summary>
    internal SceneFault BaseFault =>
        !Abstract ? SceneFault.NotAbstract
        : Generic ? SceneFault.GenericBase
        : !AccessibleType ? SceneFault.InaccessibleType
        : DerivableContentConstructors != 1 ? SceneFault.AmbiguousBaseConstructors
        : SceneFault.None;
}

/// <summary>
/// One scene document the build ships, keyed as the build keys it, with the baseScene <see cref="SceneResolver"/>
/// resolves.
/// </summary>
internal readonly record struct SceneDocumentModel(string Key, string? BaseScene);

// Reads the two things a scene document resolves against: every Scene class, and every document the build shipped.
internal static class SceneDescriber
{
    // A document's baseScene is resolved against every Scene subclass the assembly declares. Every one is
    // modeled here whether or not a document ever names it.
    internal static SceneModel? Describe(INamedTypeSymbol type, TypeDeclarationSyntax declaration, Compilation compilation)
    {
        if (!SymbolShape.DerivesFrom(type, compilation, MetadataNames.Scene))
        {
            return null;
        }

        bool concreteScene = SymbolShape.IsConcreteClass(type);

        // A derived type in this assembly can call any of these. A baseScene needs exactly one.
        List<IMethodSymbol> derivable = SymbolShape.ConstructorsTaking(type, compilation, MetadataNames.SceneContent);
        List<IMethodSymbol> constructors = concreteScene ? SymbolShape.RegistrableConstructors(type, compilation, MetadataNames.SceneContent) : [];
        int contentConstructors = constructors.Count;
        string contentParameters = contentConstructors == 1 ? SymbolShape.Parameters(constructors[0]) : string.Empty;
        bool parameterless = concreteScene && SymbolShape.HasPublicParameterlessConstructor(type);
        // [TypeKey] names the document a concrete scene claims, or the baseScene key of an abstract one.
        string? declared = SymbolShape.DeclaredTypeKey(type, compilation);
        bool accessible = SymbolShape.IsAccessibleFromGeneratedCode(type);
        (EquatableArray<PropertyModel> properties, EquatableArray<ObjectModel> objects) = PropertySchema.WithObjects(type, compilation);

        if (declared is not null && concreteScene)
        {
            if (contentConstructors == 0)
            {
                return Model(SceneFault.TypeKeyRequiresContentConstructor);
            }

            if (contentConstructors > 1 || parameterless)
            {
                return Model(SceneFault.AmbiguousConstructors);
            }

            return Model(Accessibility(), documented: true);
        }

        if (!concreteScene || (contentConstructors == 0 && !parameterless))
        {
            return Model(SceneFault.None, registrable: false);
        }

        if (contentConstructors > 1 || (contentConstructors == 1 && parameterless))
        {
            return Model(SceneFault.AmbiguousConstructors);
        }

        return Model(Accessibility(), documented: contentConstructors == 1);

        SceneFault Accessibility() => accessible ? SceneFault.None : SceneFault.InaccessibleType;

        SceneModel Model(SceneFault fault, bool documented = false, bool registrable = true) =>
            new(
                SymbolShape.QualifiedName(type), type.ToDisplayString(), SymbolShape.NamespaceOf(type), type.Name,
                documented, declared, fault, registrable, type.IsAbstract, type.IsGenericType, derivable.Count, accessible,
                DeclaredAt.From(declaration.Identifier.GetLocation()), properties, objects, contentParameters, Bases(type));
    }

    // The engine's plain Scene, which a document naming no class and no baseScene composes. Its members are the
    // engine's own, which every scene class inherits.
    internal static SceneModel? DescribeEngineScene(Compilation compilation)
    {
        if (compilation.GetTypeByMetadataName(MetadataNames.Scene) is not { } scene)
        {
            return null;
        }

        (EquatableArray<PropertyModel> properties, EquatableArray<ObjectModel> objects) = PropertySchema.WithObjects(scene, compilation);

        return new SceneModel(
            SymbolShape.QualifiedName(scene), scene.ToDisplayString(), SymbolShape.NamespaceOf(scene), scene.Name,
            Documented: false, Declared: null, SceneFault.None, Registrable: false, Abstract: false, Generic: false,
            DerivableContentConstructors: 1, AccessibleType: true, DeclaredAt.From(Location.None), properties, objects, string.Empty, Bases(scene));
    }

    private static EquatableArray<string> Bases(INamedTypeSymbol type) => new([.. SymbolShape.Ancestors(type).Select(SymbolShape.QualifiedName)]);

    /// <summary>
    /// The document a key member the build marked describes, with the baseScene the build's own parser read out of
    /// it. Null for a member whose mark names no key.
    /// </summary>
    internal static SceneDocumentModel? DescribeDocument(GeneratorAttributeSyntaxContext marked)
    {
        if (marked.TargetSymbol is not IPropertySymbol member)
        {
            return null;
        }

        string? key = null;
        string? baseScene = null;
        foreach (KeyValuePair<string, TypedConstant> named in marked.Attributes[0].NamedArguments)
        {
            switch (named.Key)
            {
                case "Key":
                    key = named.Value.Value as string;
                    break;
                case "BaseScene":
                    baseScene = named.Value.Value as string;
                    break;
            }
        }

        return key is null
            ? null
            : new SceneDocumentModel(key, baseScene);
    }
}
