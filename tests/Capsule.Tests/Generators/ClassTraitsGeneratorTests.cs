using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Capsule.Scenes;
using Microsoft.CodeAnalysis;

namespace Capsule.Tests.Generators;

// What CapsuleClassTraits.g.cs records for each entity and component class, in a project of any role.
public sealed class ClassTraitsGeneratorTests
{
    private const string Source = """
        using Capsule;
        using Capsule.Scenes;

        namespace Game
        {
            public sealed class Door(EntitySpawn spawn) : Entity(spawn);

            public abstract class Walker(EntitySpawn spawn) : Entity(spawn)
            {
                protected override void OnStep(in StepContext context)
                {
                }
            }

            public sealed class Guard(EntitySpawn spawn) : Walker(spawn);

            public sealed class Box<T>(EntitySpawn spawn) : Entity(spawn)
            {
                protected override void OnLateStep(in StepContext context)
                {
                }
            }

            public sealed class Overloaded(EntitySpawn spawn) : Entity(spawn)
            {
                protected override void OnStep(in StepContext context)
                {
                }

                private void OnStep<T>(in StepContext context)
                {
                }

                private void OnLateStep<T>(in StepContext context)
                {
                }
            }

            public class Hider(EntitySpawn spawn) : Entity(spawn)
            {
                protected new virtual void OnStep(in StepContext context)
                {
                }
            }

            public sealed class Hidden(EntitySpawn spawn) : Hider(spawn)
            {
                protected override void OnStep(in StepContext context)
                {
                }
            }

            public static class Outer
            {
                private sealed class Inner : Component
                {
                    protected override void OnLateStep(in StepContext context)
                    {
                    }
                }

                internal static System.Type Type => typeof(Inner);
            }

            public static class Files
            {
                public static System.Type Type => typeof(Local);
            }

            file sealed class Local : Component
            {
                protected override void OnStep(in StepContext context)
                {
                }
            }
        }

        namespace @event
        {
            using Capsule;
            using Capsule.Scenes;

            public static class Holder
            {
                public static System.Type Type => typeof(Hidden);

                private sealed class Hidden : Component
                {
                    protected override void OnLateStep(in StepContext context)
                    {
                    }
                }
            }
        }
        """;

    // A project of no role, as the engine's own assemblies are.
    private static readonly Lazy<Compilation> Compiled = new(() =>
    {
        (ImmutableArray<Diagnostic> diagnostics, Compilation updated) = GeneratorHarness.CompileWithRoles(Source, logic: false, shell: false);
        Assert.Empty(GeneratorHarness.Errors(diagnostics));
        Assert.Empty(GeneratorHarness.Errors(updated.GetDiagnostics()));

        return updated;
    });

    // Every concrete class is recorded, its hooks read through abstract bases. An overload beside the hook or in its
    // place, or a method hiding it, is not the hook. An abstract class is never built.
    [Fact]
    public void EachConcreteClass_IsRecordedWithTheHooksItOverrides()
    {
        string emitted = GeneratorHarness.Emitted(Compiled.Value, "CapsuleClassTraits.g.cs");

        Assert.Contains("Register(typeof(global::Game.Door), 0); // none", emitted, StringComparison.Ordinal);
        Assert.Contains("Register(typeof(global::Game.Guard), 1); // OnStep", emitted, StringComparison.Ordinal);
        Assert.Contains("Register(typeof(global::Game.Box<>), 2); // OnLateStep", emitted, StringComparison.Ordinal);
        Assert.Contains("Register(typeof(global::Game.Overloaded), 1); // OnStep", emitted, StringComparison.Ordinal);
        Assert.Contains("Register(typeof(global::Game.Hidden), 0); // none", emitted, StringComparison.Ordinal);
        Assert.Contains("Register(typeof(global::Game.Outer).GetNestedType(\"Inner\", ", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("Game.Walker)", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("Local", emitted, StringComparison.Ordinal);
    }

    // A private class is found through the class holding it as the assembly loads, under an escaped namespace too. A
    // file-local class goes unrecorded and steps in both walks.
    [Fact]
    public void PrivateClasses_AreRecordedAsTheAssemblyLoads()
    {
        Assembly game = GeneratorHarness.Loaded(Compiled.Value);
        RuntimeHelpers.RunModuleConstructor(game.ManifestModule.ModuleHandle);

        Assert.Equal(StepWalks.Late, ClassTraits.Walks(Type(game, "Game.Outer")));
        Assert.Equal(StepWalks.Step | StepWalks.Late, ClassTraits.Walks(Type(game, "Game.Files")));
        Assert.Equal(StepWalks.Late, ClassTraits.Walks(Type(game, "event.Holder")));
        Assert.Equal(StepWalks.Late, ClassTraits.Walks(game.GetType("Game.Box`1")!.MakeGenericType(typeof(int))));
        Assert.Equal(StepWalks.None, ClassTraits.Walks(game.GetType("Game.Door")!));
    }

    private static Type Type(Assembly game, string holder) =>
        (Type)game.GetType(holder)!.GetProperty("Type", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
}
