using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Capsule.Generators;

// The wiring from what the compilation holds to each file the generator writes and each check it runs.
// Every step's logic lives in its domain's folder. A plan carries its diagnostics as data. Diagnostic
// compares its arguments by reference. A plan holding any is never cached and its step reports again.
[Generator(LanguageNames.CSharp)]
public sealed class RegistryGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<GeneratorRole> role = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => GeneratorRoles.Read(options.GlobalOptions));
        IncrementalValueProvider<ProjectConfiguration> project = context.CompilationProvider
            .Combine(role)
            .Select(static (input, _) =>
            {
                (Compilation compilation, GeneratorRole declared) = input;

                return new ProjectConfiguration(
                    declared,
                    ScenesReferenced: compilation.GetTypeByMetadataName(MetadataNames.Scene) is not null,
                    RuntimeReferenced: compilation.GetTypeByMetadataName(MetadataNames.CapsuleEngine) is not null,
                    ShippedTables: new([.. PropertyForms.Assets
                        .Select(static form => form.Table)
                        .Distinct(StringComparer.Ordinal)
                        .Where(table => compilation.GetTypeByMetadataName(table) is not null)]),
                    // The list is internal. One a referenced assembly holds is that assembly's provider's to hand over.
                    ShipsShaders: compilation.Assembly.GetTypeByMetadataName(MetadataNames.CapsuleShaders) is not null,
                    compilation.AssemblyName ?? "Game");
            });
        IncrementalValueProvider<bool> isLogicAssembly = project.Select(static (configured, _) => configured.IsLogicAssembly);
        IncrementalValueProvider<string?> providerName = project
            .Select(static (configured, _) => configured.IsLogicAssembly ? TypeNaming.RegistryProviderName(configured.AssemblyName) : null);
        IncrementalValueProvider<bool> shipsShaders = project.Select(static (configured, _) => configured.ShipsShaders);
        IncrementalValueProvider<string> rootNamespace = RootNamespace(context);

        // What the game declares. Syntax-backed models come from one pass over every type declaration: what each scene,
        // entity and component class reads from CapsuleAssets in its own code, what the engine reads from each entity and
        // component class in every project whatever its role, and each positional record's [Authorable] properties.
        IncrementalValuesProvider<RegistryCandidate> candidates = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => MayBeRegistered(node), static (syntax, cancellation) => Describe(syntax, cancellation))
            .Where(static candidate => !candidate.IsEmpty);
        IncrementalValueProvider<EquatableArray<EntityModel>> entities = Collected(candidates, static candidate => candidate.Entity);
        IncrementalValueProvider<EquatableArray<SceneModel>> scenes = Collected(candidates, static candidate => candidate.Scene);

        // The engine's own Scene, whose members every document's top-level keys may set, and its tile map, which
        // every document may place.
        IncrementalValueProvider<SceneModel?> engineScene = context.CompilationProvider
            .Select(static (compilation, _) => SceneDescriber.DescribeEngineScene(compilation));
        IncrementalValueProvider<EntityModel?> engineTileMap = context.CompilationProvider
            .Select(static (compilation, _) => EntityDescriber.DescribeEngine(compilation, MetadataNames.TileMap));

        // What the build declares on CapsuleAssets: every scene document it shipped, whether or not a class
        // claims it, with the baseScene it names, read once by the build's own parser.
        IncrementalValueProvider<EquatableArray<SceneDocumentModel>> documents = Collected(Marked(
            context, MetadataNames.SceneDocumentKeyAttribute, static marked => SceneDescriber.DescribeDocument(marked)));

        IncrementalValueProvider<PreloadPlan> preloadPlan = Collected(candidates, static candidate => candidate.Preload)
            .Select(static (models, _) => PreloadResolver.Resolve(models))
            .WithTrackingName("PreloadPlan");
        IncrementalValueProvider<EquatableArray<ClassTraitsModel>> classTraits = Collected(candidates, static candidate => candidate.Traits)
            .WithTrackingName("ClassTraits");
        IncrementalValueProvider<string> assemblyName = project.Select(static (configured, _) => configured.AssemblyName);

        // What each [Authorable] member is, checked where it is declared, whether or not a class spawns it.
        IncrementalValuesProvider<AuthorableFault> authorableFaults = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                MetadataNames.AuthorableAttribute,
                static (node, _) => node is PropertyDeclarationSyntax or VariableDeclaratorSyntax,
                static (marked, _) => AuthorableCheck.Describe(marked))
            .Where(static fault => fault is not null)
            .Select(static (fault, _) => fault!.Value);
        IncrementalValuesProvider<AuthorableFault> recordAuthorableFaults = candidates
            .SelectMany(static (candidate, _) => candidate.RecordFaults.Items);
        IncrementalValueProvider<EquatableArray<string>> writableAuthorableFields = Collected(context.SyntaxProvider
            .ForAttributeWithMetadataName(
                MetadataNames.AuthorableAttribute,
                static (node, _) => node is VariableDeclaratorSyntax,
                static (marked, _) => AuthorableSuppressionRenderer.Describe(marked))
            .Where(static id => id is not null)
            .Select(static (id, _) => id!));

        // What the shell references. Only the shell walks every referenced assembly's attributes. The
        // role filter comes before the walk.
        IncrementalValueProvider<BootModel> boot = project
            .Combine(context.CompilationProvider)
            .Select(static (input, _) => input.Left.IsShellAssembly ? BootDescriber.Describe(input.Right) : BootModel.None)
            .WithTrackingName("BootModel");

        // The plans each file is rendered from.
        IncrementalValueProvider<RegistryInputs> shared = project
            .Combine(rootNamespace)
            .Combine(documents)
            .Select(static (input, _) => new RegistryInputs(
                input.Left.Left.IsLogicAssembly, input.Left.Right, input.Right, input.Left.Left.ShippedTables));
        IncrementalValueProvider<EntityPlan> entityPlan = entities
            .Combine(engineTileMap).Combine(shared)
            .Select(static (input, _) => EntityResolver.Resolve(new EntityInputs(input.Left.Left, input.Left.Right, input.Right)))
            .WithTrackingName("EntityPlan");
        IncrementalValueProvider<ScenePlan> scenePlan = scenes
            .Combine(engineScene).Combine(shared)
            .Select(static (input, _) => SceneResolver.Resolve(new SceneInputs(input.Left.Left, input.Left.Right, input.Right)))
            .WithTrackingName("ScenePlan");
        IncrementalValueProvider<NamedClassPlan> driverPlan = Planned(candidates, static candidate => candidate.Driver, NamedRegistry.InputDrivers);
        IncrementalValueProvider<NamedClassPlan> payloadPlan = Planned(candidates, static candidate => candidate.Payload, NamedRegistry.ScenePayloads);
        IncrementalValueProvider<BootPlan> bootPlan = boot
            .Combine(driverPlan).Combine(payloadPlan)
            .Select(static (input, _) => BootResolver.Resolve(input.Left.Left, input.Left.Right, input.Right))
            .WithTrackingName("BootPlan");

        // Every file and every check, one per row.
        context.RegisterSourceOutput(authorableFaults, AuthorableCheck.Report);
        context.RegisterSourceOutput(recordAuthorableFaults, AuthorableCheck.Report);
        context.RegisterSourceOutput(writableAuthorableFields, AuthorableSuppressionRenderer.Emit);
        context.RegisterSourceOutput(entityPlan, EntityRenderer.Emit);
        context.RegisterSourceOutput(scenePlan.Combine(providerName), SceneRenderer.Emit);
        context.RegisterSourceOutput(scenePlan.Combine(documents), DocumentClaimCheck.Run);
        context.RegisterSourceOutput(driverPlan.Combine(isLogicAssembly), static (production, input) => NamedClassRenderer.Emit(production, input, NamedRegistry.InputDrivers));
        context.RegisterSourceOutput(payloadPlan.Combine(isLogicAssembly), static (production, input) => NamedClassRenderer.Emit(production, input, NamedRegistry.ScenePayloads));
        context.RegisterSourceOutput(preloadPlan.Combine(isLogicAssembly), PreloadRenderer.Emit);
        context.RegisterSourceOutput(providerName.Combine(shipsShaders), RegistryProviderRenderer.Emit);
        context.RegisterSourceOutput(classTraits.Combine(assemblyName), ClassTraitsRenderer.Emit);
        context.RegisterSourceOutput(bootPlan, BootRenderer.Emit);
        context.RegisterSourceOutput(project, RoleCheck.Report);
    }

    // Syntax only. This runs on every node at every keystroke, and a semantic lookup here would be paid
    // each time. One pass describes every domain for the same reason: a pass per domain would walk
    // every tree and bind the declaration once for each.
    private static bool MayBeRegistered(SyntaxNode node) =>
        node is TypeDeclarationSyntax declaration
        && (Registers(declaration)
            || PreloadDescriber.MayRead(declaration)
            || ClassTraitsDescriber.MayHaveTraits(declaration)
            || AuthorableCheck.MayMarkRecordProperty(declaration));

    // Whether the declaration may be an entity, a scene, an input driver or a scene payload.
    private static bool Registers(TypeDeclarationSyntax declaration) =>
        declaration.BaseList is not null || declaration.AttributeLists.Count > 0;

    private static RegistryCandidate Describe(GeneratorSyntaxContext context, CancellationToken cancellation)
    {
        TypeDeclarationSyntax declaration = (TypeDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, cancellation) is not INamedTypeSymbol type)
        {
            return default;
        }

        SemanticModel semantic = context.SemanticModel;
        Compilation compilation = semantic.Compilation;
        bool registers = Registers(declaration);

        // Each domain reads only the declarations its own filter passes.
        return new RegistryCandidate(
            registers ? EntityDescriber.Describe(type, declaration, semantic) : null,
            registers ? SceneDescriber.Describe(type, declaration, compilation) : null,
            registers ? NamedClassDescriber.Describe(type, declaration, compilation, NamedRegistry.InputDrivers) : null,
            registers ? NamedClassDescriber.Describe(type, declaration, compilation, NamedRegistry.ScenePayloads) : null,
            PreloadDescriber.MayRead(declaration)
                ? PreloadDescriber.Describe(type, (ClassDeclarationSyntax)declaration, semantic, cancellation)
                : null,
            ClassTraitsDescriber.MayHaveTraits(declaration) ? ClassTraitsDescriber.Describe(type, compilation) : null,
            AuthorableCheck.DescribeRecord(declaration, type, compilation));
    }

    // Keys are measured against the declared root namespace, or the assembly name when the project
    // leaves it to MSBuild's default.
    private static IncrementalValueProvider<string> RootNamespace(IncrementalGeneratorInitializationContext context) =>
        context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue(MetadataNames.RootNamespaceProperty, out string? declared) && declared.Length > 0
                    ? declared
                    : null)
            .Combine(context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? string.Empty))
            .Select(static (input, _) => input.Left ?? input.Right);

    // Every CapsuleAssets member the build marked with the attribute, described.
    private static IncrementalValuesProvider<TModel> Marked<TModel>(
        IncrementalGeneratorInitializationContext context, string attribute, Func<GeneratorAttributeSyntaxContext, TModel?> describe)
        where TModel : struct =>
        context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attribute,
                static (node, _) => node is PropertyDeclarationSyntax,
                (marked, _) => describe(marked))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!.Value);

    private static IncrementalValueProvider<EquatableArray<TModel>> Collected<TModel>(IncrementalValuesProvider<TModel> models) =>
        models.Collect().Select(static (items, _) => new EquatableArray<TModel>(items));

    // One named registry's plan, from its models out of the candidates.
    private static IncrementalValueProvider<NamedClassPlan> Planned(
        IncrementalValuesProvider<RegistryCandidate> candidates, Func<RegistryCandidate, NamedClassModel?> domain, NamedRegistry registry) =>
        Collected(candidates, domain)
            .Select((models, _) => NamedClassResolver.Resolve(models, registry))
            .WithTrackingName(registry.Plan);

    // One domain's models out of the candidates.
    private static IncrementalValueProvider<EquatableArray<TModel>> Collected<TModel>(
        IncrementalValuesProvider<RegistryCandidate> candidates, Func<RegistryCandidate, TModel?> domain)
        where TModel : struct =>
        Collected(candidates.Where(candidate => domain(candidate) is not null).Select((candidate, _) => domain(candidate)!.Value));
}

