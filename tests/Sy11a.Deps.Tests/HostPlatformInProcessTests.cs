using System.Text.Json;
using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>host</c> end to end (0011 R-060, R-004, R-080) in this process: the platform comes through the <c>HostOptions</c> seam,
/// the mirror is the fixture one planted in a temp directory, and the clock is fixed. Nothing here reads the dotnet of the
/// machine. The fixture mirror's 10.0 channel ends at 10.0.14 / SDK 10.0.403 (released 2026-10-25, with 10.0.13 on
/// 2026-10-13 before it), and 9.0 reaches end of support on 2026-11-10.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class HostPlatformInProcessTests
{
    private static readonly DateTimeOffset _clock = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    private static string HostSarif(TempRepository directory)
        => Path.Combine(directory.WorkDirectory, "artifacts", "sy11a-deps", "host.sarif");

    private static async Task<DepsRun> HostAsync(TempRepository directory, MirrorOptions mirror, HostOptions seam, DateTimeOffset at)
    {
        using InProcessRun run = new(directory.WorkDirectory);
        int exitCode = await DepsCommandLine.RunAsync(["host"], run.Configuration, new FixedTimeProvider(at), mirror, seam, Token);
        return run.Result(exitCode);
    }

    // `host` against the fixture mirror seeded at the time of the run (the clock unless given).
    private static async Task<DepsRun> HostAsync(TempRepository directory, HostOptions seam, DateTimeOffset? at = null)
    {
        DateTimeOffset now = at ?? _clock;
        MirrorFixtures.Seed(MirrorDirectory(directory), now);
        using InProcessRun run = new(directory.WorkDirectory);
        int exitCode = await DepsCommandLine.RunAsync(["host"], run.Configuration, new FixedTimeProvider(now), MirrorFixtures.ReadOnly(MirrorDirectory(directory)), seam, Token);
        return run.Result(exitCode);
    }

    private static JsonDocument Sarif(TempRepository directory) => JsonDocument.Parse(SarifDocument.Read(HostSarif(directory)).Text);

    private static JsonElement Run(JsonDocument sarif) => sarif.RootElement.GetProperty("runs")[0];

    private static JsonElement Results(JsonDocument sarif) => Run(sarif).GetProperty("results");

    private static JsonElement Location(JsonElement result) => result.GetProperty("locations")[0].GetProperty("physicalLocation");

    private static JsonElement Properties(JsonDocument sarif) => Run(sarif).GetProperty("invocations")[0].GetProperty("properties");

    private static JsonElement[] Advisory(JsonDocument sarif)
        => Properties(sarif).TryGetProperty("sy11a.advisory", out JsonElement advisory) ? [.. advisory.EnumerateArray()] : [];

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static JsonElement Result(JsonDocument sarif, string uri)
        => Results(sarif).EnumerateArray().Single(r => string.Equals(UriOf(r), uri, StringComparison.Ordinal));

    private static string[] ErrorLines(DepsRun run)
        => run.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string UriOf(JsonElement result) => Text(Location(result).GetProperty("artifactLocation"), "uri");

    private static JsonElement[] AdvisoriesOf(JsonDocument sarif, string kind)
        => [.. Advisory(sarif).Where(a => string.Equals(Text(a, "kind"), kind, StringComparison.Ordinal))];

    private static JsonElement NotCheckedOf(JsonDocument sarif)
        => Assert.Single(Properties(sarif).GetProperty("sy11a.notChecked").EnumerateArray());

    // ---- behind a security patch

    [Fact]
    public async Task A_platform_behind_the_channel_exits_1_with_SYV0020_errors_for_the_runtime_and_the_SDKAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"])));

        DepsAssert.Exit(run, 1);
        Assert.Empty(run.Error);
        using JsonDocument sarif = Sarif(directory);
        Assert.Equal(2, Results(sarif).GetArrayLength());
        Assert.All(Results(sarif).EnumerateArray(), r =>
        {
            Assert.Equal("SYV0020", Text(r, "ruleId"));
            Assert.Equal("error", Text(r, "level"));
        });
    }

    [Fact]
    public async Task The_runtime_finding_has_the_exact_message_with_the_clock_of_the_earliest_later_releaseAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"])));

        using JsonDocument sarif = Sarif(directory);
        JsonElement runtime = Result(sarif, "shared/Microsoft.NETCore.App/10.0.6/");
        string message = Text(runtime.GetProperty("message"), "text");
        Assert.StartsWith("Microsoft.NETCore.App 10.0.6 is behind 10.0.14 (channel 10.0): 46 CVEs in later patches (", message, StringComparison.Ordinal);
        Assert.EndsWith("); clock from 2026-10-13 (10.0.13), deadline 2026-10-20, 6 days overdue", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_SDK_falls_back_to_the_latest_SDK_when_the_channel_lists_no_SDK_of_its_bandAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"])));

        using JsonDocument sarif = Sarif(directory);
        string message = Text(Result(sarif, "sdk/10.0.106/").GetProperty("message"), "text");
        Assert.StartsWith("sdk 10.0.106 is behind 10.0.403 (channel 10.0): ", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_point_at_the_install_directories_under_the_DOTNET_ROOT_base_with_no_regionAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"])));

        using JsonDocument sarif = Sarif(directory);
        JsonElement[] results = [.. Results(sarif).EnumerateArray()];
        string[] uris = [.. results.Select(r => UriOf(r))];
        Assert.Equal(["shared/Microsoft.NETCore.App/10.0.6/", "sdk/10.0.106/"], uris);
        Assert.All(results, r =>
        {
            Assert.Equal("DOTNET_ROOT", Text(Location(r).GetProperty("artifactLocation"), "uriBaseId"));
            Assert.False(Location(r).TryGetProperty("region", out _));
        });
    }

    [Fact]
    public async Task The_DOTNET_ROOT_base_is_the_root_as_a_file_uri_with_a_trailing_slash_next_to_SRCROOTAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = Path.Combine(directory.SideDirectory, "my dotnet");

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"], root)));

        using JsonDocument sarif = Sarif(directory);
        JsonElement bases = Run(sarif).GetProperty("originalUriBaseIds");
        string uri = Text(bases.GetProperty("DOTNET_ROOT"), "uri");
        Assert.StartsWith("file:///", uri, StringComparison.Ordinal);
        Assert.EndsWith("/my%20dotnet/", uri, StringComparison.Ordinal);
        Assert.True(bases.TryGetProperty("SRCROOT", out _));
    }

    [Fact]
    public async Task Only_the_rules_that_fired_are_in_the_reportAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], ["10.0.106"])));

        Assert.Equal(["SYV0020"], SarifDocument.Read(HostSarif(directory)).RuleIds);
        Assert.Contains("2 findings in 1 rule", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_report_names_the_root_in_the_host_root_signal_on_every_runAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = Path.Combine(directory.SideDirectory, "the-root");

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of([PlatformFixtures.LatestRuntime], ["10.0.403"], root)));

        using JsonDocument sarif = Sarif(directory);
        JsonElement signal = Assert.Single(AdvisoriesOf(sarif, "host-root"));
        string message = Text(signal, "message");
        Assert.Contains(root, message, StringComparison.Ordinal);
        Assert.Contains("not checked", message, StringComparison.Ordinal);
    }

    // ---- at the latest patch

    [Fact]
    public async Task A_platform_at_the_latest_patch_of_its_channel_exits_0_with_no_resultsAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        PlatformListing platform = PlatformFixtures.WithFrameworks(
            [(PlatformFixtures.NetCoreApp, PlatformFixtures.LatestRuntime), (PlatformFixtures.AspNetCoreApp, PlatformFixtures.LatestRuntime)]);

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(platform));

        DepsAssert.Succeeded(run);
        Assert.Empty(run.Error);
        using JsonDocument sarif = Sarif(directory);
        Assert.Equal(0, Results(sarif).GetArrayLength());
    }

    // ---- end of support

    [Fact]
    public async Task A_channel_within_90_days_of_its_end_of_support_is_an_advisory_with_the_days_left_and_exits_0Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["9.0.22"], ["9.0.320"])));

        DepsAssert.Succeeded(run);
        using JsonDocument sarif = Sarif(directory);
        Assert.Equal(0, Results(sarif).GetArrayLength());
        JsonElement[] signals = AdvisoriesOf(sarif, "SYV0021");
        Assert.Equal(2, signals.Length);
        Assert.Equal(
            "Microsoft.NETCore.App 9.0.22: channel 9.0 reaches end of support on 2026-11-10, 15 days left",
            Text(signals[0], "message"));
        Assert.Equal("DOTNET_ROOT/shared/Microsoft.NETCore.App/9.0.22/", Text(signals[0], "path"));
        Assert.Equal("DOTNET_ROOT/sdk/9.0.320/", Text(signals[1], "path"));
    }

    [Fact]
    public async Task A_channel_past_its_end_of_support_is_an_SYV0021_error_and_exits_1Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["9.0.22"], [])), new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero));

        DepsAssert.Exit(run, 1);
        using JsonDocument sarif = Sarif(directory);
        JsonElement result = Assert.Single(Results(sarif).EnumerateArray());
        Assert.Equal("SYV0021", Text(result, "ruleId"));
        Assert.Equal("Microsoft.NETCore.App 9.0.22: channel 9.0 reached end of support on 2026-11-10", Text(result.GetProperty("message"), "text"));
    }

    [Fact]
    public async Task A_channel_further_than_90_days_from_its_end_is_silent_so_the_LTS_makes_no_noiseAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.AtLatest()));

        using JsonDocument sarif = Sarif(directory);
        Assert.Empty(AdvisoriesOf(sarif, "SYV0021"));
    }

    // ---- the platform cannot be read, the channel is not in the mirror

    [Fact]
    public async Task A_platform_that_cannot_be_read_exits_2_with_one_SYV_HOST_lineAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        HostOptions seam = PlatformFixtures.Seam(() => throw new PlatformUnreadableException("'/x/dotnet --list-runtimes' answered nothing"));

        DepsRun run = await HostAsync(directory, seam);

        DepsAssert.Exit(run, 2);
        string line = Assert.Single(ErrorLines(run));
        Assert.Equal("sy11a-deps: SYV-HOST: '/x/dotnet --list-runtimes' answered nothing", line);
        SarifDocument sarif = SarifDocument.Read(HostSarif(directory));
        Assert.Equal(["SYV-HOST"], sarif.ProblemIds);
        Assert.Equal(0, sarif.ResultCount);
    }

    [Fact]
    public async Task A_very_long_SYV_HOST_message_is_capped_on_stderr_and_in_the_reportAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        HostOptions seam = PlatformFixtures.Seam(() => throw new PlatformUnreadableException("x" + new string('y', 5000)));

        DepsRun run = await HostAsync(directory, seam);

        DepsAssert.Exit(run, 2);
        Assert.True(run.Error.Length < 400, run.Describe());
        Assert.All(SarifDocument.Read(HostSarif(directory)).ProblemMessages, m => Assert.True(m.Length <= 200, m));
    }

    [Fact]
    public async Task Control_characters_of_the_platforms_own_output_do_not_reach_stderrAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        HostOptions seam = PlatformFixtures.Seam(() => throw new PlatformUnreadableException("bad \u001b[2J line \u0007"));

        DepsRun run = await HostAsync(directory, seam);

        Assert.DoesNotContain('\u001b', run.Error);
        Assert.DoesNotContain('\u0007', run.Error);
    }

    [Fact]
    public async Task A_platform_channel_the_mirror_lacks_exits_2_with_SYV_MIRROR_naming_the_channelAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["8.0.1", PlatformFixtures.LatestRuntime], [])));

        DepsAssert.Exit(run, 2);
        string line = Assert.Single(ErrorLines(run));
        Assert.Equal("sy11a-deps: SYV-MIRROR: 8.0: no mirror source for the channel", line);
        Assert.Equal(["SYV-MIRROR"], SarifDocument.Read(HostSarif(directory)).ProblemIds);
    }

    [Fact]
    public async Task A_prerelease_of_a_channel_the_mirror_lacks_is_not_checked_and_not_a_mirror_problemAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["12.0.0-alpha.1", PlatformFixtures.LatestRuntime], ["10.0.403"])));

        DepsAssert.Succeeded(run);
        Assert.Empty(run.Error);
        using JsonDocument sarif = Sarif(directory);
        JsonElement notChecked = NotCheckedOf(sarif);
        Assert.Equal("Microsoft.NETCore.App 12.0.0-alpha.1: a prerelease or unrecognised version is not compared", Text(notChecked, "reason"));
    }

    [Fact]
    public async Task A_framework_the_metadata_does_not_carry_is_not_checked_and_asks_for_no_channelAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        PlatformListing platform = PlatformFixtures.WithFrameworks([(PlatformFixtures.NetCoreApp, PlatformFixtures.LatestRuntime), ("Microsoft.Foo.App", "7.0.1")]);

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(platform));

        DepsAssert.Succeeded(run);
        using JsonDocument sarif = Sarif(directory);
        JsonElement notChecked = NotCheckedOf(sarif);
        Assert.StartsWith("Microsoft.Foo.App 7.0.1: a framework the release metadata does not carry", Text(notChecked, "reason"), StringComparison.Ordinal);
    }

    // ---- a runtime-only install (review, #851)

    [Fact]
    public async Task A_runtime_only_install_compares_its_runtimes_and_reports_SYV0020_and_SYV0021Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of(["10.0.6"], [])));

        DepsAssert.Exit(run, 1);
        using JsonDocument sarif = Sarif(directory);
        JsonElement result = Assert.Single(Results(sarif).EnumerateArray());
        Assert.Equal("SYV0020", Text(result, "ruleId"));
        Assert.Equal("shared/Microsoft.NETCore.App/10.0.6/", UriOf(result));
    }

    [Fact]
    public async Task A_runtime_only_install_carries_the_host_sdk_advisory_naming_the_rootAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = Path.Combine(directory.SideDirectory, "runtime-only");

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.Of([PlatformFixtures.LatestRuntime], [], root)));

        DepsAssert.Succeeded(run);
        using JsonDocument sarif = Sarif(directory);
        JsonElement signal = Assert.Single(AdvisoriesOf(sarif, "host-sdk"));
        Assert.StartsWith("no SDK installed at " + root + ": ", Text(signal, "message"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_with_an_SDK_has_no_host_sdk_advisoryAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        _ = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.AtLatest()));

        using JsonDocument sarif = Sarif(directory);
        Assert.Empty(AdvisoriesOf(sarif, "host-sdk"));
    }

    // ---- the 1.2 contract still holds

    [Fact]
    public async Task A_fresh_mirror_and_a_platform_at_latest_exit_0_with_a_clean_reportAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await HostAsync(directory, PlatformFixtures.Seam(PlatformFixtures.AtLatest()));

        DepsAssert.Succeeded(run);
        SarifDocument sarif = SarifDocument.Read(HostSarif(directory));
        Assert.Equal(0, sarif.ResultCount);
        Assert.Empty(sarif.ProblemIds);
    }

    [Fact]
    public async Task The_platform_is_not_read_when_the_mirror_is_refusedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        bool read = false;
        HostOptions seam = PlatformFixtures.Seam(() =>
        {
            read = true;
            return PlatformFixtures.AtLatest();
        });

        DepsRun run = await HostAsync(directory, MirrorFixtures.ReadOnly(MirrorDirectory(directory)), seam, _clock);

        DepsAssert.Exit(run, 2);
        Assert.False(read);
    }
}
