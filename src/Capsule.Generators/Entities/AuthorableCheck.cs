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
