namespace Sy11a.Gate.Tests;

// The `sandbox:` line of the markdown report (decision 0009): present right after the build duration when
// the run recorded one, absent (byte-identical output) otherwise. The warm http-cache's shape note
// (R2', #1033) is its sibling: the `http-cache:` line right after the sandbox line when the run prepared
// a per-run cover ("overlay" or "fallback"), absent otherwise.
public sealed class MarkdownReportSandboxTests
{
    private static string Render(string? sandbox, double? buildSeconds = 1.5, string? httpCache = null)
    {
        CheckRunInfo run = new("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: buildSeconds, Sandbox: sandbox, HttpCache: httpCache);
        CheckReport report = new(CheckStatus.Clean, ExitCode: 0, Rules: [], Findings: [], Problems: [], SourceLogs: [], Run: run);
        return MarkdownReport.Render(report, "/repo");
    }

    [Fact]
    public void Render_WithASandbox_PrintsTheSandboxLineRightAfterTheBuildLine()
    {
        string[] lines = Render(sandbox: "bwrap").Split('\n', StringSplitOptions.TrimEntries);

        int build = Array.IndexOf(lines, "build: 1.5 s");
        Assert.True(build >= 0);
        Assert.Equal("sandbox: bwrap", lines[build + 1]);
    }

    [Fact]
    public void Render_WithAPlatformFallbackValue_PrintsItVerbatim()
        => Assert.Contains("sandbox: none (platform)", Render(sandbox: "none (platform)"), StringComparison.Ordinal);

    [Fact]
    public void Render_WithoutASandbox_PrintsNoSandboxLine()
        => Assert.DoesNotContain("sandbox:", Render(sandbox: null), StringComparison.Ordinal);

    [Fact]
    public void Render_WithoutASandbox_PinsTheWholeOutput()
        => Assert.Equal("sy11a-lint: clean\nbuild: 1.5 s\n", Render(sandbox: null).Replace(oldValue: "\r\n", newValue: "\n", comparisonType: StringComparison.Ordinal));

    [Fact]
    public void Render_WithTheOverlayShape_PrintsTheHttpCacheLineRightAfterTheSandboxLine()
    {
        string[] lines = Render(sandbox: "bwrap", httpCache: "overlay").Split('\n', StringSplitOptions.TrimEntries);

        int sandbox = Array.IndexOf(lines, "sandbox: bwrap");
        Assert.True(sandbox >= 0);
        Assert.Equal("http-cache: overlay", lines[sandbox + 1]);
    }

    [Fact]
    public void Render_WithTheFallbackShape_PrintsTheHttpCacheLineRightAfterTheSandboxLine()
    {
        string[] lines = Render(sandbox: "bwrap", httpCache: "fallback").Split('\n', StringSplitOptions.TrimEntries);

        int sandbox = Array.IndexOf(lines, "sandbox: bwrap");
        Assert.True(sandbox >= 0);
        Assert.Equal("http-cache: fallback", lines[sandbox + 1]);
    }

    [Fact]
    public void Render_WithoutAShape_PrintsNoHttpCacheLine()
        => Assert.DoesNotContain("http-cache:", Render(sandbox: "bwrap"), StringComparison.Ordinal);
}
