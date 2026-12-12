using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): the names one source file gives to repository paths, so a
// read built from a name is a read of the path the name holds.
//
// - A local, a field or a property that holds a repository path (its
//   initialiser, its expression body, or an assignment to it): `string root =
//   RepositoryRoot.Find();`, `string dir = Path.Combine(root, "src");`.
// - A `const string` with a literal value is that value, in any segment of a
//   path (`Path.Combine(root, SchemaPath)`).
// - A bare name is only what the file binds it to: a `RepositoryRoot`
//   property of a fixture (`ReadsTargetsTests`, `PolicyRoot`) is a fixture's
//   root, so the name alone is no evidence. A member access named
//   `RepositoryRoot` (`package.RepositoryRoot`) is the root by the
//   convention of the repository's test support (`RepositoryPathReader`).
// - A parameter holds what its callers pass (`RepositoryRootParameters`).
//
// Every name has an owner (#1245): a local belongs to the member or local
// function that declares it, a field, a property or a const field to the type
// that declares it. A name is looked up where it is used: first the parameters
// of the enclosing method, then the locals of the enclosing members, innermost
// first, then the members of the containing types, innermost first. The first
// owner that declares the name decides, and a name it declares without a
// repository path holds none (a field of an inner type shadows the outer one).
// So the `root` of one class says nothing about the `root` of another class
// in the same file.
//
// The names are closed over each other: a name may hold a path built from
// another name.
internal sealed class RepositoryPathNames
{
    // The names each owner declares: a member or local function for locals,
    // a type for its fields and properties.
    private readonly HashSet<(SyntaxNode Owner, string Name)> _declared = [];

    private readonly Dictionary<(SyntaxNode Owner, string Name), RepositoryReadPath> _bound = [];

    private readonly Dictionary<(SyntaxNode Owner, string Name), string> _constants = [];

    private readonly List<AliasDeclaration> _declarations = [];

    private readonly IReadOnlyDictionary<string, RepositoryReadPath> _rootParameters;

    public RepositoryPathNames(SyntaxNode root, IReadOnlyDictionary<string, RepositoryReadPath> rootParameters)
    {
        _rootParameters = rootParameters;
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            CollectDeclaration(node);
        }

