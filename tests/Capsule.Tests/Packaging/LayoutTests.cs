using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Tests.Packaging;

// How the repo lays out its code: using order, member order in every type, and the size of a test file.
public sealed class LayoutTests
{
    // Every C# file the repo authors, by its path from the root, parsed once.
    private static readonly Lazy<(string Path, CompilationUnitSyntax Unit)[]> Sources = new(static () =>
    {
        string root = ProseTests.RepositoryRoot();

        return
        [
            .. new[] { "src", "samples", "tests" }.SelectMany(folder => ProseTests.Files(Path.Combine(root, folder)))
                .Where(static path => path.EndsWith(".cs", StringComparison.Ordinal))
                .Select(path => (Path.GetRelativePath(root, path), CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetCompilationUnitRoot())),
        ];
    });

    // dotnet format sorts using directives too, but only from a loaded solution, which costs a commit over
    // twenty seconds.
    [Fact]
    public void NoUsingDirective_StandsOutOfOrder()
    {
        List<string> broken = [];
        foreach ((string path, CompilationUnitSyntax unit) in Sources.Value)
        {
            if (!unit.Usings.SequenceEqual(unit.Usings.OrderBy(UsingGroup).ThenBy(static directive => (directive.Alias?.Name ?? directive.NamespaceOrType).ToString(), StringComparer.OrdinalIgnoreCase)))
            {
                broken.Add(path);
            }
        }

        Assert.True(broken.Count == 0, $"Using directives stand in the order dotnet format sorts them into: System namespaces, other namespaces, static usings, then aliases, each by name. Run dotnet format on each of these:{Environment.NewLine}{string.Join(Environment.NewLine, broken)}");
    }

    [Fact]
    public void NoType_DeclaresStateAfterAConstructor()
    {
        List<string> broken = [];
        foreach ((string path, CompilationUnitSyntax unit) in Sources.Value)
        {
            foreach (TypeDeclarationSyntax type in unit.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                bool constructed = false;
                foreach (MemberDeclarationSyntax member in type.Members)
                {
                    constructed |= member is ConstructorDeclarationSyntax;
                    if (constructed && IsState(member))
                    {
                        int line = member.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        broken.Add($"{path}:{line}");
                    }
                }
            }
        }

        Assert.True(broken.Count == 0, $"A type declares its state first: constants, static fields, fields and state-holding properties, then its constructors, then every other member. These members hold state but follow a constructor. Move each above the type's first constructor:{Environment.NewLine}{string.Join(Environment.NewLine, broken)}");
    }

    [Fact]
    public void NoTestFile_RunsPast400Lines()
    {
        string root = ProseTests.RepositoryRoot();
        string[] suites = [Path.Combine(root, "tests", "Capsule.Tests"), Path.Combine(root, "samples", "MinimalGame", "tests")];
        List<string> broken =
        [
            .. suites.SelectMany(ProseTests.Files)
                .Where(static path => path.EndsWith(".cs", StringComparison.Ordinal) && File.ReadLines(path).Count() > 400)
                .Select(path => Path.GetRelativePath(root, path)),
        ];

        Assert.True(broken.Count == 0, $"A test file stays under 400 lines. Split each of these by subject:{Environment.NewLine}{string.Join(Environment.NewLine, broken)}");
    }

    private static int UsingGroup(UsingDirectiveSyntax directive) =>
        directive.Alias is not null ? 3
        : !directive.StaticKeyword.IsKind(SyntaxKind.None) ? 2
        : directive.NamespaceOrType.ToString().Split('.')[0] == "System" ? 0 : 1;

    // A field, an event field, an auto-property, or a property whose accessors use its backing field.
    private static bool IsState(MemberDeclarationSyntax member) => member switch
    {
        BaseFieldDeclarationSyntax => true,
        PropertyDeclarationSyntax property =>
            (property.AccessorList is { } accessors
                && accessors.Accessors.All(static accessor => accessor.Body is null && accessor.ExpressionBody is null))
            || ((SyntaxNode?)property.AccessorList ?? property.ExpressionBody)?.DescendantTokens().Any(static token => token.Text == "field") == true,
        _ => false,
    };
}
