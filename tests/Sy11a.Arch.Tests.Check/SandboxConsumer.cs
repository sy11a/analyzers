using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The test-owned world of a row that runs <c>sy11a-arch</c> as a child process through the build sandbox (#1369, #1419): a
/// temporary directory with a warm <c>HOME</c>, an <c>XDG_CACHE_HOME</c>, a <c>TMPDIR</c>, the host packages root
/// <c>NUGET_PACKAGES</c> names (the warm home's <c>~/.nuget/packages</c>, #1369 S3: NuGet's read-only fallback folder of the
/// tool's sandboxes) and the consumer repository <c>repo</c>, and the SARIF file the tool writes there. Shared by LoadSandboxTests and RepositoryPinLoadTests.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class SandboxConsumer : IDisposable
{
    public SandboxConsumer()
    {
        Home = OfflineConsumer.WarmHome(Directory.CreateDirectory(Temp.Combine("home")).FullName, DotnetHost.Resolve());
        Cache = Directory.CreateDirectory(Temp.Combine("cache")).FullName;
    }

    public TempDirectory Temp { get; } = new();

    // The child's TMPDIR: under /tmp, as the gate requires beside a test-owned HOME (#1422); not under Home, whose tree the
    // rows compare.
    private TempDirectory SystemTemp { get; } = TempDirectory.UnderSystemTemp();

    public string Home { get; }

    public string Cache { get; }

    public string Repository => Temp.Combine("repo");

    // The child's TMPDIR, under which each load's own packages folder lives (`sy11a-arch-packages-*`, #1369 S3).
    public string Tmp => SystemTemp.Path;

    // The host packages root the child resolves: NUGET_PACKAGES names it, so a NUGET_PACKAGES of the test host does not leak in.
    public string HostRoot => Path.Combine(Home, ".nuget", "packages");

    public string SarifPath => Path.Combine(Repository, "artifacts", "sy11a-arch", "check.sarif");

    public void Dispose()
    {
        SystemTemp.Dispose();
        Temp.Dispose();
    }

    /// <summary>
    /// The child's environment: the test-owned <c>HOME</c>, <c>XDG_CACHE_HOME</c>, <c>TMPDIR</c> and <c>NUGET_PACKAGES</c>.
    /// </summary>
    public Dictionary<string, string> Environment()
    {
        return new(StringComparer.Ordinal)
        {
            ["HOME"] = Home,
            ["XDG_CACHE_HOME"] = Cache,
            ["TMPDIR"] = SystemTemp.Path,
            ["NUGET_PACKAGES"] = HostRoot,
        };
    }

    /// <summary>
    /// The message of the one tool problem <paramref name="id"/> as the SARIF file carries it: the console report escapes the
    /// Markdown markup in it (ShownText), the SARIF text is the problem's own.
    /// </summary>
    public async Task<string> ProblemMessageAsync(string id, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifPath, cancellationToken));
        JsonElement notifications = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("toolExecutionNotifications");
        JsonElement problem = Assert.Single(notifications.EnumerateArray(), n => string.Equals(n.GetProperty("descriptor").GetProperty("id").GetString(), id, StringComparison.Ordinal));
        return problem.GetProperty("message").GetProperty("text").GetString()!;
    }
}
