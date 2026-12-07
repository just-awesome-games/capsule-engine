using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Capsule.Generators;

// Each [Authorable] member is checked where it is declared, whether or not a class spawns it.
internal static class AuthorableCheck
{
    internal static AuthorableFault? Describe(GeneratorAttributeSyntaxContext marked) =>
        PropertySchema.FaultOf(marked.TargetSymbol, marked.SemanticModel.Compilation);

    // Syntax only. A positional record's parameter declares the property [property: Authorable] marks, and the
    // attribute lookup that finds a marked member never reaches a parameter.
    internal static bool MayMarkRecordProperty(TypeDeclarationSyntax declaration) =>
        declaration is RecordDeclarationSyntax { ParameterList: { } parameters } && parameters.Parameters.Any(MarksProperty);

    // The faults of the properties a positional record's marked parameters declare.
    internal static EquatableArray<AuthorableFault> DescribeRecord(TypeDeclarationSyntax declaration, INamedTypeSymbol record, Compilation compilation)
    {
        if (!MayMarkRecordProperty(declaration))
        {
            return default;
        }

        List<AuthorableFault> faults = [];
        foreach (ParameterSyntax parameter in ((RecordDeclarationSyntax)declaration).ParameterList!.Parameters)
        {
            if (MarksProperty(parameter)
                && record.GetMembers(parameter.Identifier.ValueText).OfType<IPropertySymbol>().FirstOrDefault() is { } property
                && property.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() == MetadataNames.AuthorableAttribute)
                && PropertySchema.FaultOf(property, compilation) is { } fault)
            {
                faults.Add(fault);
            }
        }

        return new([.. faults]);
    }

    private static bool MarksProperty(ParameterSyntax parameter) =>
        parameter.AttributeLists.Any(static list => list.Target?.Identifier.IsKind(SyntaxKind.PropertyKeyword) == true);

    internal static void Report(SourceProductionContext context, AuthorableFault fault) =>
        context.ReportDiagnostic(fault.Refusal is { } refusal
            ? Diagnostic.Create(Diagnostics.InvalidAuthorableMember, fault.At.Location(), fault.Member, refusal)
            : Diagnostic.Create(Diagnostics.DuplicateAuthorableKey, fault.At.Location(), fault.Member, fault.Key, fault.Clash));
}

// Writes CapsuleAuthorable.g.cs, which suppresses the advice to make a writable [Authorable] field readonly.
// AuthorableSuppressor explains why this is an attribute and not a suppressor. Entities/CapsuleAuthorable.sample.g.cs
// shows the file.
internal static class AuthorableSuppressionRenderer
{
    private const string FileName = "CapsuleAuthorable.g.cs";

    /// <summary>The documentation id of a writable instance [Authorable] field, or null for any other member.</summary>
    internal static string? Describe(GeneratorAttributeSyntaxContext marked) =>
        marked.TargetSymbol is IFieldSymbol { IsReadOnly: false, IsStatic: false } field
            ? field.GetDocumentationCommentId()
            : null;

    internal static void Emit(SourceProductionContext context, EquatableArray<string> fields)
    {
        if (fields.Items.Length > 0)
        {
            GeneratedFile.Add(context, FileName, Render(fields.Items));
        }
    }

    internal static string Render(ImmutableArray<string> fields) =>
        GeneratedFile.Header + string.Concat(fields.OrderBy(static id => id, StringComparer.Ordinal).Select(static id =>
            "[assembly: global::System.Diagnostics.CodeAnalysis.SuppressMessage(\"Style\", \"IDE0044\", "
            + $"Justification = \"A scene document placement writes this [Authorable] field.\", Scope = \"member\", Target = \"~{id}\")]\n"));
}
