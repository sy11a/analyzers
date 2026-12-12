using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1245): a parameter of a method that holds a repository path
// because its callers pass one (`void Write(string repositoryRoot)` called
// as `Write(RepositoryRoot.Find())`).
//
// A parameter's name is no evidence: in this repository `repositoryRoot` is
// as often the root of a fixture repository (`PackedLintTool
// .WriteFeedConsumptionAsync(..., _repo.Root, ...)`) as the real one. The
// callers are: a parameter holds a repository path when every call that goes
// to its method passes one, the same path at every call, and there is at
// least one such call. A method is its declaring type's qualified name, its
// name and its parameter count, and a call goes to it only when its receiver
// names that type syntactically (`RepositoryMethodIndex`): a same-named
// method of another type, in this file or another, shares no calls with it.
// A call that passes something else at the parameter's position (or nothing,
// a default) makes the parameter no repository path.
//
// A call whose receiver names no type (an instance receiver such as
// `tool.Write(temp)`, `base.`, an ambiguous overload) is no evidence either
// way: it never makes a parameter a root, and it does not veto one. Vetoing
// would bring back the name-only matching this replaces - any unrelated
// instance call of the same name would hide a real read - while the rule
// cannot tell which method such a call goes to. The cost is that a method
// called both unqualified with the root and through an instance with a
// fixture path is taken as reading the repository.
//
// Constructors, lambdas and primary constructors are left out: their
// parameters hold no repository path.
internal static class RepositoryRootParameters
{
    // The parameters every call passes one repository path to, by
    // `Key(method, index, name)`.
    public static Dictionary<string, RepositoryReadPath> Evidence(
        IReadOnlyList<SyntaxNode> roots,
        IReadOnlyList<RepositoryPathReader> readers)
    {
        RepositoryMethodIndex index = new(roots);
        Dictionary<string, List<CallSite>> calls = Calls(index, roots, readers);
        Dictionary<string, RepositoryReadPath> evidence = [with(StringComparer.Ordinal)];
        foreach (SyntaxNode root in roots)
        {
            foreach (SyntaxNode node in root.DescendantNodes())
            {
                if (RepositoryMethodIndex.MethodKey(node) is { } method
                    && RepositoryMethodIndex.Parameters(node) is { } parameters
                    && calls.TryGetValue(method, out List<CallSite>? sites))
                {
                    AddAgreed(evidence, method, parameters, sites);
                }
            }
        }

        return evidence;
    }

    // The name is a parameter of an enclosing method, local function or
    // lambda: true, with the path its callers agree on (null when they agree
    // on none, or when the parameter is a lambda's or a constructor's).
    public static bool TryParameter(
        SyntaxNode node,
        string name,
        IReadOnlyDictionary<string, RepositoryReadPath> rootParameters,
        out RepositoryReadPath? path)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (ParameterIndex(current, name) is { } index)
            {
                path = RepositoryMethodIndex.MethodKey(current) is { } method
                    ? rootParameters.GetValueOrDefault(Key(method, index, name))
                    : null;
                return true;
            }

            if (current is BaseTypeDeclarationSyntax)
            {
                break;
            }
        }

        path = null;
        return false;
    }

    private static string Key(string method, int index, string name)
        => string.Create(CultureInfo.InvariantCulture, $"{method}#{index}#{name}");

    private static void AddAgreed(
        Dictionary<string, RepositoryReadPath> evidence,
        string method,
        SeparatedSyntaxList<ParameterSyntax> parameters,
        List<CallSite> sites)
    {
        for (int index = 0; index < parameters.Count; index++)
        {
            string name = parameters[index].Identifier.ValueText;
            if (Agreed(sites, index, name) is { } path)
            {
                evidence[Key(method, index, name)] = path;
            }
        }
    }

    // The path every call passes at the parameter, or null.
    private static RepositoryReadPath? Agreed(List<CallSite> sites, int index, string name)
    {
        RepositoryReadPath? agreed = null;
        foreach (CallSite site in sites)
        {
            if (Argument(site.Arguments, index, name) is not { } argument
                || site.Reader.Rooted(argument.Expression) is not { } path
                || agreed?.SameAs(path) is false)
            {
                return null;
            }

            agreed = path;
        }

        return agreed;
    }

    // The argument a call passes to the parameter: the named one, else the
    // positional one at its index.
    private static ArgumentSyntax? Argument(SeparatedSyntaxList<ArgumentSyntax> arguments, int index, string name)
    {
        foreach (ArgumentSyntax argument in arguments)
        {
            if (argument.NameColon?.Name.Identifier.ValueText == name)
            {
                return argument;
            }
        }

        return index < arguments.Count && arguments[index].NameColon is null ? arguments[index] : null;
    }

    // The calls of the sources, by the method they go to; a call that goes to
    // no method is left out.
    private static Dictionary<string, List<CallSite>> Calls(
        RepositoryMethodIndex index,
        IReadOnlyList<SyntaxNode> roots,
        IReadOnlyList<RepositoryPathReader> readers)
    {
        Dictionary<string, List<CallSite>> calls = [with(StringComparer.Ordinal)];
        for (int tree = 0; tree < roots.Count; tree++)
        {
            foreach (InvocationExpressionSyntax invocation in roots[tree].DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (index.Target(invocation) is { } method)
                {
                    _ = calls.TryAdd(method, []);
                    calls[method].Add(new CallSite(invocation.ArgumentList.Arguments, readers[tree]));
                }
            }
        }

        return calls;
    }

    // The index of the parameter of the name among the node's parameters, or
    // null when the node declares none of that name.
    private static int? ParameterIndex(SyntaxNode node, string name)
    {
        SeparatedSyntaxList<ParameterSyntax> parameters = node switch
        {
            BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
            LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
            ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
            SimpleLambdaExpressionSyntax lambda => SyntaxFactory.SingletonSeparatedList(lambda.Parameter),
            AnonymousMethodExpressionSyntax anonymous when anonymous.ParameterList is { } list => list.Parameters,
            TypeDeclarationSyntax type when type.ParameterList is { } list => list.Parameters,
            _ => default,
        };

        return IndexOf(parameters, name);
    }

    private static int? IndexOf(SeparatedSyntaxList<ParameterSyntax> parameters, string name)
    {
        for (int index = 0; index < parameters.Count; index++)
        {
            if (parameters[index].Identifier.ValueText == name)
            {
                return index;
            }
        }

        return null;
    }

    private readonly record struct CallSite(SeparatedSyntaxList<ArgumentSyntax> Arguments, RepositoryPathReader Reader);
}
