using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Packs src/Sy11a.Templates once into a feed outside the repository and installs it into a private dotnet CLI home, so the
/// user's template store stays untouched; <see cref="Environment"/> points <c>dotnet new</c> at that home.
/// </summary>
public sealed class TemplatePackage : IAsyncLifetime
{
    private readonly PackedPolicy _policy;
    private readonly string _root = Path.Combine(E2eRoot.Path, "sy11a-templates-" + Guid.NewGuid().ToString("N"));

    public TemplatePackage(PackedPolicy policy) => _policy = policy;

    private string CliHome => Path.Combine(_root, "cli-home");

    public IReadOnlyDictionary<string, string> Environment
        => new Dictionary<string, string>(StringComparer.Ordinal) { ["DOTNET_CLI_HOME"] = CliHome };

    public async ValueTask InitializeAsync()
    {
        string feed = Path.Combine(_root, "feed");
        _ = Directory.CreateDirectory(feed);
        _ = Directory.CreateDirectory(CliHome);
        // Both commands run in the repository, under its global.json: the store is installed for the SDK the consumers use.
        string repository = FindRepositoryRoot();
        await _policy.RunDotnetAsync(repository, ["pack", "src/Sy11a.Templates", "-o", feed], "dotnet pack src/Sy11a.Templates", environment: null, TestContext.Current.CancellationToken);
        string package = Assert.Single(Directory.GetFiles(feed, "Sy11a.Templates.*.nupkg"));
        await _policy.RunDotnetAsync(repository, ["new", "install", package], "dotnet new install " + package, Environment, TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }
}
