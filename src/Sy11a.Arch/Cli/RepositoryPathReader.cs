using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): the repository path an expression of one source file
// builds, read from the shape of the source (no semantic model).
//
// The repository root is what the repository's test support hands out:
// `RepositoryRoot.Find()` (any qualifier ending in `RepositoryRoot`),
// `FindRepositoryRoot()` (bare or on a receiver), a member named
// `RepositoryRoot`, or a name that holds one of them (`RepositoryPathNames`).
// A path is built from a repository path by
// - `Path.Combine(...)` and `Path.Join(...)` with the path first: every
//   further argument is one or more segments, and the first argument may
//   itself be a combined path (`Path.Combine(Path.Combine(root, "a"), "b")`);
// - an interpolated string that starts with the path and goes on with a
//   separator (`$"{root}/src/x.json"`);
// - a `+` concatenation that starts with the path and goes on with a
//   separator (`root + "/src/x.json"`).
// A path that starts anywhere else (a fixture directory, a temporary
// directory) is no repository path; nor is an interpolation or a
// concatenation that goes on without a separator (`$"{root}: missing"`), which
// is text about the path, not a path under it.
//
// A segment is spelled by a string or character literal, a `const string` of
// the file, or `Path.DirectorySeparatorChar` (a separator); any other
// expression is a segment the rule cannot name, the wildcard.
internal sealed class RepositoryPathReader
{
    private const string RootFinderName = "FindRepositoryRoot";

    private const string RootTypeName = "RepositoryRoot";

    private const string RootMemberName = "RepositoryRoot";

    private const string FindName = "Find";

    private const string PathTypeName = "Path";

    private readonly RepositoryPathNames _names;

    public RepositoryPathReader(SyntaxNode root, IReadOnlyDictionary<string, RepositoryReadPath> rootParameters)
    {
        _names = new RepositoryPathNames(root, rootParameters);
        _names.Close(expression => Rooted(expression));
    }