/// <summary>What the project declares and references, which decides every file the generator writes.</summary>
/// <param name="ScenesReferenced">Whether <c>Capsule.Scenes</c> is referenced, without which a logic assembly has no registry to hold.</param>
/// <param name="RuntimeReferenced">Whether <c>Capsule.Runtime</c> is referenced, without which a shell has no engine to boot.</param>
/// <param name="ShippedTables">Each <see cref="AssetForm.Table"/> the compilation sees, which a document's asset keys resolve through.</param>
/// <param name="ShipsShaders">Whether the asset build listed any shader in this assembly, as <c>CapsuleShaders</c>.</param>
internal readonly record struct ProjectConfiguration(
    GeneratorRole Role,
    bool ScenesReferenced,
    bool RuntimeReferenced,
    EquatableArray<string> ShippedTables,
    bool ShipsShaders,
    string AssemblyName)
{
    /// <summary>Whether the game's registries are generated here.</summary>
    internal bool IsLogicAssembly => Role == GeneratorRole.Logic && ScenesReferenced;

    /// <summary>Whether the game's entry point is generated here.</summary>
    internal bool IsShellAssembly => Role == GeneratorRole.Shell && RuntimeReferenced;
}

/// <summary>What both registry resolvers read beside their own models: the project and what the build declared.</summary>
/// <param name="Documents">Every scene document the build shipped.</param>
/// <param name="ShippedTables">Each <see cref="AssetForm.Table"/> the compilation sees.</param>
internal readonly record struct RegistryInputs(
    bool IsLogicAssembly,
    string RootNamespace,
    EquatableArray<SceneDocumentModel> Documents,
    EquatableArray<string> ShippedTables);

