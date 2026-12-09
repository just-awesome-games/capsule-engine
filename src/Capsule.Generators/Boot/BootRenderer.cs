using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

// Writes CapsuleBoot.g.cs, a shell's entry point. Boot/CapsuleBoot.sample.g.cs shows the file.
internal static class BootRenderer
{
    private const string FileName = "CapsuleBoot.g.cs";

    // A statement's indent inside the entry point's methods.
    private const string Statement = "            ";

    internal static void Emit(SourceProductionContext context, BootPlan plan)
    {
        GeneratedFile.Report(context, plan.Diagnostics);

        if (plan.Generates)
        {
            GeneratedFile.Add(context, FileName, Render(plan));
        }
    }

    internal static string Render(BootPlan plan)
    {
        string createScenes = RegistryProviderRenderer.SceneRegistryBody(plan.Providers.Items.Select(static provider => provider.QualifiedName), Statement);
        string addDrivers = string.Concat(plan.Providers.Items.Select(static provider => $"{Statement}{provider.QualifiedName}.AddDrivers(drivers);\n"))
            + string.Concat(plan.Drivers.Items.Select(static driver => $"{Statement}drivers.Add({NamedClassRenderer.Registration(driver, NamedRegistry.InputDrivers)});\n"));
        string addPayloads = string.Concat(plan.Providers.Items.Select(static provider => $"{Statement}{provider.QualifiedName}.AddPayloads(payloads);\n"))
            + string.Concat(plan.Payloads.Items.Select(static payload => $"{Statement}payloads.Add({NamedClassRenderer.Registration(payload, NamedRegistry.ScenePayloads)});\n"));
        string addShaders = string.Concat(plan.Providers.Items.Select(static provider => $"{Statement}{provider.QualifiedName}.AddShaders(shaders);\n"));
        string strings = plan.PassesStrings ? ", global::Capsule.Generated.CapsuleStrings.Table" : "";

        return GeneratedFile.Write([], $$"""
                /// <summary>This game's entry point.</summary>
                /// <remarks>Generated code. Do not edit.</remarks>
                {{GeneratedFile.ExcludeFromCodeCoverage}}
                public static class CapsuleBoot
                {
                    private static global::Capsule.Scenes.SceneRegistry Scenes { get; } = CreateScenes();

                    private static {{NamedRegistry.InputDrivers.Registry}} Drivers { get; } = CreateDrivers();

                    private static {{NamedRegistry.ScenePayloads.Registry}} Payloads { get; } = CreatePayloads();

                    private static global::Capsule.Rendering.Shader[] Shaders { get; } = CreateShaders();

                    /// <summary>Begins the engine's configuration with every registry this game generates.</summary>
                    /// <param name="gameName">The game's display name. It titles the window, and its slug names the local folder that holds the saves and the crash log.</param>
                    public static global::Capsule.Runtime.EngineBuilder Configure(string gameName) =>
                        global::Capsule.Runtime.CapsuleEngine.Configure(gameName, Scenes, Drivers, Payloads{{strings}}, shaders: Shaders);

                    private static global::Capsule.Scenes.SceneRegistry CreateScenes()
                    {
            {{createScenes}}        }

                    private static {{NamedRegistry.InputDrivers.Registry}} CreateDrivers()
                    {
                        var drivers = new global::System.Collections.Generic.List<{{NamedRegistry.InputDrivers.Registration}}>();
            {{addDrivers}}            return new {{NamedRegistry.InputDrivers.Registry}}(drivers);
                    }

                    private static {{NamedRegistry.ScenePayloads.Registry}} CreatePayloads()
                    {
                        var payloads = new global::System.Collections.Generic.List<{{NamedRegistry.ScenePayloads.Registration}}>();
            {{addPayloads}}            return new {{NamedRegistry.ScenePayloads.Registry}}(payloads);
                    }

                    private static global::Capsule.Rendering.Shader[] CreateShaders()
                    {
                        var shaders = new global::System.Collections.Generic.List<global::Capsule.Rendering.Shader>();
            {{addShaders}}            return shaders.ToArray();
                    }
                }
            """);
    }
}

// Writes CapsuleRegistryProvider.g.cs, the class a logic assembly's registries are reached through from the
// shell's CapsuleBoot. Boot/CapsuleRegistryProvider.sample.g.cs shows the file.
internal static class RegistryProviderRenderer
{
    private const string FileName = "CapsuleRegistryProvider.g.cs";

