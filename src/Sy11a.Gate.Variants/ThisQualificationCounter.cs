using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts instance member references written with a <c>this.</c> qualifier
/// versus without (family <c>this-qualification</c>, no rule id: the proposal
/// turns the result into the <c>dotnet_style_qualification_for_field</c>,
/// <c>_property</c>, <c>_method</c> and <c>_event</c> options). Syntax only:
/// counts the sites it can tell apart by syntax and skips the rest, e.g.
/// sites shadowed by a parameter or local, <c>this.</c> before an operator
/// parameter name, names in type-only or initializer-name positions, and
/// <c>nameof</c> arguments. A <c>this.</c> site counts only when the same
/// name would also count as a <c>none</c> site without the qualifier, so
/// both sides share one test; shadowing locals include <c>catch</c>
/// identifiers and query range variables.
/// </summary>
public sealed class ThisQualificationCounter : VariantCounter
{
    private const string NoneVariant = "none";

    private const string ThisVariant = "this";

    private static readonly ConditionalWeakTable<TypeDeclarationSyntax, HashSet<string>> _instanceMembers = [];

    private static readonly ConditionalWeakTable<SyntaxNode, HashSet<string>> _bodyLocals = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ThisQualificationCounter"/> class.
    /// </summary>
    public ThisQualificationCounter()
        : base("this-qualification", [], [NoneVariant, ThisVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        VariantSite? site = node switch
        {
            MemberAccessExpressionSyntax memberAccess when memberAccess.Expression is ThisExpressionSyntax
                => GetThisSite(memberAccess),
            IdentifierNameSyntax identifier => GetNoneSite(identifier),
            _ => null,
        };
        if (site is null)
        {
            return [];
        }

        return [site.Value];
    }

    private static VariantSite? GetThisSite(MemberAccessExpressionSyntax memberAccess)
    {
        if (memberAccess.Name is not IdentifierNameSyntax nameIdentifier)
        {
            return null;
        }

        // The cached member lookup comes first inside IsCountableMemberName;
        // the nameof walk runs only for a name that is a member at all.
        string name = nameIdentifier.Identifier.Text;
        if (!IsCountableMemberName(name, memberAccess) || IsInsideNameof(memberAccess))
        {
            return null;
        }

        return new VariantSite(ThisVariant, memberAccess.Span);
    }

    private static VariantSite? GetNoneSite(IdentifierNameSyntax identifier)
    {
        if (identifier.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == identifier)
        {
            return null;
        }

        if (identifier.Parent is MemberBindingExpressionSyntax memberBinding && memberBinding.Name == identifier)
        {
            return null;
        }

        if (identifier.Parent is QualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax || IsLeftOfExtendedPropertyPattern(identifier))
        {
            return null;
        }

        if (!IsCountableMemberName(identifier.Identifier.Text, identifier) || IsSkippedByContext(identifier))
        {
            return null;
        }

        return new VariantSite(NoneVariant, identifier.Span);
    }

    // `x is { A.B: 1 }`: the `A` there names a member of the matched
    // value, not of `this`, so it is no site.
    private static bool IsLeftOfExtendedPropertyPattern(IdentifierNameSyntax identifier)
    {
        SyntaxNode? current = identifier.Parent;
        while (current is MemberAccessExpressionSyntax)
        {
            current = current.Parent;
        }

        return current is ExpressionColonSyntax;
    }

    private static bool IsSkippedByContext(IdentifierNameSyntax identifier)
    {
        return SyntaxFacts.IsInTypeOnlyContext(identifier)
            || IsInitializerLeftSide(identifier)
            || IsInsideNameof(identifier);
    }

    // The one test both sides share: the name is an instance member of the
    // enclosing type (the cached lookup, first), no parameter of an enclosing
    // function shadows it and no local of the member body does.
    private static bool IsCountableMemberName(string name, SyntaxNode site)
    {
        TypeDeclarationSyntax? enclosingType = site.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (enclosingType is null || !IsInstanceMemberName(enclosingType, name))
        {
            return false;
        }

        if (IsAnyEnclosingParameterName(name, site))
        {
            return false;
        }

        SyntaxNode? memberBody = FindEnclosingMemberBody(site);
        return memberBody is not null && !IsDeclaredLocalIn(memberBody, name);
    }

    private static bool IsAnyEnclosingParameterName(string name, SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (IsParameterNameOf(ancestor, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsParameterNameOf(SyntaxNode ancestor, string name)
    {
        return ancestor switch
        {
            BaseMethodDeclarationSyntax baseMethod => HasParameter(baseMethod.ParameterList, name),
            LocalFunctionStatementSyntax localFunction => HasParameter(localFunction.ParameterList, name),
            IndexerDeclarationSyntax indexer => HasParameter(indexer.ParameterList, name),
            SimpleLambdaExpressionSyntax simpleLambda
                => string.Equals(simpleLambda.Parameter.Identifier.Text, name, StringComparison.Ordinal),
            ParenthesizedLambdaExpressionSyntax parenthesizedLambda
                => HasParameter(parenthesizedLambda.ParameterList, name),
            AnonymousMethodExpressionSyntax anonymousMethod => HasParameter(anonymousMethod.ParameterList, name),
            AccessorDeclarationSyntax accessor => IsIndexerParameterName(accessor, name),
            _ => false,
        };
    }

    private static bool IsIndexerParameterName(AccessorDeclarationSyntax accessor, string name)
    {
        return accessor.Parent is AccessorListSyntax accessorList
            && accessorList.Parent is IndexerDeclarationSyntax ownerIndexer
            && HasParameter(ownerIndexer.ParameterList, name);
    }

    private static bool HasParameter(BaseParameterListSyntax? parameterList, string name)
    {
        if (parameterList is null)
        {
            return false;
        }

        foreach (ParameterSyntax parameter in parameterList.Parameters)
        {
            if (string.Equals(parameter.Identifier.Text, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInstanceMemberName(TypeDeclarationSyntax type, string name)
        => _instanceMembers.GetValue(type, static key => BuildInstanceMemberNames(key)).Contains(name);

    private static HashSet<string> BuildInstanceMemberNames(TypeDeclarationSyntax type)
    {
        HashSet<string> names = [with(StringComparer.Ordinal)];
        foreach (MemberDeclarationSyntax member in type.Members)
        {
            if (member is FieldDeclarationSyntax field)
            {
                if (!HasStaticModifier(field.Modifiers) && !field.Modifiers.Any(SyntaxKind.ConstKeyword))
                {
                    AddNamedVariable(names, field.Declaration);
                }
            }
            else if (member is EventFieldDeclarationSyntax eventField)
            {
                if (!HasStaticModifier(eventField.Modifiers))
                {
                    AddNamedVariable(names, eventField.Declaration);
                }
            }
            else
            {
                string? name = member switch
                {
                    MethodDeclarationSyntax method when !HasStaticModifier(method.Modifiers) => method.Identifier.Text,
                    PropertyDeclarationSyntax property when !HasStaticModifier(property.Modifiers) => property.Identifier.Text,
                    EventDeclarationSyntax eventDeclaration when !HasStaticModifier(eventDeclaration.Modifiers)
                        => eventDeclaration.Identifier.Text,
                    _ => null,
                };
                if (name is not null)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    private static void AddNamedVariable(HashSet<string> names, VariableDeclarationSyntax declaration)
    {
        foreach (VariableDeclaratorSyntax variable in declaration.Variables)
        {
            names.Add(variable.Identifier.Text);
        }
    }

    private static bool HasStaticModifier(SyntaxTokenList modifiers)
        => modifiers.Any(SyntaxKind.StaticKeyword);

    private static SyntaxNode? FindEnclosingMemberBody(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (IsStaticMember(ancestor))
            {
                return null;
            }

            if (IsSkippedFunction(ancestor))
            {
                continue;
            }

            SyntaxNode? body = GetDeclaredMemberBody(ancestor, node);
            if (body is not null || IsMemberBoundary(ancestor))
            {
                return body;
            }
        }

        return null;
    }

    private static bool IsStaticMember(SyntaxNode ancestor)
    {
        return ancestor switch
        {
            AnonymousFunctionExpressionSyntax anonymousFunction => HasStaticModifier(anonymousFunction.Modifiers),
            LocalFunctionStatementSyntax localFunction => HasStaticModifier(localFunction.Modifiers),
            BaseMethodDeclarationSyntax baseMethod => HasStaticModifier(baseMethod.Modifiers),
            PropertyDeclarationSyntax property => HasStaticModifier(property.Modifiers),
            AccessorDeclarationSyntax accessor => accessor.Parent is AccessorListSyntax accessorList
                && accessorList.Parent is BasePropertyDeclarationSyntax owner
                && HasStaticModifier(owner.Modifiers),
            _ => false,
        };
    }

    private static bool IsSkippedFunction(SyntaxNode ancestor)
    {
        return ancestor is SimpleLambdaExpressionSyntax
            or ParenthesizedLambdaExpressionSyntax
            or AnonymousMethodExpressionSyntax
            or LocalFunctionStatementSyntax;
    }

    private static SyntaxNode? GetDeclaredMemberBody(SyntaxNode ancestor, SyntaxNode node)
    {
        return ancestor switch
        {
            AccessorDeclarationSyntax accessor => GetContainedBody(accessor.Body, accessor.ExpressionBody, node),
            MethodDeclarationSyntax method => GetContainedBody(method.Body, method.ExpressionBody, node),
            ConstructorDeclarationSyntax constructor => GetContainedBody(constructor.Body, constructor.ExpressionBody, node),
            DestructorDeclarationSyntax destructor => GetContainedBody(destructor.Body, expressionBody: null, node),
            PropertyDeclarationSyntax property => GetContainedBody(body: null, property.ExpressionBody, node),
            IndexerDeclarationSyntax indexer => GetContainedBody(body: null, indexer.ExpressionBody, node),
            _ => null,
        };
    }

    private static bool IsMemberBoundary(SyntaxNode ancestor)
    {
        return ancestor is AccessorDeclarationSyntax
            or MethodDeclarationSyntax
            or ConstructorDeclarationSyntax
            or DestructorDeclarationSyntax
            or PropertyDeclarationSyntax
            or IndexerDeclarationSyntax
            or OperatorDeclarationSyntax
            or ConversionOperatorDeclarationSyntax
            or EventDeclarationSyntax
            or FieldDeclarationSyntax
            or EventFieldDeclarationSyntax
            or EnumMemberDeclarationSyntax;
    }

    private static SyntaxNode? GetContainedBody(BlockSyntax? body, ArrowExpressionClauseSyntax? expressionBody, SyntaxNode node)
    {
        if (body?.Span.Contains(node.Span) is true)
        {
            return body;
        }

        return expressionBody?.Span.Contains(node.Span) is true ? expressionBody : null;
    }

    private static bool IsDeclaredLocalIn(SyntaxNode body, string name)
        => _bodyLocals.GetValue(body, static key => BuildBodyLocalNames(key)).Contains(name);

    private static HashSet<string> BuildBodyLocalNames(SyntaxNode body)
    {
        HashSet<string> names = [with(StringComparer.Ordinal)];
        foreach (SyntaxNode descendant in body.DescendantNodes())
        {
            string? name = descendant switch
            {
                VariableDeclaratorSyntax declarator => declarator.Identifier.Text,
                SingleVariableDesignationSyntax designation => designation.Identifier.Text,
                ForEachStatementSyntax forEachStatement => forEachStatement.Identifier.Text,
                LocalFunctionStatementSyntax localFunction => localFunction.Identifier.Text,
                CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier.Text,
                FromClauseSyntax fromClause => fromClause.Identifier.Text,
                LetClauseSyntax letClause => letClause.Identifier.Text,
                JoinClauseSyntax joinClause => joinClause.Identifier.Text,
                QueryContinuationSyntax queryContinuation => queryContinuation.Identifier.Text,
                _ => null,
            };
            if (name is not null)
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static bool IsInitializerLeftSide(IdentifierNameSyntax identifier)
    {
        return identifier.Parent is AssignmentExpressionSyntax assignment
            && assignment.Left == identifier
            && assignment.Parent is InitializerExpressionSyntax;
    }

    private static bool IsInsideNameof(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is InvocationExpressionSyntax invocation
                && invocation.Expression is IdentifierNameSyntax callee
                && string.Equals(callee.Identifier.Text, "nameof", StringComparison.Ordinal)
                && invocation.ArgumentList.Arguments.Count is 1)
            {
                return true;
            }
        }

        return false;
    }
}