/// <summary>What the entity resolver reads.</summary>
/// <param name="EngineTileMap">The engine's tile map, which every logic assembly registers under its key.</param>
internal readonly record struct EntityInputs(EquatableArray<EntityModel> Models, EntityModel? EngineTileMap, RegistryInputs Shared);

/// <summary>What the scene resolver reads.</summary>
/// <param name="EngineScene">The engine's plain Scene, which a document naming no class composes.</param>
internal readonly record struct SceneInputs(EquatableArray<SceneModel> Models, SceneModel? EngineScene, RegistryInputs Shared);

/// <summary>What one type declaration was read as, with every domain described from one symbol binding.</summary>
/// <remarks>A declaration can be a scene and an input driver at once, and carries its preload reads and class traits beside.</remarks>
/// <param name="Scene">
/// Every Scene-deriving class, abstract included. A document's own key can compose it, or its
/// baseScene key can name it, and the scene resolver filters which at the point of use.
/// </param>
internal readonly record struct RegistryCandidate(
    EntityModel? Entity,
    SceneModel? Scene,
    NamedClassModel? Driver,
    NamedClassModel? Payload,
    PreloadModel? Preload,
    ClassTraitsModel? Traits,
    EquatableArray<AuthorableFault> RecordFaults)
{
    internal bool IsEmpty =>
        Entity is null && Scene is null && Driver is null && Payload is null && Preload is null && Traits is null
        && RecordFaults.Items.IsEmpty;
}

