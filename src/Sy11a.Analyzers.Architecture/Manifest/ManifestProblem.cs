using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestProblem
{
    public ManifestProblem(string message, LinePositionSpan span)
    {
        Message = message;
        Span = span;
    }

    public string Message { get; }

    public LinePositionSpan Span { get; }
}
