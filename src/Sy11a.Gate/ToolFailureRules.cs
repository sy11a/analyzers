namespace Sy11a.Gate;

/// <summary>The compiler-reported ids whose presence means the gate could not trust the
/// check (a failed source generator, analyzer or other tooling-side problem).</summary>
public static class ToolFailureRules
{
    public static IReadOnlyList<string> Ids { get; } =
    [
        "AD0001",
        "CS8032",
        "CS9057",
        "CS8784",
        "CS8785",
    ];

    public static bool Contains(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Ids.Contains(id, StringComparer.OrdinalIgnoreCase);
    }
}