/// <summary>The role a project's file declares, which decides what the generator and analyzers do in it.</summary>
internal enum GeneratorRole
{
    /// <summary>Neither role: an engine module, a test or a tool. Only the class traits table is generated.</summary>
    None,

    /// <summary><c>&lt;CapsuleGameLogic&gt;</c>: the game's registries are generated here.</summary>
    Logic,

    /// <summary><c>&lt;CapsuleGameShell&gt;</c>: the game's entry point is generated here.</summary>
    Shell,

    /// <summary>Both roles, which CAP011 refuses.</summary>
    Conflict,
}

internal static class GeneratorRoles
{
    internal static GeneratorRole Read(AnalyzerConfigOptions options)
    {
        bool logic = Declares(options, MetadataNames.LogicRoleProperty);
        bool shell = Declares(options, MetadataNames.ShellRoleProperty);

        return logic && shell ? GeneratorRole.Conflict
            : logic ? GeneratorRole.Logic
            : shell ? GeneratorRole.Shell
            : GeneratorRole.None;
    }

    /// <summary>Whether the logic boundary applies: the logic role, alone or in conflict with the shell role.</summary>
    internal static bool DeclaresLogic(this GeneratorRole role) => role is GeneratorRole.Logic or GeneratorRole.Conflict;

    // Compared case-insensitively because MSBuild passes a boolean property through verbatim.
    private static bool Declares(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out string? value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}

// Refuses a project whose declared role contradicts itself or what it references.
internal static class RoleCheck
{
    internal static void Report(SourceProductionContext context, ProjectConfiguration project)
    {
        DiagnosticDescriptor? refusal = project switch
        {
            { Role: GeneratorRole.Conflict } => Diagnostics.ConflictingProjectRoles,
            { Role: GeneratorRole.Logic, ScenesReferenced: false } => Diagnostics.LogicRoleMissingScenes,
            { Role: GeneratorRole.Shell, RuntimeReferenced: false } => Diagnostics.ShellRoleMissingRuntime,
            _ => null,
        };

        if (refusal is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(refusal, Location.None));
        }
    }
}
