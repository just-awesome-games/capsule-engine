using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Capsule.Generators;

// Reads which CapsuleAssets members one declaration of a scene, entity or component class reads, by symbol. A
// nested class is read on its own declaration, and the scan stops at it.
internal static class PreloadDescriber
{
    // Syntax only, on every class declaration at every keystroke. A partial part with no base list may still belong
    // to a class that derives Entity, Component or Scene, and its reads count.
    internal static bool MayRead(SyntaxNode node) =>
        node is ClassDeclarationSyntax declaration
        && (declaration.BaseList is not null || declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    // Binding every member access on every keystroke would cost the edit loop. A name filter drops every identifier
    // that cannot start a read of CapsuleAssets, and only the rest are bound. A class generated code cannot name
    // declares by hand and is passed over, as is one marked ManualPreloads.
    internal static PreloadModel? Describe(INamedTypeSymbol type, ClassDeclarationSyntax declaration, SemanticModel semantic, CancellationToken cancellation)
    {
        Compilation compilation = semantic.Compilation;
        if (!(SymbolShape.DerivesFrom(type, compilation, MetadataNames.Entity)
                || SymbolShape.DerivesFrom(type, compilation, MetadataNames.Component)
                || SymbolShape.DerivesFrom(type, compilation, MetadataNames.Scene))
            || !SymbolShape.IsAccessibleFromGeneratedCode(type)
            || SymbolShape.Attribute(type, compilation, MetadataNames.ManualPreloadsAttribute) is not null)
        {
            return null;
        }

        HashSet<string> names = StartingNames(semantic, declaration.SpanStart, cancellation);
        ClassScope scope = new(declaration);
        List<string> reads = [];
        foreach (SyntaxNode node in declaration.DescendantNodes(child => child == declaration || child is not BaseTypeDeclarationSyntax))
        {
            if (node is IdentifierNameSyntax identifier
                && names.Contains(identifier.Identifier.ValueText)
                && Read(semantic, identifier, scope, cancellation) is { } read
                && !reads.Contains(read))
            {
                reads.Add(read);
            }
        }

        return reads.Count == 0 ? null : new PreloadModel(SymbolShape.TypeOfName(type), new([.. reads]));
    }

    // Every name a read of CapsuleAssets can start with where the class is declared: CapsuleAssets itself, each alias
    // of a class under it, and each member a using static of a class under it brings into scope. The import scopes
    // hold the file's usings, those of each enclosing namespace and the project's global usings.
    private static HashSet<string> StartingNames(SemanticModel semantic, int position, CancellationToken cancellation)
    {
        HashSet<string> names = new(StringComparer.Ordinal) { "CapsuleAssets" };
        foreach (IImportScope scope in semantic.GetImportScopes(position, cancellation))
        {
            foreach (IAliasSymbol alias in scope.Aliases)
            {
                if (alias.Target is INamedTypeSymbol target && UnderAssets(target))
                {
                    names.Add(alias.Name);
                }
            }

            foreach (ImportedNamespaceOrType import in scope.Imports)
            {
                if (import.NamespaceOrType is INamedTypeSymbol imported && UnderAssets(imported))
                {
                    foreach (ISymbol member in imported.GetMembers())
                    {
                        if (member is IPropertySymbol or IFieldSymbol or INamedTypeSymbol)
                        {
                            names.Add(member.Name);
                        }
                    }
                }
            }
        }

        return names;
    }

    // The member a read starting at the identifier reaches, fully qualified, or null when it reaches no preloaded
    // member. The read climbs the access chain from the identifier while each step is a class.
    private static string? Read(SemanticModel semantic, IdentifierNameSyntax identifier, ClassScope scope, CancellationToken cancellation)
    {
        SyntaxNode current = identifier.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == identifier => access,
            QualifiedNameSyntax qualified when qualified.Right == identifier => qualified,
            _ => identifier,
        };

        if (InNameOf(semantic, current, cancellation))
        {
            return null;
        }

        // Bound in place, an access binds the whole member around it and runs that member's nullable analysis, which
        // no read needs. Bound alone in the class body, it binds to the same symbol when its first name is looked up
        // as a simple name and is not one a member's own scope declares.
        int? position = scope.Body is not null && StartsInClassScope(semantic, current, scope) ? scope.Body : null;
        ISymbol? symbol = Bound(semantic, current, position, cancellation);
        while (symbol is INamedTypeSymbol type)
        {
            SyntaxNode? next = current.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Expression == current => access,
                QualifiedNameSyntax qualified when qualified.Left == current => qualified,
                _ => null,
            };

            if (next is null)
            {
                return null;
            }

            current = next;
            symbol = Bound(semantic, current, position, cancellation);
        }

        ITypeSymbol? read = symbol switch
        {
            IPropertySymbol { IsStatic: true } property => property.Type,
            IFieldSymbol { IsStatic: true } field => field.Type,
            _ => null,
        };

