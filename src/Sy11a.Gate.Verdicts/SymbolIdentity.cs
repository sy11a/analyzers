using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Gate.Verdicts;

// Resolves the member a finding sits in, the documentation comment ID Roslyn
// assigns it, and the SHA-256 hash the gate uses to detect token changes
// (case 0006 R-080, R-081).
//
// `ContainingSymbol` walks ancestors of the token at `position` until one of
// the member-or-type shapes matches, then resolves its declared symbol. An
// accessor, a local function and a lambda belong to their containing member
// (they have no doc ID of their own). A finding in a type but outside any
// member belongs to the type. A finding outside any type (a using
// directive, a namespace, an assembly attribute) has no symbol: the gate
// reports it without a verdict.
//
// `BodyHash` is the trivia-free SHA-256 hash Roslyn would compute for the
// member's declarations: tokens, preprocessor directives and disabled-text
// trivia in source order. A reformat or a comment edit keeps the hash; a
// token change expires it. Disabled text contributes the same token stream
// as active code, so the active and inactive branches of an `#if` give the
// same hash and a body produces one hash whatever preprocessor symbols
// are defined.
public static class SymbolIdentity
{
    public static ISymbol? ContainingSymbol(SemanticModel model, int position)
    {
        ArgumentNullException.ThrowIfNull(model);

        SyntaxTree? tree = model.SyntaxTree;
        if (tree is null)
        {
            return null;
        }

        SyntaxNode? root = tree.GetRoot(CancellationToken.None);
        if (!root.FullSpan.Contains(position))
        {
            return null;
        }

        // A position inside trivia (a comment, whitespace, a directive, the
        // leading or trailing trivia of a token) has no member: FindNode
        // would otherwise return the next enclosing non-trivia node and the
        // ancestor walk would mis-route a directive's `#` or a comment's
        // first character to the surrounding member. Restrict the lookup to
        // positions inside a token's `Span` (no leading or trailing trivia).
        if (!PositionIsInTokenSpan(root, position))
        {
            return null;
        }

        SyntaxNode? node = root.FindNode(TextSpan.FromBounds(position, position), getInnermostNodeForTie: true);
        SyntaxNode? current = node;
        while (current is not null)
        {
            ContainingResult found = ResolveContaining(current, model, position);
            if (found.IsStop)
            {
                return null;
            }

            if (found.Symbol is not null)
            {
                return found.Symbol;
            }

            current = current.Parent;
        }

        return null;
    }

    // True when `position` is inside some descendant token's source span
    // (the span excludes leading and trailing trivia). A position outside
    // any token's span is trivia: whitespace, a comment, a preprocessor
    // directive, or any leading/trailing trivia of a token. `FindToken`
    // returns the token whose FullSpan contains `position` (a position
    // between two tokens falls on one of them); the subsequent Span check
    // excludes positions that sit in trivia.
    private static bool PositionIsInTokenSpan(SyntaxNode root, int position)
    {
        SyntaxToken token = root.FindToken(position);
        return token.Span.Contains(position);
    }

    public static string? DocumentationId(ISymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return DocumentationCommentId.CreateDeclarationId(symbol);
    }

    public static string BodyHash(ISymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        SyntaxNode[] nodes = ResolveHashNodes(symbol);
        Array.Sort(nodes, static (a, b) => CompareNodes(a, b));

        using MemoryStream buffer = new();
        foreach (SyntaxNode node in nodes)
        {
            AppendNodeHash(node, buffer);
        }

        buffer.Position = 0;
        Span<byte> hash = stackalloc byte[32];
        _ = SHA256.HashData(buffer, hash);
        return "sha256:" + Convert.ToHexStringLower(hash);
    }

    public static SymbolKey? KeyAt(SemanticModel model, int position)
    {
        ISymbol? symbol = ContainingSymbol(model, position);
        if (symbol is null)
        {
            return null;
        }

        string? id = DocumentationId(symbol);
        if (id is null)
        {
            return null;
        }

        return new SymbolKey(id, BodyHash(symbol));
    }

