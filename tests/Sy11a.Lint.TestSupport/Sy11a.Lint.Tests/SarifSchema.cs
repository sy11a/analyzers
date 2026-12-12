using Json.Schema;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The SARIF schema is registered globally by id, so it must be loaded once per process.
/// </summary>
public static class SarifSchema
{
    public static readonly JsonSchema Instance = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "assets", "schemastore-sarif-2.1.0.json")));
}
