using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Capsule.Generators;

// An entity or component that makes a sequence with new must stop it by hand as it leaves the scene, and
// CreateSequence does that. A scene owns its sequences for its whole life, and a plain class's owner stops
// its own. Neither is reported.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SequenceOwnerAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.UnboundSequence];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(Start);
    }

    private static void Start(CompilationStartAnalysisContext context)
    {
        Compilation compilation = context.Compilation;
        if (!GeneratorRoles.Read(context.Options.AnalyzerConfigOptionsProvider.GlobalOptions).DeclaresLogic()
            || compilation.GetTypeByMetadataName(MetadataNames.Sequence) is not { } sequence)
        {
            return;
        }

        INamedTypeSymbol[] owners =
        [
            .. new[] { compilation.GetTypeByMetadataName(MetadataNames.Entity), compilation.GetTypeByMetadataName(MetadataNames.Component) }
                .OfType<INamedTypeSymbol>(),
        ];

        context.RegisterOperationAction(
            operationContext =>
            {
                IObjectCreationOperation creation = (IObjectCreationOperation)operationContext.Operation;
                if (SymbolEqualityComparer.Default.Equals(creation.Type, sequence)
                    && operationContext.ContainingSymbol.ContainingType is { } type
                    && owners.Any(owner => SymbolShape.Inherits(type, owner)))
                {
                    operationContext.ReportDiagnostic(
                        Diagnostic.Create(Diagnostics.UnboundSequence, creation.Syntax.GetLocation(), type.Name));
                }
            },
            OperationKind.ObjectCreation);
    }
}
