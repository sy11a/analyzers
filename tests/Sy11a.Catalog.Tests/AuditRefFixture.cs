using System.Globalization;
using System.Text.Json;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The audit command's revision runs over two corpus files. The local corpus (<c>basic</c>, <c>cloned</c>, <c>norref</c>)
/// is read with <c>--no-fetch</c> and <c>--at</c>. The fetch corpus is read with the fetch (#913, #933): <c>cloned</c>
/// pinned to the bare repository's https URL on a loopback <see cref="HttpsGitServer"/> and to the commit pushed there,
/// <c>deadremote</c> pinned to a port nothing listens on, <c>unpinned</c> with no url and commit, and <c>wrongcommit</c>
/// pinned to a commit the host does not have. The test CA reaches the audit's git through the global config
/// <c>.gitconfig</c> of the child's own <c>HOME</c>, the one place the fetch reads a global config from (#1446); the home
/// links the operator's <c>.nuget</c> and <c>.dotnet</c>, so the audit's build restores as it would under the real home.
/// No switch of the gate is changed for the test.
/// </summary>
public sealed class AuditRefFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly AuditFixture _helper = new();
    private HttpsGitServer? _server;
    private Dictionary<string, string> _environment = [with(StringComparer.Ordinal)];

    internal string InitialSha { get; private set; } = string.Empty;

    internal string PushedSha { get; private set; } = string.Empty;

    internal string BasicOldSha { get; private set; } = string.Empty;

    internal string BasicNewSha { get; private set; } = string.Empty;

    internal JsonDocument NoFetchRun { get; private set; } = null!;

    internal JsonDocument FetchRun { get; private set; } = null!;

    internal JsonDocument AllRun { get; private set; } = null!;

    internal JsonDocument AtRun { get; private set; } = null!;

    internal JsonDocument NoFetchAfterManualFetchRun { get; private set; } = null!;

    internal string OriginHeadAfterFetch { get; private set; } = string.Empty;

    internal bool CloneHoldsPushedAfterFetch { get; private set; }

    internal IReadOnlyList<string> RequestedPaths { get; private set; } = [];

    internal string[] FetchRepositoriesLeft { get; private set; } = [];

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (string localCorpus, string fetchCorpus) = await CreateRepositoriesAndCorporaAsync(cancellationToken);
        string clonePath = _temp.Combine("repos", "cloned");
        string basicPath = _temp.Combine("repos", "basic");

        NoFetchRun = await RunAuditAsync(localCorpus, "noFetch.json", cancellationToken, "--no-fetch", "--only", "cloned");

        FetchRun = await RunAuditAsync(fetchCorpus, "fetch.json", cancellationToken);
        RequestedPaths = _server!.RequestedPaths;
        FetchRepositoriesLeft = _helper.ListTempDirectories("sy11a-catalog-fetch-*");
        OriginHeadAfterFetch = (await GitAsync(clonePath, cancellationToken, "rev-parse", "origin/HEAD")).Trim();
        CloneHoldsPushedAfterFetch = (await _helper.RunAsync("git", ["-C", clonePath, "cat-file", "-e", PushedSha], cancellationToken)).ExitCode is 0;

        string allOutput = _temp.Combine("out", "all.json");
        AllRun = await RunAuditAsync(localCorpus, "all.json", cancellationToken, "--no-fetch");

        // The fixture fetches itself, with plain git outside the gate, so a --no-fetch run reads the pushed commit.
        _ = await GitAsync(clonePath, cancellationToken, "fetch", "--quiet");
        NoFetchAfterManualFetchRun = await RunAuditAsync(localCorpus, "noFetchAfterManualFetch.json", cancellationToken, "--no-fetch", "--only", "cloned");

        _ = await GitAsync(basicPath, cancellationToken, "-c", "user.name=audit-test", "-c", "user.email=audit-test@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "later");
        BasicNewSha = (await GitAsync(basicPath, cancellationToken, "rev-parse", "HEAD")).Trim();

        AtRun = await RunAuditAsync(localCorpus, "at.json", cancellationToken, "--only", "basic", "--at", allOutput);
    }

    // The repositories (basic, the bare host, its clone, a pusher that pushed one commit and holds one it never pushed,
    // a dead-remote clone), the https server over them, and the two corpus files.
    private async Task<(string LocalCorpus, string FetchCorpus)> CreateRepositoriesAndCorporaAsync(CancellationToken cancellationToken)
    {
        string reposPath = _temp.Combine("repos");
        string basicPath = _temp.Combine("repos", "basic");
        string barePath = _temp.Combine("repos", "bare.git");
        string clonePath = _temp.Combine("repos", "cloned");
        string pusherPath = _temp.Combine("repos", "pusher");
        string deadRemotePath = _temp.Combine("repos", "dead-remote");

        BasicOldSha = await _helper.CreateRepositoryAsync("basic", basicPath, cancellationToken);
        InitialSha = BasicOldSha;
        _ = await GitAsync(_temp.Path, cancellationToken, "clone", "--quiet", "--bare", basicPath, barePath);
        _ = await GitAsync(_temp.Path, cancellationToken, "clone", "--quiet", barePath, clonePath);
        _ = await GitAsync(_temp.Path, cancellationToken, "clone", "--quiet", basicPath, deadRemotePath);
        _ = await GitAsync(deadRemotePath, cancellationToken, "remote", "set-url", "origin", _temp.Combine("repos", "does-not-exist.git"));
        _ = await GitAsync(_temp.Path, cancellationToken, "clone", "--quiet", barePath, pusherPath);

        _ = await GitAsync(pusherPath, cancellationToken, "-c", "user.name=audit-test", "-c", "user.email=audit-test@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "pushed");
        PushedSha = (await GitAsync(pusherPath, cancellationToken, "rev-parse", "HEAD")).Trim();
        _ = await GitAsync(pusherPath, cancellationToken, "push", "--quiet", "origin", "HEAD");
        _ = await GitAsync(pusherPath, cancellationToken, "-c", "user.name=audit-test", "-c", "user.email=audit-test@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "never pushed");
        string unpushedSha = (await GitAsync(pusherPath, cancellationToken, "rev-parse", "HEAD")).Trim();

        string caFile = _temp.Combine("ca.pem");
        _server = HttpsGitServer.Start(reposPath, caFile);
        _ = _temp.WriteFile(Path.Combine("home", ".gitconfig"), "[http]\n\tsslCAInfo = " + caFile + "\n");
        _environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = LinkHomeDotnetState(_temp.Combine("home")) };
        return WriteCorpora(basicPath, clonePath, deadRemotePath, _server.UrlOf("bare.git"), unpushedSha);
    }

    // The child's home: the operator's NuGet state (packages, its config and credential plugins) and dotnet state are linked
    // in from the real home, so only the git config differs.
    private static string LinkHomeDotnetState(string home)
    {
        string realHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string name in (string[])[".nuget", ".dotnet"])
        {
            string real = Path.Combine(realHome, name);
            if (Directory.Exists(real))
            {
                _ = Directory.CreateSymbolicLink(Path.Combine(home, name), real);
            }
        }

        return home;
    }

    private (string LocalCorpus, string FetchCorpus) WriteCorpora(
        string basicPath, string clonePath, string deadRemotePath, string bareUrl, string unpushedSha)
    {
        string localCorpus = _temp.WriteFile(
            "corpus.json",
            $$"""
            {
              "schemaVersion": 2,
              "repositories": [
                { "name": "basic", "path": {{JsonSerializer.Serialize(basicPath)}}, "ref": "HEAD", "projects": ["Basic.csproj"] },
                { "name": "cloned", "path": {{JsonSerializer.Serialize(clonePath)}}, "ref": "origin/HEAD", "projects": ["Basic.csproj"] },
                { "name": "norref", "path": {{JsonSerializer.Serialize(basicPath)}}, "ref": "no-such-ref", "projects": ["Basic.csproj"] }
              ]
            }
            """);
        string fetchCorpus = _temp.WriteFile(
            "fetch-corpus.json",
            $$"""
            {
              "schemaVersion": 2,
              "repositories": [
                { "name": "cloned", "path": {{JsonSerializer.Serialize(clonePath)}}, "ref": "origin/HEAD", "url": {{JsonSerializer.Serialize(bareUrl)}}, "commit": "{{PushedSha}}", "projects": ["Basic.csproj"] },
                { "name": "deadremote", "path": {{JsonSerializer.Serialize(deadRemotePath)}}, "ref": "origin/HEAD", "url": "https://127.0.0.1:1/dead.git", "commit": "{{PushedSha}}", "projects": ["Basic.csproj"] },
                { "name": "unpinned", "path": {{JsonSerializer.Serialize(clonePath)}}, "ref": "origin/HEAD", "projects": ["Basic.csproj"] },
                { "name": "wrongcommit", "path": {{JsonSerializer.Serialize(clonePath)}}, "ref": "origin/HEAD", "url": {{JsonSerializer.Serialize(bareUrl)}}, "commit": "{{unpushedSha}}", "projects": ["Basic.csproj"] }
              ]
            }
            """);
        return (localCorpus, fetchCorpus);
    }

    public async ValueTask DisposeAsync()
    {
        NoFetchRun?.Dispose();
        FetchRun?.Dispose();
        AllRun?.Dispose();
        AtRun?.Dispose();
        NoFetchAfterManualFetchRun?.Dispose();
        _server?.Dispose();

        _temp.Dispose();
        await _helper.DisposeAsync();
    }

    private async Task<JsonDocument> RunAuditAsync(string corpus, string outputName, CancellationToken cancellationToken, params string[] extraArguments)
    {
        string output = _temp.Combine("out", outputName);
        string generator = Path.Combine(AppContext.BaseDirectory, "Sy11a.Catalog.dll");
        (int exitCode, string stdout, string stderr) = await _helper.RunAsync(
            "dotnet", [generator, "audit", "--corpus", corpus, "--output", output, .. extraArguments], cancellationToken, _environment);
        Assert.True(exitCode is 0, string.Create(CultureInfo.InvariantCulture, $"audit {outputName}: exit {exitCode}{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}"));
        return JsonDocument.Parse(await File.ReadAllBytesAsync(output, cancellationToken));
    }

    private async Task<string> GitAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        (int exitCode, string stdout, string stderr) = await _helper.RunAsync("git", ["-C", workingDirectory, .. arguments], cancellationToken);
        Assert.True(exitCode is 0, $"git {string.Join(' ', arguments)}: {stderr}");
        return stdout;
    }
}