    // One step of the ancestor walk in `ContainingSymbol`. `IsStop`
    // returns null (a namespace or the compilation unit). A null
    // `Symbol` and a false `IsStop` mean "walk up" (an accessor, a
    // local function or a lambda belong to their containing member).
    private static ContainingResult ResolveContaining(SyntaxNode current, SemanticModel model, int position)
    {
        return current switch
        {
            BaseMethodDeclarationSyntax method => ContainingResult.For(model.GetDeclaredSymbol(method, CancellationToken.None)),
            AccessorDeclarationSyntax => ContainingResult.WalkUp,
            LocalFunctionStatementSyntax => ContainingResult.WalkUp,
            AnonymousFunctionExpressionSyntax => ContainingResult.WalkUp,
            BasePropertyDeclarationSyntax property => ContainingResult.For(model.GetDeclaredSymbol(property, CancellationToken.None)),
            BaseFieldDeclarationSyntax field => ContainingResult.For(DeclaredFieldSymbol(field, model, position)),
            EnumMemberDeclarationSyntax member => ContainingResult.For(model.GetDeclaredSymbol(member, CancellationToken.None)),
            DelegateDeclarationSyntax delegateDecl => ContainingResult.For(model.GetDeclaredSymbol(delegateDecl, CancellationToken.None)),
            BaseTypeDeclarationSyntax type => ContainingResult.For(model.GetDeclaredSymbol(type, CancellationToken.None)),
            BaseNamespaceDeclarationSyntax => ContainingResult.Stop,
            CompilationUnitSyntax => ContainingResult.Stop,
            _ => ContainingResult.WalkUp,
        };
    }

    // A field's `GetDeclaredSymbol` returns a per-declarator IFieldSymbol;
    // the verdict table needs one symbol per member, so we resolve the
    // declarator that contains `position` and fall back to the first when
    // the finding sits on the type or an attribute.
    private static ISymbol? DeclaredFieldSymbol(BaseFieldDeclarationSyntax field, SemanticModel model, int position)
    {
        SeparatedSyntaxList<VariableDeclaratorSyntax> declarators = field.Declaration.Variables;
        if (declarators.Count is 0)
        {
            return null;
        }

        foreach (VariableDeclaratorSyntax declarator in declarators)
        {
            if (declarator.Span.Contains(position))
            {
                return model.GetDeclaredSymbol(declarator, CancellationToken.None);
            }
        }

        return model.GetDeclaredSymbol(declarators[0], CancellationToken.None);
    }

    // Every declaring syntax reference of the symbol, with `VariableDeclaratorSyntax`
    // replaced by the enclosing `BaseFieldDeclarationSyntax` so the hash is
    // one per member, not one per declarator. A partial method, property or
    // indexer lives in two places (a definition in one file and an
    // implementation in another); both parts are included so the two
    // sides always hash the same.
    private static SyntaxNode[] ResolveHashNodes(ISymbol symbol)
    {
        HashSet<(SyntaxTree Tree, TextSpan Span)> seen = [];
        List<SyntaxNode> nodes = [];
        foreach (ISymbol part in PartialParts(symbol))
        {
            foreach (SyntaxReference reference in part.DeclaringSyntaxReferences)
            {
                SyntaxNode node = reference.GetSyntax(CancellationToken.None);
                SyntaxNode effective = node switch
                {
                    VariableDeclaratorSyntax declarator when
                        declarator.Parent is VariableDeclarationSyntax declaration &&
                        declaration.Parent is BaseFieldDeclarationSyntax field => field,
                    _ => node,
                };

                if (seen.Add((effective.SyntaxTree, effective.Span)))
                {
                    nodes.Add(effective);
                }
            }
        }

        return [.. nodes];
    }

