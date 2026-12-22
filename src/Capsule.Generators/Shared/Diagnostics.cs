using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

// Every diagnostic the generator and the analyzers report, and the suppression the suppressor applies,
// sorted by ID. Each is an error, and each help link opens the docs page that explains its rule.
internal static class Diagnostics
{
    private const string ScenesCategory = "Capsule.Scenes";
    private const string ArchitectureCategory = "Capsule.Architecture";

    private const string ScenesPage = "scenes.md";
    private const string LogicBoundaryPage = "architecture.md#logic-boundary";
    private const string PersistencePage = "persistence.md";
    private const string SequencesPage = "animation.md#tweens-and-timers";

    private const string SegmentGrammar =
        "ASCII letters, digits, hyphens and underscores, starting with a letter";

    private const string KeyGrammar =
        "A key is one or more '/'-joined segments of ASCII letters, digits, hyphens and underscores, none of them a reserved Windows device name (nul, con, ...), and carries no extension";

    internal static readonly DiagnosticDescriptor NotAConcreteEntity = Rule(
        "CAP001", ScenesCategory, ScenesPage,
        "An entity with a [TypeKey] must be concrete",
        "'{0}' is marked [TypeKey] but is an entity class no document can construct. Make it a non-abstract, non-generic class, or drop the attribute");

    internal static readonly DiagnosticDescriptor MissingSpawnConstructor = Rule(
        "CAP002", ScenesCategory, ScenesPage,
        "An entity with a [TypeKey] must take its spawn data",
        "'{0}' is marked [TypeKey] but has no public constructor taking a Capsule.Scenes.EntitySpawn, with any other parameter optional");

    internal static readonly DiagnosticDescriptor DuplicateTypeKey = Rule(
        "CAP003", ScenesCategory, ScenesPage,
        "Two classes claim one type key",
        "'{0}' and '{1}' both claim type key '{2}'. Give one an explicit [TypeKey(\"key\")]");

    internal static readonly DiagnosticDescriptor BlankTypeKey = Rule(
        "CAP004", ScenesCategory, ScenesPage,
        "A type key cannot be blank",
        "'{0}' declares a blank [TypeKey]. Drop the attribute to claim the key its namespace names");

    internal static readonly DiagnosticDescriptor DuplicateSceneDocumentName = Rule(
        "CAP005", ScenesCategory, ScenesPage,
        "Two scenes are composed from one scene document",
        "'{0}' and '{1}' both derive scene document name '{2}'. Rename one so each document composes into one scene");

    internal static readonly DiagnosticDescriptor UnsafeSceneDocumentName = Rule(
        "CAP006", ScenesCategory, ScenesPage,
        "A scene document key must be a portable path",
        "'{0}' claims unsafe scene document key '{1}'. " + KeyGrammar);

    internal static readonly DiagnosticDescriptor TypeKeyRequiresContentConstructor = Rule(
        "CAP007", ScenesCategory, ScenesPage,
        "A concrete scene with a [TypeKey] must take its document",
        "'{0}' is marked [TypeKey], which names the document a concrete scene composes from, but has no public constructor taking Capsule.Scenes.SceneContent, with any other parameter optional. Add one, or drop the attribute");

    internal static readonly DiagnosticDescriptor InaccessibleRegisteredType = Rule(
        "CAP008", ScenesCategory, ScenesPage,
        "A registered type must be accessible to generated code",
        "'{0}' has a registry constructor but is private, protected, private protected, or file-local. Make it internal or public");

    internal static readonly DiagnosticDescriptor AmbiguousSceneConstructors = Rule(
        "CAP009", ScenesCategory, ScenesPage,
        "A scene must have one registry constructor shape",
        "'{0}' has both a public parameterless constructor and a public SceneContent constructor, or more than one a SceneContent alone can call. Keep one");

    internal static readonly DiagnosticDescriptor AmbiguousEntityConstructors = Rule(
        "CAP010", ScenesCategory, ScenesPage,
        "An entity must have one spawn constructor",
        "'{0}' has more than one constructor a Capsule.Scenes.EntitySpawn alone can call. Keep one, or make the other's next parameter required");

