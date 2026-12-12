using System.Diagnostics;
using System.Text.Json;
using Sy11a.Lint.Tests;

namespace Sy11a.Catalog.Tests;

public sealed class AuditFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly Lazy<string> _workingCopy;

    public AuditFixture()
    {
        _workingCopy = new Lazy<string>(() =>
        {
            string copy = _temp.Combine("tree");
            RepositoryCopy.Create(RepositoryRoot, copy);
            return copy;
        });
    }

    // The child processes get this directory as TMPDIR (Path.GetTempPath honours it on
    // Linux), so each fixture sees only the `sy11a-catalog-audit-*` directories of its
    // own runs. Other audit fixtures run in parallel and write theirs elsewhere (#154).
    private string ProcessTempPath => _temp.Combine("tmp");

    internal string RepositoryRoot { get; } = FindRepositoryRoot();

    internal static string BasicSourcePath => Path.Combine(AppContext.BaseDirectory, "fixtures", "audit", "basic", "Widget.cs");

    internal string BasicRepositoryPath => _temp.Combine("repos", "basic");

    internal string BrokenRepositoryPath => _temp.Combine("repos", "broken");

    internal string BasicSha { get; private set; } = string.Empty;

    internal string BrokenSha { get; private set; } = string.Empty;

    internal int ExitCode { get; private set; }

    internal string Stdout { get; private set; } = string.Empty;

    internal string Stderr { get; private set; } = string.Empty;

    internal byte[] FirstBytes { get; private set; } = [];

    internal byte[] SecondBytes { get; private set; } = [];

    internal byte[] OnlyBytes { get; private set; } = [];

    internal JsonDocument Audit { get; private set; } = null!;

    internal JsonDocument Only { get; private set; } = null!;

    internal int RefusalExitCode { get; private set; }

    internal string RefusalStderr { get; private set; } = string.Empty;

    internal string RefusalOutsidePath { get; private set; } = string.Empty;

    internal string BasicStatusAfter { get; private set; } = string.Empty;

    internal string BrokenStatusAfter { get; private set; } = string.Empty;

    internal string BasicHeadAfter { get; private set; } = string.Empty;

    internal string BrokenHeadAfter { get; private set; } = string.Empty;

    internal string[] LeftoverTempDirectories { get; private set; } = [];

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        BasicSha = await CreateRepositoryAsync("basic", BasicRepositoryPath, cancellationToken);
        BrokenSha = await CreateRepositoryAsync("broken", BrokenRepositoryPath, cancellationToken);

        string corpus = _temp.WriteFile(
            "corpus.json",
            $$"""
            {
              "schemaVersion": 2,
              "repositories": [
                { "name": "basic", "path": {{JsonSerializer.Serialize(BasicRepositoryPath)}}, "ref": "HEAD", "projects": ["Basic.csproj"] },
                { "name": "broken", "path": {{JsonSerializer.Serialize(BrokenRepositoryPath)}}, "ref": "HEAD", "projects": ["Broken.csproj"] },
                { "name": "missing", "path": {{JsonSerializer.Serialize(_temp.Combine("repos", "does-not-exist"))}}, "ref": "HEAD", "solution": "Missing.slnx" }
              ]
            }
            """);

        string[] before = ListAuditTempDirectories();
        string generator = Path.Combine(AppContext.BaseDirectory, "Sy11a.Catalog.dll");
        string firstOutput = _temp.Combine("out", "first.json");
        string secondOutput = _temp.Combine("out", "second.json");
        string onlyOutput = _temp.Combine("out", "only.json");

        (int ExitCode, string Stdout, string Stderr) first = await RunAsync("dotnet", [generator, "audit", "--corpus", corpus, "--no-fetch", "--output", firstOutput], cancellationToken);
        ExitCode = first.ExitCode;
        Stdout = first.Stdout;
        Stderr = first.Stderr;
        if (first.ExitCode is not 0)
        {
            return;
        }

        (int ExitCode, string Stdout, string Stderr) second = await RunAsync("dotnet", [generator, "audit", "--corpus", corpus, "--no-fetch", "--output", secondOutput], cancellationToken);
        Assert.Equal(0, second.ExitCode);
        (int ExitCode, string Stdout, string Stderr) only = await RunAsync("dotnet", [generator, "audit", "--corpus", corpus, "--no-fetch", "--output", onlyOutput, "--only", "basic"], cancellationToken);
        Assert.Equal(0, only.ExitCode);

        LeftoverTempDirectories = [.. ListAuditTempDirectories().Except(before, StringComparer.Ordinal)];

        BasicStatusAfter = (await RunAsync("git", ["-C", BasicRepositoryPath, "status", "--porcelain", "--ignored"], cancellationToken)).Stdout;
        BrokenStatusAfter = (await RunAsync("git", ["-C", BrokenRepositoryPath, "status", "--porcelain", "--ignored"], cancellationToken)).Stdout;
        BasicHeadAfter = (await RunAsync("git", ["-C", BasicRepositoryPath, "rev-parse", "HEAD"], cancellationToken)).Stdout.Trim();
        BrokenHeadAfter = (await RunAsync("git", ["-C", BrokenRepositoryPath, "rev-parse", "HEAD"], cancellationToken)).Stdout.Trim();

        FirstBytes = await File.ReadAllBytesAsync(firstOutput, cancellationToken);
        SecondBytes = await File.ReadAllBytesAsync(secondOutput, cancellationToken);
        OnlyBytes = await File.ReadAllBytesAsync(onlyOutput, cancellationToken);
        Audit = JsonDocument.Parse(FirstBytes);
        Only = JsonDocument.Parse(OnlyBytes);

        await RunWriteRefusalAsync(corpus, generator, cancellationToken);
    }

    // The refusal arm of the command itself (#830): the audit loop ran, and a
    // link on a segment of the output path still ends the run — the shared
    // wording on stderr, exit 2, and no report through the link.
    private async Task RunWriteRefusalAsync(string corpus, string generator, CancellationToken cancellationToken)
    {
        string refusalOutside = _temp.Combine("audit-refusal-out");
        _ = Directory.CreateDirectory(refusalOutside);
        _ = Directory.CreateSymbolicLink(Path.Combine(_workingCopy.Value, "out-link"), refusalOutside);
        (int ExitCode, string Stdout, string Stderr) refusal = await RunAsync(
            "dotnet", [generator, "audit", "--corpus", corpus, "--no-fetch", "--output", "out-link/audit.json"], cancellationToken);
        RefusalExitCode = refusal.ExitCode;
        RefusalStderr = refusal.Stderr;
        RefusalOutsidePath = refusalOutside;
    }

    public ValueTask DisposeAsync()
    {
        Audit?.Dispose();
        Only?.Dispose();
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private string[] ListAuditTempDirectories() => ListTempDirectories("sy11a-catalog-audit-*");

    // The directories of the given pattern in the TMPDIR of this fixture's child processes.
    internal string[] ListTempDirectories(string pattern) =>
        Directory.GetDirectories(Directory.CreateDirectory(ProcessTempPath).FullName, pattern);

    internal async Task<string> CreateRepositoryAsync(string fixtureName, string target, CancellationToken cancellationToken)
    {
        TestDirectories.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "audit", fixtureName), target);
        _ = await GitAsync(target, cancellationToken, "init", "-q");
        _ = await GitAsync(target, cancellationToken, "config", "user.name", "audit-test");
        _ = await GitAsync(target, cancellationToken, "config", "user.email", "audit-test@example.invalid");
        _ = await GitAsync(target, cancellationToken, "add", "-A");
        _ = await GitAsync(target, cancellationToken, "commit", "-q", "-m", "fixture");
        return (await GitAsync(target, cancellationToken, "rev-parse", "HEAD")).Trim();
    }

    private async Task<string> GitAsync(string repository, CancellationToken cancellationToken, params string[] arguments)
    {
        (int ExitCode, string Stdout, string Stderr) result = await RunAsync("git", ["-C", repository, .. arguments], cancellationToken);
        Assert.True(result.ExitCode is 0, $"git {string.Join(' ', arguments)}: {result.Stderr}");
        return result.Stdout;
    }

    internal async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string fileName,
        string[] arguments,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ProcessStartInfo startInfo = new(fileName)
        {
            // The generator builds the tree it runs in: give `dotnet` its own copy of it.
            WorkingDirectory = fileName is "dotnet" ? _workingCopy.Value : RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        // Private to this fixture: NuGet Audit reads the vulnerability data through the http cache on every restore, and
        // a cache shared with other test runs fails with "being used by another process" under load (#399).
        startInfo.Environment["NUGET_HTTP_CACHE_PATH"] = _temp.Combine("http-cache");
        startInfo.Environment["TMPDIR"] = Directory.CreateDirectory(ProcessTempPath).FullName;
        foreach (KeyValuePair<string, string> variable in environment ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            startInfo.Environment[variable.Key] = variable.Value;
        }

        using Process process = Process.Start(startInfo)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TierTimeout.CommandBound);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        return (process.ExitCode, await stdout, await stderr);
    }

    internal static string FindRepositoryRoot() => Sy11a.Lint.Tests.RepositoryRoot.Find();
}
