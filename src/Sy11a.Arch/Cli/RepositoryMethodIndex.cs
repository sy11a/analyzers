using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1245): the methods and local functions of the scanned sources by
// the type that declares them, and the method a call goes to, both read from
// the syntax alone (no semantic model).
//
// A method is named by its type's qualified name (the namespaces and the
// chain of containing types, `Fix.Outer.Inner`; a partial type is one type
// across files), its own name and its parameter count: `Fix.Outer.Read(2)`. A
// local function counts as a method of its containing type.
//
// A call goes to a method only when its receiver names the type syntactically:
// - an unqualified call `Read(...)` looks the name up in the containing types,
//   innermost first, and stops at the first type that declares it (the C#
//   member lookup);
// - `this.Read(...)` goes to the innermost containing type;
// - `TypeName.Read(...)` (a static call, qualified or not) goes to the one
//   declared type whose qualified name is or ends with `TypeName`.
// Among the type's methods of that name, the call takes the only one, else
// the only one whose parameter count is the call's argument count. Any other
// call (an instance receiver, `base.`, a type the sources do not declare, an
// ambiguous overload) goes to no method.
internal sealed class RepositoryMethodIndex
{
    private readonly Dictionary<string, List<MethodEntry>> _methods = [with(StringComparer.Ordinal)];

    public RepositoryMethodIndex(IReadOnlyList<SyntaxNode> roots)
    {
        foreach (SyntaxNode root in roots)
        {
            foreach (SyntaxNode node in root.DescendantNodes())
            {
                Add(node);
            }
        }
    }

    // The name of the method a method or local function declaration is, or
    // null for any other node.
    public static string? MethodKey(SyntaxNode node)
    {
        if (Parameters(node) is not { } parameters || ContainingType(node) is not { } type)
        {
            return null;
        }

        return Key(TypeKey(type), Name(node), parameters.Count);
    }

    // The parameters of a method or a local function, or null.
    public static SeparatedSyntaxList<ParameterSyntax>? Parameters(SyntaxNode node)
    {
        return node switch
        {
            MethodDeclarationSyntax method => method.ParameterList.Parameters,
            LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
            _ => null,
        };
    }

    // The method the call goes to, or null when its receiver names no type of
    // the sources.
    public string? Target(InvocationExpressionSyntax invocation)
    {
        int arguments = invocation.ArgumentList.Arguments.Count;
        return invocation.Expression switch
        {
            SimpleNameSyntax simple => Unqualified(invocation, simple.Identifier.ValueText, arguments),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member => InnermostType(invocation, member.Name.Identifier.ValueText, arguments),
            MemberAccessExpressionSyntax member when DottedName(member.Expression) is { } receiver => Static(receiver, member.Name.Identifier.ValueText, arguments),
            _ => null,
        };
    }

    private void Add(SyntaxNode node)
    {
        if (Parameters(node) is not { } parameters || ContainingType(node) is not { } type)
        {
            return;
        }

        string typeKey = TypeKey(type);
        _ = _methods.TryAdd(typeKey, []);
        _methods[typeKey].Add(new MethodEntry(Name(node), parameters.Count));
    }

    private string? Unqualified(SyntaxNode call, string name, int arguments)
    {
        foreach (BaseTypeDeclarationSyntax type in call.Ancestors().OfType<BaseTypeDeclarationSyntax>())
        {
            string typeKey = TypeKey(type);
            if (Declares(typeKey, name))
            {
                return Pick(typeKey, name, arguments);
            }
        }

        return null;
    }

    private string? InnermostType(SyntaxNode call, string name, int arguments)
        => ContainingType(call) is { } type ? Pick(TypeKey(type), name, arguments) : null;

    private string? Static(string text, string name, int arguments)
    {
        List<string> types = [.. _methods.Keys.Where(key => key == text || key.EndsWith("." + text, StringComparison.Ordinal))];
        return types.Count is 1 ? Pick(types[0], name, arguments) : null;
    }

    // The dotted text of a receiver that can name a type: a name (`A`, `Fix.A`
    // in a type context), or a chain of plain member accesses made only of
    // identifiers (`Fix.A` in an expression); null for any other shape.
    private static string? DottedName(ExpressionSyntax receiver)
    {
        if (receiver is NameSyntax name)
        {
            return name.WithoutTrivia().ToString();
        }

        if (receiver is not MemberAccessExpressionSyntax { Name: IdentifierNameSyntax last } chain
            || !chain.IsKind(SyntaxKind.SimpleMemberAccessExpression)
            || chain.Expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax))
        {
            return null;
        }

        return DottedName(chain.Expression) is { } prefix ? prefix + "." + last.Identifier.ValueText : null;
    }

    private bool Declares(string typeKey, string name)
        => _methods.TryGetValue(typeKey, out List<MethodEntry>? methods) && methods.Exists(method => method.Name == name);

    // The one method of the name in the type, else the one whose parameter
    // count is the call's argument count.
    private string? Pick(string typeKey, string name, int arguments)
    {
        if (!_methods.TryGetValue(typeKey, out List<MethodEntry>? methods))
        {
            return null;
        }

        List<MethodEntry> named = methods.FindAll(method => method.Name == name);
        if (named.Count is not 1)
        {
            named = named.FindAll(method => method.Arity == arguments);
        }

        return named.Count is 1 ? Key(typeKey, name, named[0].Arity) : null;
    }

    private static string Key(string typeKey, string name, int arity)
        => string.Create(CultureInfo.InvariantCulture, $"{typeKey}.{name}({arity})");

    private static string Name(SyntaxNode node)
        => node is MethodDeclarationSyntax method ? method.Identifier.ValueText : ((LocalFunctionStatementSyntax)node).Identifier.ValueText;

    private static BaseTypeDeclarationSyntax? ContainingType(SyntaxNode node)
        => node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();

    // The qualified name of a type: its namespaces and containing types, outermost first.
    public static string TypeKey(BaseTypeDeclarationSyntax type)
    {
        Stack<string> names = new();
        for (SyntaxNode? current = type; current is not null; current = current.Parent)
        {
            if (current is BaseTypeDeclarationSyntax declaration)
            {
                names.Push(declaration.Identifier.ValueText);
            }
            else if (current is BaseNamespaceDeclarationSyntax space)
            {
                names.Push(space.Name.WithoutTrivia().ToString());
            }
        }

        return string.Join('.', names);
    }

    private readonly record struct MethodEntry(string Name, int Arity);
}
