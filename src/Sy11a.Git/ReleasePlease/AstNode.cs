namespace Sy11a.Git.ReleasePlease;

// A node of the parse tree. The JavaScript node has a type, either a value or
// a list of children, and a position with a start and an end. The port keeps
// that shape: the value of a node with children is null and the children of a
// node with a value are null.
internal sealed class AstNode
{
    public AstNode(string type, string value, SourcePosition start)
    {
        Type = type;
        Value = value;
        Start = start;
    }

    public AstNode(string type, List<AstNode> children, SourcePosition start)
    {
        Type = type;
        Children = children;
        Start = start;
    }

    // The type of the node: 'message', 'summary', 'type', 'scope', 'text',
    // 'body', 'footer', 'token', 'separator', 'whitespace', 'newline',
    // 'breaking-change', ...
    public string Type { get; }

    // The text of a node without children; null for a node with children.
    public string? Value { get; internal set; }

    // The children of a node with children; null for a node without.
    public List<AstNode>? Children { get; }

    // The position where the node starts.
    public SourcePosition Start { get; }

    // The position where the node ends; the scanner sets it when it leaves
    // the node.
    public SourcePosition? End { get; internal set; }
}