    internal static readonly DiagnosticDescriptor ConflictingProjectRoles = Rule(
        "CAP011", ScenesCategory, ScenesPage,
        "A project cannot be both game logic and shell",
        "This project's file declares both <CapsuleGameLogic> and <CapsuleGameShell>. Keep host-free game logic and the runtime shell in separate projects, each declaring one of the two");

    internal static readonly DiagnosticDescriptor LogicRoleMissingScenes = Rule(
        "CAP012", ScenesCategory, ScenesPage,
        "A game-logic project must reference Capsule.Scenes",
        "This project's file declares <CapsuleGameLogic> but Capsule.Scenes.Scene is unavailable. Reference Capsule.Scenes or drop the property");

    internal static readonly DiagnosticDescriptor ShellRoleMissingRuntime = Rule(
        "CAP013", ScenesCategory, ScenesPage,
        "A game-shell project must reference Capsule.Runtime",
        "This project's file declares <CapsuleGameShell> but Capsule.Runtime.CapsuleEngine is unavailable. Reference Capsule.Runtime or drop the property");

    internal static readonly DiagnosticDescriptor InvalidRegistryProvider = Rule(
        "CAP014", ScenesCategory, ScenesPage,
        "A generated registry provider is invalid",
        "Referenced assembly '{0}' carries invalid Capsule registry metadata. Rebuild it against the same Capsule version as the shell");

    internal static readonly DiagnosticDescriptor ShellRoleMissingLogic = Rule(
        "CAP015", ScenesCategory, ScenesPage,
        "A game-shell project must reference a game-logic assembly",
        "This project's file declares <CapsuleGameShell> but the project references no assembly declaring <CapsuleGameLogic>, and its entry point would name no scenes. Reference the game's logic project");

    internal static readonly DiagnosticDescriptor UnsafeTypeKey = Rule(
        "CAP019", ScenesCategory, ScenesPage,
        "A type key must be a portable key",
        "'{0}' claims unsafe type key '{1}'. " + KeyGrammar);

    internal static readonly DiagnosticDescriptor DuplicateInputDriverName = Rule(
        "CAP020", ScenesCategory, ScenesPage,
        "Two input drivers claim one name",
        "'{0}' and '{1}' are both named '{2}' on a command line, where --driver takes a class name. Rename one");

    internal static readonly DiagnosticDescriptor UnnameableSceneDocumentSegment = Rule(
        "CAP021", ScenesCategory, ScenesPage,
        "A scene document key must be nameable segment by segment",
        "'{0}' claims a scene document key whose segment '{1}' names nothing. Every segment of a key is " + SegmentGrammar);

    internal static readonly DiagnosticDescriptor SpawnNotPassedToBase = Rule(
        "CAP026", ScenesCategory, ScenesPage,
        "An entity must pass its spawn to its base constructor",
        "Entity '{0}' takes an EntitySpawn but does not pass it to its base constructor, which drops the authored rotation, zIndex, scrollFactor, scrollOffset, tint and unlit. Pass the spawn to base");

    internal static readonly DiagnosticDescriptor DocumentBaseSceneConflictsWithAClaim = Rule(
        "CAP027", ScenesCategory, ScenesPage,
        "A document cannot name a baseScene a class also claims",
        "Scene document '{0}' names baseScene '{1}', but '{2}' already claims that document. Drop the class's claim or the document's baseScene, leaving the document one base");

    internal static readonly DiagnosticDescriptor InvalidBaseScene = Rule(
        "CAP028", ScenesCategory, ScenesPage,
        "A baseScene must be an abstract Scene a derived type can construct",
        "'{0}' claims baseScene key '{1}', but is not a non-generic abstract Capsule.Scenes.Scene with one constructor a derived type can call with Capsule.Scenes.SceneContent alone. Make it one, or name another class");