    // The symbol plus its partial definition and partial implementation
    // parts, when any are non-null. Types already cover both parts in
    // `DeclaringSyntaxReferences`, so the partial pair is a no-op for them.
    private static IEnumerable<ISymbol> PartialParts(ISymbol symbol)
    {
        yield return symbol;

        if (symbol is IMethodSymbol method)
        {
            if (method.PartialDefinitionPart is { } definition)
            {
                yield return definition;
            }

            if (method.PartialImplementationPart is { } implementation)
            {
                yield return implementation;
            }
        }
        else if (symbol is IPropertySymbol property)
        {
            if (property.PartialDefinitionPart is { } definition)
            {
                yield return definition;
            }

            if (property.PartialImplementationPart is { } implementation)
            {
                yield return implementation;
            }
        }
    }

    private static int CompareNodes(SyntaxNode left, SyntaxNode right)
    {
        string leftPath = left.SyntaxTree.FilePath ?? string.Empty;
        string rightPath = right.SyntaxTree.FilePath ?? string.Empty;
        int path = string.CompareOrdinal(leftPath, rightPath);
        return path is not 0 ? path : left.SpanStart.CompareTo(right.SpanStart);
    }

    private static void AppendNodeHash(SyntaxNode node, MemoryStream buffer)
    {
        TextSpan nodeSpan = node.Span;
        foreach (SyntaxToken token in node.DescendantTokens())
        {
            foreach (SyntaxTrivia trivia in token.LeadingTrivia)
            {
                AppendTrivia(trivia, nodeSpan, buffer);
            }

            AppendText(token.Text, buffer);

            foreach (SyntaxTrivia trivia in token.TrailingTrivia)
            {
                AppendTrivia(trivia, nodeSpan, buffer);
            }
        }
    }

    private static void AppendTrivia(SyntaxTrivia trivia, TextSpan nodeSpan, MemoryStream buffer)
    {
        // Trivia outside the node's span (the first token's leading
        // trivia, the last token's trailing trivia) is not part of the
        // member.
        if (!nodeSpan.Contains(trivia.Span))
        {
            return;
        }

        if (trivia.IsDirective)
        {
            AppendDirectiveText(trivia, buffer);
        }
        else if (trivia.IsKind(SyntaxKind.DisabledTextTrivia))
        {
            AppendDisabledText(trivia, buffer);
        }
    }

    private static void AppendDirectiveText(SyntaxTrivia trivia, MemoryStream buffer)
    {
        SyntaxNodeOrToken structure = trivia.GetStructure();
        SyntaxNode? node = structure.AsNode();
        if (node is null)
        {
            return;
        }

        foreach (SyntaxToken token in node.DescendantTokens())
        {
            AppendText(token.Text, buffer);
        }
    }

    // Disabled text contributes the same token stream as active code:
    // tokens from `SyntaxFactory.ParseTokens` (skipping the trailing
    // end-of-file token), with trivia ignored. That way the active
    // and inactive branches of an `#if` give the same hash and a body
    // hashes once whatever preprocessor symbols are defined.
    private static void AppendDisabledText(SyntaxTrivia trivia, MemoryStream buffer)
    {
        foreach (SyntaxToken token in SyntaxFactory.ParseTokens(trivia.ToString()))
        {
            if (token.IsKind(SyntaxKind.EndOfFileToken))
            {
                continue;
            }

            AppendText(token.Text, buffer);
        }
    }

    private static void AppendText(string text, MemoryStream buffer)
    {
        if (text.Length is 0)
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(text);
        buffer.Write(bytes, 0, bytes.Length);
        buffer.WriteByte((byte)'\n');
    }

    // One step of the ancestor walk. `Stop` returns null (a namespace or
    // the compilation unit); a non-null `Symbol` is the answer; a null
    // `Symbol` and `IsStop == false` walks up (an accessor, a local
    // function or a lambda belong to their containing member).
    private readonly struct ContainingResult
    {
        public static readonly ContainingResult WalkUp = new(isStop: false, symbol: null);
        public static readonly ContainingResult Stop = new(isStop: true, symbol: null);

        private ContainingResult(bool isStop, ISymbol? symbol)
        {
            IsStop = isStop;
            Symbol = symbol;
        }

        public bool IsStop { get; }

        public ISymbol? Symbol { get; }

        public static ContainingResult For(ISymbol? symbol) => new(isStop: false, symbol: symbol);
    }
}