using System.Globalization;
using System.Text.Json;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>scan</c>, <c>host</c> and <c>mirror</c> run in this process (0011 R-063, R-060, R-020): the fleet document's frame —
/// no repository under the root — with the injected clock over a fresh mirror, and the clean host report. The repositories
/// the scan reads are covered by <see cref="ScanInProcessTests"/>, <c>mirror update</c> itself by
/// <see cref="MirrorUpdateInProcessTests"/>, and the freshness verdicts by <see cref="MirrorHostInProcessTests"/>.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class ScanMirrorHostInProcessTests
{
    private static readonly DateTimeOffset _fixedNow = new(2026, 10, 25, 12, 30, 45, TimeSpan.Zero);

    private static readonly FixedTimeProvider _clock = new(_fixedNow);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // `host` over a mirror that is fresh at the injected clock, planted in the side directory: the run never reads the user's cache.
    private static DepsInvocation Host(TempRepository directory, params string[] extra)
        => new(directory.WorkDirectory, _clock, MirrorFixtures.ReadOnly(SeedMirrorAt(directory)), PlatformFixtures.AtLatestSeam(), ["host", .. extra]);

    // `scan` over the same fresh mirror and the platform at the fixture mirror's latest patch: the document's frame, with no
    // repository under the root, so the findings are empty and the host carries nothing to report.
    private static DepsInvocation Scan(TempRepository directory, params string[] extra)
    {
        return new DepsInvocation(
            directory.WorkDirectory,
            _clock,
            MirrorFixtures.ReadOnly(SeedMirrorAt(directory)),
            PlatformFixtures.AtLatestSeam(),
            ["scan", "--root", directory.SideDirectory, .. extra]);
    }

    private static void AssertDocument(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        string runTime = root.GetProperty("runTime").GetString()!;
        Assert.Equal(_fixedNow, DateTimeOffset.Parse(runTime, CultureInfo.InvariantCulture));
        Assert.Equal(PlatformFixtures.Root, root.GetProperty("hostRoot").GetString());
        Assert.Equal(
            ["dotnet-releases-index", "dotnet-releases-10.0", "dotnet-releases-9.0", "cisa-kev"],
            root.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("name").GetString()),
            StringComparer.Ordinal);
        // The host advisory is the one finding of a scan with no repository under the root (R-063 as amended, PR #1020).
        JsonElement finding = Assert.Single(root.GetProperty("findings").EnumerateArray());
        Assert.Equal("host#advisory#root", finding.GetProperty("key").GetString());
        Assert.Equal("host-root", finding.GetProperty("rule").GetString());
        Assert.Equal("advisory", finding.GetProperty("severity").GetString());
        // The frame of the document: no repository was read, so no ref and no not-checked line.
        Assert.Equal(0, root.GetProperty("refs").GetArrayLength());
        Assert.Equal(0, root.GetProperty("notChecked").GetArrayLength());
    }

    [Fact]
    public async Task Scan_writes_the_document_with_schema_version_1_and_the_injected_run_time_to_stdoutAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(Scan(directory), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        AssertDocument(run.Output);
        Assert.Equal(
            ["sy11a-deps: host#advisory#root: checked the dotnet at " + PlatformFixtures.Root + "; other installations (~/.dotnet, DOTNET_ROOT elsewhere, other PATH entries) are not checked in M1"],
            run.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task Scan_writes_the_same_document_to_the_output_file_and_nothing_to_stdoutAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string output = Path.Combine(directory.SideDirectory, "nested", "scan.json");

        DepsRun run = await InProcessDeps.RunAsync(Scan(directory, "--output", output), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Output);
        AssertDocument(await File.ReadAllTextAsync(output, Token));
    }

    [Fact]
    public async Task Scan_with_a_relative_output_writes_relative_to_the_current_directoryAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(Scan(directory, "-o", "scan.json"), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        AssertDocument(await File.ReadAllTextAsync(Path.Combine(directory.WorkDirectory, "scan.json"), Token));
    }

    [Fact]
    public async Task Scan_accepts_a_repeated_root_optionAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(Scan(directory, "--root", directory.WorkDirectory), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        AssertDocument(run.Output);
    }

    [Fact]
    public async Task Scan_with_a_missing_root_exits_2_with_SYV_USAGE_and_writes_no_documentAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string missing = Path.Combine(directory.SideDirectory, "no-such-directory");
        string output = Path.Combine(directory.SideDirectory, "scan.json");

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            _clock,
            MirrorFixtures.ReadOnly(SeedMirrorAt(directory)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            ["scan", "--root", missing, "--output", output]);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-USAGE", run.Error, StringComparison.Ordinal);
        Assert.Contains(missing, run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Scan_with_one_missing_root_among_valid_ones_exits_2Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string missing = Path.Combine(directory.SideDirectory, "no-such-directory");

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            _clock,
            MirrorFixtures.ReadOnly(SeedMirrorAt(directory)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            ["scan", "--root", directory.SideDirectory, "--root", missing]);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains(missing, run.Error, StringComparison.Ordinal);
    }

    // The mirror of the scan runs: fresh at the injected clock, planted in the side directory.
    private static string SeedMirrorAt(TempRepository directory)
    {
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        MirrorFixtures.Seed(mirror, _fixedNow);
        return mirror;
    }

    [Fact]
    public async Task Scan_without_a_root_exits_2_and_names_the_optionAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, _clock, Token, "scan");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--root", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_exits_0_and_writes_a_clean_report_at_the_default_host_pathAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(Host(directory), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        string sarifPath = Path.Combine(directory.WorkDirectory, "artifacts", "sy11a-deps", "host.sarif");
        SarifDocument sarif = SarifDocument.Read(sarifPath);
        Assert.Equal("sy11a-deps", sarif.ToolName);
        Assert.Equal(0, sarif.ResultCount);
        Assert.Contains("sarif: " + sarifPath, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_with_an_output_option_writes_there_and_not_at_the_default_pathAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string output = Path.Combine(directory.SideDirectory, "host.sarif");

        DepsRun run = await InProcessDeps.RunAsync(Host(directory, "--output", output), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(output), run.Describe());
        Assert.False(Directory.Exists(Path.Combine(directory.WorkDirectory, "artifacts")));
    }

    [Fact]
    public async Task Mirror_alone_exits_2Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, _clock, Token, "mirror");

        Assert.True(run.ExitCode is 2, run.Describe());
    }

    [Fact]
    public async Task A_parse_error_exits_2_not_1Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, _clock, Token, "host", "--bogus");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--bogus", run.Error, StringComparison.Ordinal);
    }
}
