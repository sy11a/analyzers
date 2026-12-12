using System.Diagnostics;
using System.Text.Json;
using Sy11a.Lint.Tests;

namespace Sy11a.Catalog.Tests;

public sealed class GenerateFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly Lazy<string> _workingCopy;

    public GenerateFixture()
    {
        _workingCopy = new Lazy<string>(() =>
        {
            string copy = _temp.Combine("tree");
            RepositoryCopy.Create(RepositoryRoot, copy);
            return copy;
        });
    }

    internal string RepositoryRoot { get; } = Sy11a.Lint.Tests.RepositoryRoot.Find();

    internal string FirstOutputPath => _temp.Combine("first", "rules.json");

    internal string SecondOutputPath => _temp.Combine("second", "rules.json");

    internal int ExitCode { get; private set; }

    internal string Stdout { get; private set; } = string.Empty;

    internal string Stderr { get; private set; } = string.Empty;

    internal string SdkVersion { get; private set; } = string.Empty;

    internal byte[] FirstBytes { get; private set; } = [];

    internal byte[] SecondBytes { get; private set; } = [];

    internal int RefusalExitCode { get; private set; }

    internal string RefusalStderr { get; private set; } = string.Empty;

    internal string RefusalOutsidePath { get; private set; } = string.Empty;

    internal JsonDocument Catalog { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        (int ExitCode, string Stdout, string Stderr) version = await RunAsync("dotnet", ["--version"], cancellationToken);
        SdkVersion = version.Stdout.Trim();

        string generator = Path.Combine(AppContext.BaseDirectory, "Sy11a.Catalog.dll");
        (int ExitCode, string Stdout, string Stderr) first = await RunAsync("dotnet", [generator, "generate", "--output", FirstOutputPath], cancellationToken);
        ExitCode = first.ExitCode;
        Stdout = first.Stdout;
        Stderr = first.Stderr;
        if (first.ExitCode is not 0)
        {
            return;
        }

        (int ExitCode, string Stdout, string Stderr) second = await RunAsync("dotnet", [generator, "generate", "--output", SecondOutputPath], cancellationToken);
        Assert.Equal(0, second.ExitCode);

        FirstBytes = await File.ReadAllBytesAsync(FirstOutputPath, cancellationToken);
        SecondBytes = await File.ReadAllBytesAsync(SecondOutputPath, cancellationToken);
        Catalog = JsonDocument.Parse(FirstBytes);

        // The refusal arm of the command itself (#830): the probe ran, and a link on
        // a segment of the output path still ends the run — the shared wording on
        // stderr, exit 2, and no report through the link.
        string refusalOutside = _temp.Combine("generate-refusal-out");
        _ = Directory.CreateDirectory(refusalOutside);
        _ = Directory.CreateSymbolicLink(Path.Combine(_workingCopy.Value, "out-link"), refusalOutside);
        (int ExitCode, string Stdout, string Stderr) refusal = await RunAsync("dotnet", [generator, "generate", "--output", "out-link/rules.json"], cancellationToken);
        RefusalExitCode = refusal.ExitCode;
        RefusalStderr = refusal.Stderr;
        RefusalOutsidePath = refusalOutside;
    }

    public ValueTask DisposeAsync()
    {
        Catalog?.Dispose();
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string fileName,
        string[] arguments,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new(fileName)
        {
            // The generator builds the tree it runs in: give it its own copy, not the real one (#253).
            WorkingDirectory = _workingCopy.Value,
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
}
