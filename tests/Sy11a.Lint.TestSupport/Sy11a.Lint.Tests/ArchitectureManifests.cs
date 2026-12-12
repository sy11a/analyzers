namespace Sy11a.Lint.Tests;

/// <summary>
/// Architecture manifests for test repositories that consume the packed Sy11a.Analyzers. Linked into
/// Sy11a.Analyzers.Tests and Sy11a.Test.EndToEndTests, so every package consumer in the tests gets the same text.
/// </summary>
public static class ArchitectureManifests
{
    /// <summary>
    /// The manifest every consumer repository needs (0003 R-036), at its root where the package's upward search finds
    /// it: one module covering every namespace (the global one included) and one rule allowing it, so the SYA dependency
    /// rules leave the fixtures building exactly as they did before the manifest was required.
    /// </summary>
    public const string AllowEverything = """
        version: 1
        modules:
          everything: ["<global>", "*.*"]
        rules:
          - from: "*"
            to: [everything]
            principle: fixture-allows-everything
        """;
}
