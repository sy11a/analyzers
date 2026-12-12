using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Test;

// The syntax-only facts of one test method that the vacuity gate (#1120)
// reads: the body hash, the Pins marker, the theory flag and the InlineData
// count. No compilation, so names are matched by their last identifier.
internal static class TestMethodShape
{
    // The shortest reason that makes a Pins trait a marker.
    internal const int MinPinsReasonLength = 12;

    // A hash of the method's tokens in order, without trivia (whitespace and
    // comments), without the method identifier and without any
    // [Trait("Pins", ...)] attribute. Tokens are joined with a separator so
    // that "a b" and "ab" differ.
    public static string BodyHash(MethodDeclarationSyntax method)
    {
        ArgumentNullException.ThrowIfNull(method);

        StringBuilder text = new();
        foreach (AttributeListSyntax list in method.AttributeLists)
        {
            List<AttributeSyntax> kept = [.. list.Attributes.Where(static a => !IsPinsTrait(a))];
            if (kept.Count is 0)
            {
                continue;
            }

            _ = text.Append(list.Target?.ToString() ?? string.Empty).Append('[');
            foreach (AttributeSyntax attribute in kept)
            {
                AppendTokens(text, attribute);
                _ = text.Append(',');
            }

            _ = text.Append(']').Append('\n');
        }

        foreach (SyntaxNodeOrToken child in method.ChildNodesAndTokens())
        {
            if (child.IsNode && child.AsNode() is AttributeListSyntax)
            {
                continue;
            }

            if (child.IsToken)
            {
                AppendToken(text, child.AsToken(), method.Identifier);
            }
            else
            {
                AppendTokens(text, child.AsNode()!, method.Identifier);
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash);
    }

    // The reason of the first Pins trait whose reason is a string literal of
    // at least MinPinsReasonLength characters (trimmed); null when none.
    public static string? PinsReason(MethodDeclarationSyntax method)
    {
        ArgumentNullException.ThrowIfNull(method);

        foreach (AttributeSyntax attribute in AttributesOf(method))
        {
            if (!IsPinsTrait(attribute))
            {
                continue;
            }

            string? reason = StringArgument(attribute, 1)?.Trim();
            if (reason?.Length >= MinPinsReasonLength)
            {
                return reason;
            }
        }

        return null;
    }

    public static bool IsTheory(MethodDeclarationSyntax method)
    {
        ArgumentNullException.ThrowIfNull(method);

        return AttributesOf(method).Any(static a => BareName(a) is "Theory");
    }

    public static int InlineDataCount(MethodDeclarationSyntax method)
    {
        ArgumentNullException.ThrowIfNull(method);

        return AttributesOf(method).Count(static a => BareName(a) is "InlineData");
    }

    // [InlineData] is the whole data source: at least one, and no other
    // attribute named "...Data" (MemberData, ClassData, a custom data
    // attribute by convention). Syntax only, so a data attribute that does
    // not end in "Data" is not seen; the verdict then asks for fewer rows.
    public static bool OnlyInlineData(MethodDeclarationSyntax method)
    {
        ArgumentNullException.ThrowIfNull(method);

        bool anyInline = false;
        foreach (AttributeSyntax attribute in AttributesOf(method))
        {
            string name = BareName(attribute);
            if (name is "InlineData")
            {
                anyInline = true;
            }
            else if (name.EndsWith("Data", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return anyInline;
    }

    private static IEnumerable<AttributeSyntax> AttributesOf(MethodDeclarationSyntax method) =>
        method.AttributeLists.SelectMany(static list => list.Attributes);

    // Trait("Pins", ...) with a literal first argument "Pins"; the reason
    // length does not matter here, so an invalid marker stays out of the hash.
    private static bool IsPinsTrait(AttributeSyntax attribute) =>
        BareName(attribute) is "Trait" && string.Equals(StringArgument(attribute, 0), "Pins", StringComparison.Ordinal);

    private static string? StringArgument(AttributeSyntax attribute, int index)
    {
        if (attribute.ArgumentList is not { } list || list.Arguments.Count <= index)
        {
            return null;
        }

        AttributeArgumentSyntax argument = list.Arguments[index];
        return argument.NameEquals is null
            && argument.Expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression)
            ? literal.Token.ValueText
            : null;
    }

    // "Trait" for Trait, Xunit.Trait, global::Xunit.TraitAttribute.
    private static string BareName(AttributeSyntax attribute)
    {
        string text = attribute.Name.ToString();
        int separator = text.LastIndexOfAny(['.', ':']);
        string simple = separator >= 0 ? text[(separator + 1)..] : text;
        return simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple[..^"Attribute".Length] : simple;
    }

    private static void AppendTokens(StringBuilder text, SyntaxNode node) =>
        AppendTokens(text, node, default);

    private static void AppendTokens(StringBuilder text, SyntaxNode node, SyntaxToken skip)
    {
        foreach (SyntaxToken token in node.DescendantTokens())
        {
            AppendToken(text, token, skip);
        }
    }

    private static void AppendToken(StringBuilder text, SyntaxToken token, SyntaxToken skip)
    {
        if (skip != default && token == skip)
        {
            return;
        }

        _ = text.Append(token.Text).Append('\u0001');
    }
}