        return read is not null && Preloaded(semantic.Compilation, symbol!.ContainingType, read)
            ? SymbolShape.QualifiedName(symbol.ContainingType) + "." + CodeText.Identifier(symbol.Name)
            : null;
    }

    // What the access names: bound alone at the position, or in place when there is none.
    private static ISymbol? Bound(SemanticModel semantic, SyntaxNode access, int? position, CancellationToken cancellation)
    {
        if (position is not { } at)
        {
            return semantic.GetSymbolInfo(access, cancellation).Symbol;
        }

        cancellation.ThrowIfCancellationRequested();

        return semantic.GetSpeculativeSymbolInfo(at, (ExpressionSyntax)access, SpeculativeBindingOption.BindAsExpression).Symbol;
    }

    // Whether the access starts at a name the class body sees as the access does: a namespace, an alias, or a type or
    // member that a namespace or type declares. A local, a parameter, a local function or a method's type parameter
    // is declared inside a member and is not. An access that starts at anything but a name, such as this or a call,
    // is bound in place. Only a name the class declares somewhere is looked up, because a lookup inside a lambda
    // binds the lambda.
    private static bool StartsInClassScope(SemanticModel semantic, SyntaxNode access, ClassScope scope)
    {
        if (!LookedUpByName(access))
        {
            return false;
        }

        SyntaxNode start = access;
        while (start is MemberAccessExpressionSyntax member)
        {
            start = member.Expression;
        }

        if (start is AliasQualifiedNameSyntax)
        {
            return true;
        }

        if (start is not IdentifierNameSyntax { Parent: not (MemberBindingExpressionSyntax or AliasQualifiedNameSyntax) } name)
        {
            return false;
        }

        if (!scope.MayDeclare(name.Identifier.ValueText))
        {
            return true;
        }

        ImmutableArray<ISymbol> found = semantic.LookupSymbols(name.SpanStart, name: name.Identifier.ValueText);

        return found.Length > 0
            && (found[0] is INamespaceSymbol or IAliasSymbol || found[0].ContainingSymbol is INamespaceOrTypeSymbol);
    }

    // Whether the chain of member accesses holding the access is an expression whose first name is looked up as a
    // simple name. A type, an initializer's member, a named argument, an anonymous type's member, a pattern's
    // property and a goto's label are each looked up another way.
    private static bool LookedUpByName(SyntaxNode access)
    {
        SyntaxNode top = access;
        while (top.Parent is MemberAccessExpressionSyntax member && member.Expression == top)
        {
            top = member;
        }

        if (top is not ExpressionSyntax expression || SyntaxFacts.IsInNamespaceOrTypeContext(expression))
        {
            return false;
        }

        return top.Parent switch
        {
            NameColonSyntax or NameEqualsSyntax or ExpressionColonSyntax => false,
            GotoStatementSyntax jump => !jump.IsKind(SyntaxKind.GotoStatement),
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax initializer } assignment =>
                assignment.Left != top
                || !(initializer.IsKind(SyntaxKind.ObjectInitializerExpression) || initializer.IsKind(SyntaxKind.WithInitializerExpression)),
            _ => true,
        };
    }

    // Where a class's reads bind, and the names it may declare inside a member.
    private sealed class ClassScope(ClassDeclarationSyntax declaration)
    {
        private HashSet<string>? _declared;

        // The position just inside the class's braces, or null for a class declared without them.
        internal int? Body { get; } =
            declaration.OpenBraceToken.IsKind(SyntaxKind.OpenBraceToken) ? declaration.OpenBraceToken.Span.End : null;

        // Whether the class declares the name anywhere, or a member declares it without spelling it, as an
        // accessor's value and field are. Every declaration spells its name as an identifier outside a name
        // reference, and the check needs no list of the forms that declare.
        internal bool MayDeclare(string name)
        {
            if (_declared is null)
            {
                _declared = new(StringComparer.Ordinal) { "value", "field" };
                foreach (SyntaxToken token in declaration.DescendantTokens())
                {
                    if (token.IsKind(SyntaxKind.IdentifierToken) && token.Parent is not SimpleNameSyntax)
                    {
                        _declared.Add(token.ValueText);
                    }
                }
            }

            return _declared.Contains(name);
        }
    }

    // Only this assembly's tree is recorded. A referenced logic assembly holds a tree of the same name, which
    // generated code could name only through an extern alias, and a class reading that one declares it by hand.
    private static bool Preloaded(Compilation compilation, INamedTypeSymbol owner, ITypeSymbol type) =>
        UnderAssets(owner)
        && SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, compilation.Assembly)
        && Array.IndexOf(MetadataNames.PreloadedAssetTypes, SymbolShape.QualifiedName(type)) >= 0;

    // Whether the class is CapsuleAssets or nested in it.
    private static bool UnderAssets(INamedTypeSymbol type)
    {
        INamedTypeSymbol outermost = type;
        while (outermost.ContainingType is { } containing)
        {
            outermost = containing;
        }

        return outermost.ToDisplayString() == MetadataNames.CapsuleAssets;
    }

    private static bool InNameOf(SemanticModel semantic, SyntaxNode node, CancellationToken cancellation)
    {
        foreach (InvocationExpressionSyntax invocation in node.Ancestors().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
                && semantic.GetOperation(invocation, cancellation) is INameOfOperation)
            {
                return true;
            }
        }

        return false;
    }
}