    /// <param name="input">The provider class's name, or null in any assembly but a logic assembly, and whether the asset build listed any shader.</param>
    internal static void Emit(SourceProductionContext context, (string? ProviderName, bool ShipsShaders) input)
    {
        if (input.ProviderName is { } providerName)
        {
            GeneratedFile.Add(context, FileName, Render(providerName, input.ShipsShaders));
        }
    }

    // The body of every method building a scene registry, from each provider's AddScenes. CapsuleBoot passes every
    // referenced logic assembly's provider. CapsuleScenes passes its own and builds the same registry.
    internal static string SceneRegistryBody(IEnumerable<string> providers, string indent) =>
        $"{indent}var scenes = new global::Capsule.Scenes.SceneRegistryBuilder();\n"
        + string.Concat(providers.Select(provider => $"{indent}{provider}.AddScenes(scenes);\n"))
        + $"{indent}return scenes.Build();\n";

    // The provider an assembly is reached through, plus the two attributes a shell reads its registry metadata
    // from and the one the asset build reads its tile-map keys from. Only generated code calls these members.
    internal static string Render(string providerName, bool shipsShaders) => GeneratedFile.Write(
        [$"[assembly: global::Capsule.Generated.CapsuleGeneratedRegistryProviderAttribute(typeof(global::Capsule.Generated.{providerName}))]"],
        $$"""
            [global::System.AttributeUsage(global::System.AttributeTargets.Assembly, AllowMultiple = false)]
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal sealed class CapsuleGeneratedRegistryProviderAttribute : global::System.Attribute
            {
                public global::System.Type ProviderType { get; }
                public CapsuleGeneratedRegistryProviderAttribute(global::System.Type providerType) => ProviderType = providerType;
            }

            [global::System.AttributeUsage(global::System.AttributeTargets.Assembly, AllowMultiple = true)]
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal sealed class CapsuleGeneratedRegistryClaimAttribute : global::System.Attribute
            {
                public int Kind { get; }
                public string Key { get; }
                public global::System.Type DeclaringType { get; }
                public CapsuleGeneratedRegistryClaimAttribute(int kind, string key, global::System.Type declaringType)
                {
                    Kind = kind;
                    Key = key;
                    DeclaringType = declaringType;
                }
            }

            [global::System.AttributeUsage(global::System.AttributeTargets.Assembly, AllowMultiple = true)]
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            internal sealed class CapsuleGeneratedTileMapAttribute : global::System.Attribute
            {
                public string Key { get; }
                public CapsuleGeneratedTileMapAttribute(string key) => Key = key;
            }

            /// <summary>This assembly's registries, read by the shell's generated <c>CapsuleBoot</c> and by <c>CapsuleScenes.Registry</c>.</summary>
            /// <remarks>Generated code. Do not edit.</remarks>
            [global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]
            {{GeneratedFile.ExcludeFromCodeCoverage}}
            public static class {{providerName}}
            {
                [global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]
                public static void AddScenes(global::Capsule.Scenes.SceneRegistryBuilder scenes)
                {
                    global::System.ArgumentNullException.ThrowIfNull(scenes);
                    scenes.AddEntities(typeof(global::Capsule.Generated.CapsuleEntities).Assembly, global::Capsule.Generated.CapsuleEntities.Registrations);
                    scenes.AddScenes(global::Capsule.Generated.CapsuleScenes.Registrations);
                    scenes.AddAppliers(global::Capsule.Generated.CapsuleScenes.Appliers);
                }

                [global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]
                public static void AddDrivers(global::System.Collections.Generic.List<{{NamedRegistry.InputDrivers.Registration}}> registrations)
                {
                    global::System.ArgumentNullException.ThrowIfNull(registrations);
                    registrations.AddRange(global::Capsule.Generated.CapsuleInputDrivers.Registrations);
                }

                [global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]
                public static void AddPayloads(global::System.Collections.Generic.List<{{NamedRegistry.ScenePayloads.Registration}}> registrations)
                {
                    global::System.ArgumentNullException.ThrowIfNull(registrations);
                    registrations.AddRange(global::Capsule.Generated.CapsuleScenePayloads.Registrations);
                }

                [global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]
                public static void AddShaders(global::System.Collections.Generic.List<global::Capsule.Rendering.Shader> shaders)
                {
                    global::System.ArgumentNullException.ThrowIfNull(shaders);{{(shipsShaders ? "\n            shaders.AddRange(global::Capsule.Generated.CapsuleShaders.All);" : "")}}
                }
            }
        """);
}
