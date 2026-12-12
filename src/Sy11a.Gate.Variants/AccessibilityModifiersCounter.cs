using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts declarations that declare accessibility modifiers versus omit them
/// (family <c>accessibility-modifiers</c>, rules IDE0040 and RCS1018). A
/// site exists only where both variants are possible, i.e. where the
/// accessibility the declaration has IS the default one, so writing or
/// omitting the modifier means the same. Considers type declarations
/// (class, struct, record, record struct, interface, enum) and delegates,
/// plus (when their parent is a class, struct or record) methods,
/// properties, indexers, fields, event fields, events, constructors,
/// nested types and delegates. Skipped: anything with the <c>partial</c>
/// modifier, <c>file</c>-local types, members of an interface, types and
/// delegates nested in an interface, members of an <c>extension</c> block,
/// static constructors, destructors, operators and conversion operators,
/// members with an explicit interface specifier, enum members, local
/// functions, and top-level statements. Default accessibility is
/// <c>internal</c> for a type directly in a namespace or
/// the compilation unit, <c>public</c> for a type or delegate nested in an
/// interface (which is why those are no site), <c>private</c> for anything
/// else nested in a type. <c>explicit</c> site: exactly one accessibility
/// modifier, and it is the default one (<c>internal</c> at top level,
/// <c>private</c> when nested); other modifiers such as <c>static</c>,
/// <c>readonly</c> or <c>async</c> do not matter. <c>implicit</c> site: no
/// accessibility modifier at all (<c>public</c>, <c>private</c>,
/// <c>protected</c>, <c>internal</c>, <c>file</c> all absent). Any other
/// modifier set yields no site. Span: the declaration's identifier token
/// span (for fields and event fields, the first variable's identifier; for
/// constructors, the identifier).
/// </summary>
public sealed class AccessibilityModifiersCounter : VariantCounter
{
    private const string ExplicitVariant = "explicit";

    private const string ImplicitVariant = "implicit";

