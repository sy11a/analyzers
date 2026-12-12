using System.Text.Json;

namespace Sy11a.Catalog.Tests;

public sealed class AuditPolicyFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly AuditFixture _helper = new();

    internal int ExitCode { get; private set; }

    internal string Output { get; private set; } = string.Empty;

    internal JsonDocument Audit { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string policyPath = _temp.Combine("repos", "policy");
        string xunitPath = _temp.Combine("repos", "xunittests");
        _ = await _helper.CreateRepositoryAsync("policy", policyPath, cancellationToken);
        _ = await _helper.CreateRepositoryAsync("xunittests", xunitPath, cancellationToken);

        string corpus = _temp.WriteFile(
            "corpus.json",
            $$"""
            {
              "schemaVersion": 2,
              "repositories": [
                { "name": "policy", "path": {{JsonSerializer.Serialize(policyPath)}}, "ref": "HEAD", "projects": ["Policy.csproj"] },
                { "name": "xunittests", "path": {{JsonSerializer.Serialize(xunitPath)}}, "ref": "HEAD", "projects": ["XunitTests.csproj"] }
              ]
            }
            """);

        string output = _temp.Combine("out", "policy.json");
        string generator = Path.Combine(AppContext.BaseDirectory, "Sy11a.Catalog.dll");
        (int ExitCode, string Stdout, string Stderr) run = await _helper.RunAsync(
            "dotnet", [generator, "audit", "--policy", "--no-fetch", "--corpus", corpus, "--output", output], cancellationToken);
        ExitCode = run.ExitCode;
        Output = run.Stdout + Environment.NewLine + run.Stderr;
        if (run.ExitCode is 0)
        {
            Audit = JsonDocument.Parse(await File.ReadAllBytesAsync(output, cancellationToken));
        }
    }

    public async ValueTask DisposeAsync()
    {
        Audit?.Dispose();
        _temp.Dispose();
        await _helper.DisposeAsync();
    }
}