    // The repository path the expression builds, or null when it builds none.
    public RepositoryReadPath? Rooted(ExpressionSyntax expression)
    {
        return expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => Rooted(parenthesized.Expression),
            InvocationExpressionSyntax invocation => FromInvocation(invocation),
            MemberAccessExpressionSyntax member => FromMember(member),
            IdentifierNameSyntax identifier => _names.Resolve(identifier),
            InterpolatedStringExpressionSyntax interpolated => FromInterpolation(interpolated),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression) => FromConcatenation(binary),
            _ => null,
        };
    }

    // The call is `Path.Combine(...)` or `Path.Join(...)` (`System.IO.Path`
    // counts too): the path the test builds from its first argument.
    public static bool IsPathJoin(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax member
            || member.Name.Identifier.ValueText is not ("Combine" or "Join"))
        {
            return false;
        }

        return LastName(member.Expression) == PathTypeName;
    }

    // A member named `RepositoryRoot` (`package.RepositoryRoot`) is the
    // repository root by the convention of the repository's test support.
    private static RepositoryReadPath? FromMember(MemberAccessExpressionSyntax member)
        => member.Name.Identifier.ValueText == RootMemberName ? RepositoryReadPath.Root : null;

    // A name spells the value of a string constant of the file.
    private string NamePart(IdentifierNameSyntax identifier)
        => _names.Constant(identifier) ?? RepositoryReadPath.Wildcard;

    // A member spells a separator when it is `Path.DirectorySeparatorChar`.
    private static string MemberPart(MemberAccessExpressionSyntax member)
        => IsSeparatorChar(member) ? "/" : RepositoryReadPath.Wildcard;

    private RepositoryReadPath? FromInvocation(InvocationExpressionSyntax invocation)
    {
        if (IsPathJoin(invocation))
        {
            return FromJoin(invocation.ArgumentList.Arguments);
        }

        return IsRootFinder(invocation) ? RepositoryReadPath.Root : null;
    }

    private RepositoryReadPath? FromJoin(SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        if (arguments.Count is 0 || Rooted(arguments[0].Expression) is not { } start)
        {
            return null;
        }

        List<string> parts = [];
        for (int index = 1; index < arguments.Count; index++)
        {
            parts.Add(Part(arguments[index].Expression));
        }

        return start.Append(string.Join('/', parts));
    }

    private RepositoryReadPath? FromInterpolation(InterpolatedStringExpressionSyntax interpolated)
    {
        SyntaxList<InterpolatedStringContentSyntax> contents = interpolated.Contents;
        if (contents.Count is 0 || contents[0] is not InterpolationSyntax first || Rooted(first.Expression) is not { } start)
        {
            return null;
        }

        return Continue(start, ContentText(contents, from: 1));
    }

    private RepositoryReadPath? FromConcatenation(BinaryExpressionSyntax binary)
    {
        List<ExpressionSyntax> operands = Operands(binary);
        if (Rooted(operands[0]) is not { } start)
        {
            return null;
        }

        List<string> parts = [];
        for (int index = 1; index < operands.Count; index++)
        {
            parts.Add(Part(operands[index]));
        }

        return Continue(start, string.Concat(parts));
    }

    // The text after the path is a path under it only when it goes on with a
    // separator, or when the path already ends in one (`dir + "guide.md"`
    // with `dir` spelled `root + "/docs/"`).
    private static RepositoryReadPath? Continue(RepositoryReadPath start, string rest)
    {
        string folded = PathHelper.FoldSeparatorsOnWindows(rest);
        bool continues = folded.StartsWith('/', StringComparison.Ordinal) || (start.TrailingSeparator && folded.Length is not 0);
        return continues ? start.Append(rest) : null;
    }

    // The operands of a `+` chain, left to right (`a + b + c` is `(a + b) + c`);
    // parentheses around a left operand do not end the chain
    // (`(root + "/docs/") + "guide.md"`).
    private static List<ExpressionSyntax> Operands(BinaryExpressionSyntax binary)
    {
        Stack<ExpressionSyntax> rights = new();
        ExpressionSyntax current = binary;
        while (Unwrapped(current) is BinaryExpressionSyntax add && add.IsKind(SyntaxKind.AddExpression))
        {
            rights.Push(add.Right);
            current = add.Left;
        }

        List<ExpressionSyntax> operands = [current];
        operands.AddRange(rights);
        return operands;
    }

    // The expression inside any parentheses.
    public static ExpressionSyntax Unwrapped(ExpressionSyntax expression)
    {
        ExpressionSyntax current = expression;
        while (current is ParenthesizedExpressionSyntax parenthesized)
        {
            current = parenthesized.Expression;
        }

        return current;
    }

    // One piece of a path: the text it spells, or the wildcard where the rule
    // cannot know it.
    private string Part(ExpressionSyntax expression)
    {
        return expression switch
        {
            LiteralExpressionSyntax literal => LiteralText(literal),
            InterpolatedStringExpressionSyntax interpolated => ContentText(interpolated.Contents, from: 0),
            IdentifierNameSyntax identifier => NamePart(identifier),
            MemberAccessExpressionSyntax member => MemberPart(member),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression) => Part(binary.Left) + Part(binary.Right),
            ParenthesizedExpressionSyntax parenthesized => Part(parenthesized.Expression),
            _ => RepositoryReadPath.Wildcard,
        };
    }

    private string ContentText(SyntaxList<InterpolatedStringContentSyntax> contents, int from)
    {
        List<string> parts = [];
        for (int index = from; index < contents.Count; index++)
        {
            parts.Add(contents[index] switch
            {
                InterpolatedStringTextSyntax text => text.TextToken.ValueText,
                InterpolationSyntax hole => Part(hole.Expression),
                _ => RepositoryReadPath.Wildcard,
            });
        }

        return string.Concat(parts);
    }

    private static string LiteralText(LiteralExpressionSyntax literal)
    {
        return literal.IsKind(SyntaxKind.StringLiteralExpression) || literal.IsKind(SyntaxKind.CharacterLiteralExpression)
            ? literal.Token.ValueText
            : RepositoryReadPath.Wildcard;
    }

    // `Path.DirectorySeparatorChar` and `Path.AltDirectorySeparatorChar`: a
    // separator.
    private static bool IsSeparatorChar(MemberAccessExpressionSyntax member)
    {
        return member.Name.Identifier.ValueText is "DirectorySeparatorChar" or "AltDirectorySeparatorChar"
            && LastName(member.Expression) == PathTypeName;
    }

    // `RepositoryRoot.Find()` and `FindRepositoryRoot()`, bare or on a
    // receiver: the two shapes the repository's test support uses to hand out
    // the repository root. A finder that takes an argument finds something
    // else.
    private static bool IsRootFinder(InvocationExpressionSyntax invocation)
    {
        if (invocation.ArgumentList.Arguments.Count is not 0)
        {
            return false;
        }

        return invocation.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText == RootFinderName,
            MemberAccessExpressionSyntax member => IsRootFinderMember(member),
            _ => false,
        };
    }

    private static bool IsRootFinderMember(MemberAccessExpressionSyntax member)
    {
        string name = member.Name.Identifier.ValueText;
        return name == RootFinderName || (name == FindName && LastName(member.Expression) == RootTypeName);
    }

    // The last name of a receiver: `Path` of `Path` and of `System.IO.Path`.
    private static string LastName(ExpressionSyntax receiver)
    {
        return receiver switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => string.Empty,
        };
    }
}