    /// <summary>
    /// Initializes a new instance of the <see cref="AccessibilityModifiersCounter"/> class.
    /// </summary>
    public AccessibilityModifiersCounter()
        : base("accessibility-modifiers", ["IDE0040", "RCS1018"], [ExplicitVariant, ImplicitVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        VariantSite? site = node switch
        {
            ClassDeclarationSyntax classDeclaration => GetTypeSite(classDeclaration, classDeclaration.Identifier),
            StructDeclarationSyntax structDeclaration => GetTypeSite(structDeclaration, structDeclaration.Identifier),
            RecordDeclarationSyntax recordDeclaration => GetTypeSite(recordDeclaration, recordDeclaration.Identifier),
            InterfaceDeclarationSyntax interfaceDeclaration => GetTypeSite(interfaceDeclaration, interfaceDeclaration.Identifier),
            EnumDeclarationSyntax enumDeclaration => GetTypeSite(enumDeclaration, enumDeclaration.Identifier),
            DelegateDeclarationSyntax delegateDeclaration => GetDelegateSite(delegateDeclaration),
            MethodDeclarationSyntax method => GetMemberSite(
                method,
                method.Identifier,
                method.ExplicitInterfaceSpecifier,
                method.Modifiers),
            PropertyDeclarationSyntax property => GetMemberSite(
                property,
                property.Identifier,
                property.ExplicitInterfaceSpecifier,
                property.Modifiers),
            IndexerDeclarationSyntax indexer => GetMemberSite(
                indexer,
                indexer.ThisKeyword,
                indexer.ExplicitInterfaceSpecifier,
                indexer.Modifiers),
            FieldDeclarationSyntax field => GetFieldSite(field),
            EventFieldDeclarationSyntax eventField => GetEventFieldSite(eventField),
            EventDeclarationSyntax eventDeclaration => GetMemberSite(
                eventDeclaration,
                eventDeclaration.Identifier,
                eventDeclaration.ExplicitInterfaceSpecifier,
                eventDeclaration.Modifiers),
            ConstructorDeclarationSyntax constructor => GetConstructorSite(constructor),
            _ => null,
        };
        return site is null ? [] : [site.Value];
    }

    private static VariantSite? GetTypeSite(BaseTypeDeclarationSyntax typeDeclaration, SyntaxToken identifierToken)
    {
        SyntaxTokenList modifiers = typeDeclaration.Modifiers;
        if (modifiers.Any(SyntaxKind.PartialKeyword)
            || modifiers.Any(SyntaxKind.FileKeyword)
            || IsNestedInInterface(typeDeclaration))
        {
            return null;
        }

        return ResolveSite(modifiers, IsNested(typeDeclaration), identifierToken);
    }

    private static VariantSite? GetDelegateSite(DelegateDeclarationSyntax delegateDeclaration)
    {
        SyntaxTokenList modifiers = delegateDeclaration.Modifiers;
        if (modifiers.Any(SyntaxKind.PartialKeyword)
            || modifiers.Any(SyntaxKind.FileKeyword)
            || IsNestedInInterface(delegateDeclaration))
        {
            return null;
        }

        bool isNested = delegateDeclaration.Parent is ClassDeclarationSyntax
            or StructDeclarationSyntax
            or RecordDeclarationSyntax;
        return ResolveSite(modifiers, isNested, delegateDeclaration.Identifier);
    }

    private static VariantSite? GetMemberSite(
        MemberDeclarationSyntax member,
        SyntaxToken identifierToken,
        ExplicitInterfaceSpecifierSyntax? explicitInterfaceSpecifier,
        SyntaxTokenList modifiers)
    {
        if (explicitInterfaceSpecifier is not null
            || modifiers.Any(SyntaxKind.PartialKeyword)
            || !IsInsideClassStructRecord(member))
        {
            return null;
        }

        return ResolveSite(modifiers, isNested: true, identifierToken);
    }

    private static VariantSite? GetFieldSite(FieldDeclarationSyntax field)
    {
        if (!IsInsideClassStructRecord(field) || field.Declaration.Variables.Count is 0)
        {
            return null;
        }

        return ResolveSite(field.Modifiers, isNested: true, field.Declaration.Variables[0].Identifier);
    }

    private static VariantSite? GetEventFieldSite(EventFieldDeclarationSyntax eventField)
    {
        if (!IsInsideClassStructRecord(eventField)
            || eventField.Declaration.Variables.Count is 0
            || eventField.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return null;
        }

        return ResolveSite(eventField.Modifiers, isNested: true, eventField.Declaration.Variables[0].Identifier);
    }

    private static VariantSite? GetConstructorSite(ConstructorDeclarationSyntax constructor)
    {
        if (constructor.Modifiers.Any(SyntaxKind.StaticKeyword)
            || constructor.Modifiers.Any(SyntaxKind.PartialKeyword)
            || !IsInsideClassStructRecord(constructor))
        {
            return null;
        }

        return ResolveSite(constructor.Modifiers, isNested: true, constructor.Identifier);
    }

    private static VariantSite? ResolveSite(SyntaxTokenList modifiers, bool isNested, SyntaxToken identifierToken)
    {
        SyntaxKind defaultKind = isNested ? SyntaxKind.PrivateKeyword : SyntaxKind.InternalKeyword;
        int accessibilityCount = CountAccessibilityModifiers(modifiers);

        if (accessibilityCount is 0)
        {
            return new VariantSite(ImplicitVariant, identifierToken.Span);
        }

        if (accessibilityCount is not 1 || !modifiers.Any(defaultKind))
        {
            return null;
        }

        return new VariantSite(ExplicitVariant, identifierToken.Span);
    }

    private static int CountAccessibilityModifiers(SyntaxTokenList modifiers)
    {
        int count = 0;

        foreach (SyntaxToken modifier in modifiers)
        {
            if (IsAccessibilityKind(modifier.Kind()))
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsAccessibilityKind(SyntaxKind kind)
    {
        return kind is SyntaxKind.PublicKeyword
            or SyntaxKind.PrivateKeyword
            or SyntaxKind.ProtectedKeyword
            or SyntaxKind.InternalKeyword
            or SyntaxKind.FileKeyword;
    }

    private static bool IsNested(SyntaxNode node) => node.Parent is BaseTypeDeclarationSyntax;

    private static bool IsNestedInInterface(SyntaxNode node) => node.Parent is InterfaceDeclarationSyntax;

    private static bool IsInsideClassStructRecord(SyntaxNode node)
    {
        return node.Parent is ClassDeclarationSyntax
            or StructDeclarationSyntax
            or RecordDeclarationSyntax;
    }
}