    internal static readonly DiagnosticDescriptor UnclaimedSceneKey = Rule(
        "CAP030", ScenesCategory, ScenesPage,
        "A baseScene key must name a declared class",
        "Scene document '{0}' names {1} '{2}', which no class claims. Correct the key, or give the class it means that key");

    internal static readonly DiagnosticDescriptor DuplicateAuthorableKey = Rule(
        "CAP033", ScenesCategory, ScenesPage,
        "Two [Authorable] members take one key",
        "'{0}' takes the key '{1}', which the [Authorable] member '{2}' already takes. Rename one of them");

    internal static readonly DiagnosticDescriptor InvalidAuthorableMember = Rule(
        "CAP041", ScenesCategory, ScenesPage,
        "An [Authorable] member must be one a placement can set",
        "'{0}' {1}");

    internal static readonly DiagnosticDescriptor DuplicateScenePayloadName = Rule(
        "CAP042", ScenesCategory, ScenesPage,
        "Two scene payloads claim one name",
        "'{0}' and '{1}' are both named '{2}' on a command line, where --payload takes a class name. Rename one");

    internal static readonly DiagnosticDescriptor RuntimeBoundary = Rule(
        "CAP100", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot reference the runtime",
        "Game-logic assembly '{0}' references '{1}'. Runtime access belongs in the shell");

    internal static readonly DiagnosticDescriptor ExternalIo = Rule(
        "CAP102", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot perform external I/O",
        "'{0}' performs external I/O. {1}");

    internal static readonly DiagnosticDescriptor Concurrency = Rule(
        "CAP103", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot schedule ambient concurrency",
        "'{0}' schedules work outside the deterministic simulation. {1}");

    internal static readonly DiagnosticDescriptor AmbientTime = Rule(
        "CAP104", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot read ambient time",
        "'{0}' reads process or wall-clock time. Use the simulation time the step is given, reached from a scene, entity or component as StepContext.TotalSeconds or StepContext.DeltaSeconds");

    internal static readonly DiagnosticDescriptor AmbientRandom = Rule(
        "CAP105", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot use randomness outside the run's seeded source",
        "'{0}' is not reproducible across runs or runtime versions. Draw from the run's seeded source, reached from a scene, entity or component as Random");

    internal static readonly DiagnosticDescriptor InitOnlySaveDocumentProperty = Rule(
        "CAP106", ArchitectureCategory, PersistencePage,
        "Save document properties must be settable",
        "Save document property '{0}' is init-only. Declare it with set. An absent field in an older save would otherwise read as default, not as its initializer");

    internal static readonly DiagnosticDescriptor PlatformMath = Rule(
        "CAP107", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot call math whose result differs between machines",
        "'{0}' differs between machines. {1}");

    internal static readonly SuppressionDescriptor UnassignedAuthorableField = new(
        "CAP108", "CS0649", "A scene document placement writes this [Authorable] field.");

    internal static readonly DiagnosticDescriptor Reflection = Rule(
        "CAP109", ArchitectureCategory, LogicBoundaryPage,
        "Game logic cannot use reflection, which NativeAOT trims and deterministic logic cannot rely on",
        "'{0}' uses reflection. NativeAOT trims the metadata it reads, and its results can change from one build of the logic to the next. Use nameof for a name, a virtual or abstract member for behaviour, or a type pattern to test a type");

    internal static readonly DiagnosticDescriptor NeverCalledLifecycleMethod = Rule(
        "CAP110", ArchitectureCategory, LogicBoundaryPage,
        "Capsule never calls a method by this name",
        "'{0}' is never called. {1}");

    internal static readonly DiagnosticDescriptor UnboundSequence = Rule(
        "CAP111", ScenesCategory, SequencesPage,
        "An entity or component makes its sequences with CreateSequence",
        "'{0}' creates a sequence with new, which nothing stops as it leaves the scene. Call CreateSequence(), which stops it then");

    private static DiagnosticDescriptor Rule(string id, string category, string page, string title, string message) =>
        new(
            id, title, message, category, DiagnosticSeverity.Error, true, null,
            "https://github.com/just-awesome-games/capsule-engine/blob/main/docs/" + page);
}
