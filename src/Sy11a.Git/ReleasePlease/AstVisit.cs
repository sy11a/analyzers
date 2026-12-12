// Port of unist-util-visit 2.0.3 and unist-util-visit-parents 3.1.1 (MIT
// License, Copyright (c) Titus Wormer), the index.js of both packages.
// The full licence text is in THIRD-PARTY-NOTICES.md.

namespace Sy11a.Git.ReleasePlease;

// The walk of the parse tree, the way release-please uses it: pre-order, and
// every visitor returns undefined, so the walk visits every node and never
// stops early. The JavaScript also knows SKIP, EXIT, the reverse order and
// the index of a node; release-please uses none of them, so the port does not
// carry them.
internal static class AstVisit
{
    // `visitParents`: the visitor of a node gets the node and its ancestors,
    // from the root to the parent of the node. The list of the ancestors is
    // the one the JavaScript hands over: the children of a node share it, so
    // a visitor that pops from it shortens the list the later siblings see.
    public static void VisitParents(AstNode? tree, IReadOnlyCollection<string>? types, Action<AstNode, List<AstNode>> visitor)
    {
        if (tree is null)
        {
            return;
        }

        Walk(tree, [], types, visitor);
    }

    // `visit`: the visitor of a node gets the node only.
    public static void Visit(AstNode? tree, IReadOnlyCollection<string>? types, Action<AstNode> visitor)
    {
        if (tree is null)
        {
            return;
        }

        Walk(tree, [], types, (node, _) => visitor(node));
    }

    // `factory`: the walk of one node and of its children. The parents are
    // the ancestors of the node, the list the parent of the node handed over.
    private static void Walk(AstNode node, List<AstNode> parents, IReadOnlyCollection<string>? types, Action<AstNode, List<AstNode>> visitor)
    {
        // `grandparents = parents.concat(node)`: the ancestors of the
        // children, made once, when the node is entered, before its visitor
        // runs. Every child of the node gets this very list.
        List<AstNode> grandparents = [.. parents, node];

        // `!test || is(node, index, parent)`: a test of no type matches every
        // node, a test of types matches the nodes of those types.
        if (types?.Contains(node.Type, StringComparer.Ordinal) is not false)
        {
            visitor(node, parents);
        }

        List<AstNode>? children = node.Children;
        if (children is null)
        {
            return;
        }

        // The JavaScript walks the children by index and reads the length of
        // the list on every step.
        for (int offset = 0; offset < children.Count; offset++)
        {
            Walk(children[offset], grandparents, types, visitor);
        }
    }
}
