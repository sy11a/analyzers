namespace Sy11a.Lint.Tests;

/// <summary>
/// One entry of a SARIF result's <c>suppressions</c> array, shaped as the C# compiler writes it.
/// </summary>
internal sealed record DiagSuppression(string? SuppressionType, string? Justification = null)
{
    public static DiagSuppression Pragma { get; } = new("Pragma Directive");

    public static DiagSuppression SuppressMessage { get; } = new("SuppressMessageAttribute", "x");

    public static DiagSuppression Suppressor(string id) =>
        new($"DiagnosticSuppressor {{ Suppression Id: {id}, Suppression Justification: y }}");
}
