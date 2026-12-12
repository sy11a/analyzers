using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Suppressors;

// #987: one item of the suppression pipeline: a reported diagnostic of the
// suppressed id, the nearest node of the kind the suppressor judges around
// its location, and the semantic model of that node's tree.
//
// The members are written out rather than positional: a positional record
// struct gets init-only properties, and the compiler needs
// System.Runtime.CompilerServices.IsExternalInit for those. netstandard2.0
// has no such type, and the copy in Microsoft.CodeAnalysis.dll is internal.
internal readonly record struct SuppressionCandidate<TNode>
    where TNode : SyntaxNode
{
    public SuppressionCandidate(Diagnostic diagnostic, TNode node, SemanticModel model)
    {
        Diagnostic = diagnostic;
        Node = node;
        Model = model;
    }

    public Diagnostic Diagnostic { get; }

    public TNode Node { get; }

    public SemanticModel Model { get; }
}