        foreach (AssignmentExpressionSyntax assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            CollectAssignment(assignment);
        }
    }

    // Binds every name whose value is a repository path, until no further
    // name binds. A name binds once: its first value that is a path wins.
    public void Close(Func<ExpressionSyntax, RepositoryReadPath?> rooted)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (AliasDeclaration declaration in _declarations)
            {
                changed |= TryBind(declaration, rooted);
            }
        }
    }

    // The repository path a name holds where it is used, or null.
    public RepositoryReadPath? Resolve(IdentifierNameSyntax identifier)
    {
        string name = identifier.Identifier.ValueText;
        if (RepositoryRootParameters.TryParameter(identifier, name, _rootParameters, out RepositoryReadPath? parameter))
        {
            return parameter;
        }

        return OwnerOf(identifier, name) is { } owner ? _bound.GetValueOrDefault((owner, name)) : null;
    }

    // The value of the string constant the name is where it is used, or null.
    public string? Constant(IdentifierNameSyntax identifier)
    {
        string name = identifier.Identifier.ValueText;
        return OwnerOf(identifier, name) is { } owner ? _constants.GetValueOrDefault((owner, name)) : null;
    }

    private bool TryBind(AliasDeclaration declaration, Func<ExpressionSyntax, RepositoryReadPath?> rooted)
    {
        (SyntaxNode Owner, string Name) key = (declaration.Owner, declaration.Name);
        if (_bound.ContainsKey(key) || rooted(declaration.Value) is not { } path)
        {
            return false;
        }

        _bound[key] = path;
        return true;
    }

    private void CollectDeclaration(SyntaxNode node)
    {
        if (node is LocalDeclarationStatementSyntax local)
        {
            CollectVariables(ScopeOf(local), local.Declaration.Variables, local.IsConst);
        }
        else if (node is FieldDeclarationSyntax field)
        {
            CollectVariables(field.Parent as BaseTypeDeclarationSyntax, field.Declaration.Variables, IsConst(field.Modifiers));
        }
        else if (node is PropertyDeclarationSyntax property)
        {
            CollectProperty(property);
        }
    }

    private void CollectVariables(SyntaxNode? owner, SeparatedSyntaxList<VariableDeclaratorSyntax> variables, bool isConst)
    {
        if (owner is null)
        {
            return;
        }

        foreach (VariableDeclaratorSyntax variable in variables)
        {
            string name = variable.Identifier.ValueText;
            _ = _declared.Add((owner, name));
            if (variable.Initializer is { } initializer)
            {
                CollectValue(owner, name, initializer.Value, isConst);
            }
        }
    }

    private void CollectValue(SyntaxNode owner, string name, ExpressionSyntax value, bool isConst)
    {
        _declarations.Add(new AliasDeclaration(owner, name, value));
        if (!isConst || LiteralValue(value) is not { } text)
        {
            return;
        }

        _ = _constants.TryAdd((owner, name), text);
    }

    private void CollectProperty(PropertyDeclarationSyntax property)
    {
        if (property.Parent is not BaseTypeDeclarationSyntax owner)
        {
            return;
        }

        string name = property.Identifier.ValueText;
        _ = _declared.Add((owner, name));
        if ((property.Initializer?.Value ?? property.ExpressionBody?.Expression) is not { } value)
        {
            return;
        }

        _declarations.Add(new AliasDeclaration(owner, name, value));
    }

    // `name = value` and `this.name = value`: the target is the owner the
    // name resolves to where it is assigned; a name no owner declares (a
    // member of a base type, of another part of a partial type) belongs to
    // the innermost containing type.
    private void CollectAssignment(AssignmentExpressionSyntax assignment)
    {
        if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || InnermostType(assignment) is not { } type)
        {
            return;
        }

        if (assignment.Left is IdentifierNameSyntax identifier)
        {
            string name = identifier.Identifier.ValueText;
            _declarations.Add(new AliasDeclaration(OwnerOf(identifier, name) ?? type, name, assignment.Right));
        }
        else if (assignment.Left is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member)
        {
            _declarations.Add(new AliasDeclaration(type, member.Name.Identifier.ValueText, assignment.Right));
        }
    }

    // The owner a name used at the node resolves to: the innermost enclosing
    // member that declares a local of the name, else the innermost containing
    // type that declares a member of the name, else null.
    private SyntaxNode? OwnerOf(SyntaxNode node, string name)
    {
        for (SyntaxNode? scope = ScopeOf(node); scope is not null; scope = ScopeOf(scope))
        {
            if (_declared.Contains((scope, name)))
            {
                return scope;
            }
        }

        foreach (BaseTypeDeclarationSyntax type in node.Ancestors().OfType<BaseTypeDeclarationSyntax>())
        {
            if (_declared.Contains((type, name)))
            {
                return type;
            }
        }

        return null;
    }

    private static BaseTypeDeclarationSyntax? InnermostType(SyntaxNode node)
        => node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();

    // The member or local function a node sits in: the scope its locals are
    // known in. A type is no scope of locals.
    private static SyntaxNode? ScopeOf(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is BaseTypeDeclarationSyntax)
            {
                return null;
            }

            if (current is LocalFunctionStatementSyntax or MemberDeclarationSyntax)
            {
                return current;
            }
        }

        return null;
    }

    private static bool IsConst(SyntaxTokenList modifiers) => modifiers.Any(SyntaxKind.ConstKeyword);

    private static string? LiteralValue(ExpressionSyntax value)
    {
        return value is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
            ? literal.Token.ValueText
            : null;
    }

    private readonly record struct AliasDeclaration(SyntaxNode Owner, string Name, ExpressionSyntax Value);
}
