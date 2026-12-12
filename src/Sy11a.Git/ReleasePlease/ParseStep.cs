namespace Sy11a.Git.ReleasePlease;

// The result of one step of the grammar: the JavaScript returns either a node
// or an Error from every step of the grammar, and the port keeps both in one
// value. A step that carries an error is not a node, and a step that carries a
// node is not an error.
internal sealed class ParseStep
{
    private ParseStep(AstNode? node, string? errorMessage)
    {
        NodeOrNull = node;
        ErrorMessageOrNull = errorMessage;
    }

    // The step failed and carries the message of the error.
    public static ParseStep FromError(string errorMessage)
        => new(node: null, errorMessage: errorMessage);

    // The step succeeded and carries the node.
    public static ParseStep FromNode(AstNode node)
        => new(node: node, errorMessage: null);

    private AstNode? NodeOrNull { get; }

    private string? ErrorMessageOrNull { get; }

    // The step carries an error and not a node.
    public bool IsError => ErrorMessageOrNull is not null;

    // The node of the step; the step must not be an error.
    public AstNode Node => NodeOrNull ?? throw new InvalidOperationException("the step carries an error, not a node");

    // The message of the error; the step must be an error.
    public string ErrorMessage => ErrorMessageOrNull ?? throw new InvalidOperationException("the step carries a node, not an error");
}
