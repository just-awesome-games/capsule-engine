using System.Collections.Immutable;
using Capsule.Animation;
using Capsule.Generators;
using Capsule.Scenes;
using Microsoft.CodeAnalysis;
using static Capsule.Tests.Generators.GameBoundaryFixtures;

namespace Capsule.Tests.Generators;

public sealed class SequenceOwnerAnalyzerTests
{
    private const string Usings = "using System.Numerics; using Capsule.Animation; using Capsule.Scenes;\n";

    private static readonly ImmutableArray<MetadataReference> Engine =
    [
        MetadataReference.CreateFromFile(typeof(Scene).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Sequence).Assembly.Location),
    ];

    // Wherever an entity or component writes it: a field, a property, a constructor.
    [Theory]
    [InlineData("public sealed class Avatar() : Entity(Vector2.Zero) { private readonly Sequence _beats = new(); }", "Avatar")]
    [InlineData("public class Avatar() : Entity(Vector2.Zero) { protected Sequence Beats { get; } = new Sequence(); }", "Avatar")]
    [InlineData("public sealed class Chase : Component { private readonly Sequence _beats; public Chase() => _beats = new(); }", "Chase")]
    public async Task ASequenceAnEntityOrComponentMakesWithNew_IsReported(string source, string owner)
    {
        ImmutableArray<Diagnostic> diagnostics = await Analyze(Usings + source, logic: true, extraReferences: Engine, analyzer: new SequenceOwnerAnalyzer());

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("CAP111", diagnostic.Id);
        Assert.StartsWith($"'{owner}' creates a sequence with new", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    // A scene and a plain class stop their own, and CreateSequence binds.
    [Theory]
    [InlineData("public sealed class Avatar : Entity { private readonly Sequence _beats; public Avatar() : base(Vector2.Zero) => _beats = CreateSequence(); }")]
    [InlineData("public sealed class North : Scene { private readonly Sequence _beats = new(); }")]
    [InlineData("public sealed class Stun { private readonly Sequence _beats = new(); }")]
    public async Task ABoundSequenceOrOneASceneOrPlainClassMakes_IsSilent(string source)
    {
        ImmutableArray<Diagnostic> diagnostics = await Analyze(Usings + source, logic: true, extraReferences: Engine, analyzer: new SequenceOwnerAnalyzer());

        Assert.Empty(diagnostics);
    }
}
