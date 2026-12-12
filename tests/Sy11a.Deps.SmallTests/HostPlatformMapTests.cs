using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The Cli's map between the platform's shapes and the rules' (0011 R-060): the components and channels a listing asks for,
/// the rules' channels from the catalog, and the report parts and report of a verdict. Pure, in memory.
/// </summary>
public sealed class HostPlatformMapTests
{
    private const string Root = "/opt/dotnet";
    private const string LatestRuntime = "10.0.14";

    private static InstalledFramework Fw(string name, string version) => new(name, version, $"{Root}/shared/{name}/{version}");

    private static InstalledSdk Sdk(string version) => new(version, $"{Root}/sdk/{version}");

    private static PlatformListing Listing(InstalledFramework[] frameworks, InstalledSdk[] sdks) => new(Root, frameworks, sdks);

    private static PlatformListing Platform { get; } = Listing([Fw("Microsoft.NETCore.App", "10.0.6")], [Sdk("10.0.106")]);

    private static HostFinding Behind(string path, bool isError)
        => new("SYV0020", isError, path, "the message of " + path);

    private static AdvisorySignal SignalOf(IEnumerable<AdvisorySignal> advisory, string kind)
        => Assert.Single(advisory, a => string.Equals(a.Kind, kind, StringComparison.Ordinal));

    private static HostVerdict Verdict(params HostFinding[] findings) => new(findings, [], []);

    // ---- components and channels

    [Fact]
    public void Components_are_the_frameworks_then_the_SDKs_with_paths_relative_to_the_root()
    {
        PlatformListing listing = Listing(
            [Fw("Microsoft.NETCore.App", "10.0.6"), Fw("Microsoft.AspNetCore.App", "10.0.6")],
            [Sdk("10.0.106")]);

        IReadOnlyList<HostComponent> components = HostPlatform.Components(listing);

        Assert.Equal(
            [
                new HostComponent("Microsoft.NETCore.App", "10.0.6", "shared/Microsoft.NETCore.App/10.0.6/"),
                new HostComponent("Microsoft.AspNetCore.App", "10.0.6", "shared/Microsoft.AspNetCore.App/10.0.6/"),
                new HostComponent("sdk", "10.0.106", "sdk/10.0.106/"),
            ],
            components);
    }

    [Fact]
    public void A_runtime_only_listing_has_components_for_its_runtimes_only()
    {
        IReadOnlyList<HostComponent> components = HostPlatform.Components(Listing([Fw("Microsoft.NETCore.App", "9.0.1")], []));

        _ = Assert.Single(components);
    }

    [Fact]
    public void The_channels_asked_for_are_distinct_in_listing_order_frameworks_first()
    {
        PlatformListing listing = Listing(
            [Fw("Microsoft.NETCore.App", "9.0.1"), Fw("Microsoft.NETCore.App", "10.0.6"), Fw("Microsoft.AspNetCore.App", "9.0.1")],
            [Sdk("10.0.106"), Sdk("8.0.404")]);

        IReadOnlyCollection<string> channels = HostPlatform.ChannelsOf(listing);

        Assert.Equal(["9.0", "10.0", "8.0"], channels);
    }

    [Fact]
    public void A_framework_the_metadata_does_not_carry_asks_for_no_channel()
    {
        IReadOnlyCollection<string> channels = HostPlatform.ChannelsOf(Listing([Fw("Microsoft.Foo.App", "7.0.1"), Fw("Microsoft.NETCore.App", "10.0.6")], []));

        Assert.Equal(["10.0"], channels);
    }

    [Fact]
    public void A_prerelease_of_a_channel_asks_for_no_channel()
    {
        IReadOnlyCollection<string> channels = HostPlatform.ChannelsOf(
            Listing([Fw("Microsoft.NETCore.App", "12.0.0-alpha.1"), Fw("Microsoft.NETCore.App", "10.0.6")], [Sdk("12.0.100-preview.1")]));

        Assert.Equal(["10.0"], channels);
    }

    [Fact]
    public void A_listing_with_nothing_installed_asks_for_no_channel()
        => Assert.Empty(HostPlatform.ChannelsOf(Listing([], [])));

    // ---- the catalog as the rules read it

    [Fact]
    public void The_rules_channels_carry_the_dates_the_versions_by_framework_name_and_the_SDKs()
    {
        ReleaseEntry full = new(
            LatestRuntime,
            new DateOnly(2026, 10, 25),
            Security: true,
            ["CVE-2026-0001"],
            Runtime: LatestRuntime,
            AspNetCore: LatestRuntime,
            WindowsDesktop: "10.0.13",
            ["10.0.403"]);
        ReleaseEntry sparse = new("10.0.13", new DateOnly(2026, 10, 13), Security: false, [], Runtime: "10.0.13", AspNetCore: null, WindowsDesktop: null, []);
        ReleaseCatalog catalog = new(
            new Dictionary<string, ChannelReleases>(StringComparer.Ordinal)
            {
                ["10.0"] = new ChannelReleases("10.0", new DateOnly(2028, 11, 14), [full, sparse]),
            },
            new HashSet<string>(StringComparer.Ordinal),
            []);

        IReadOnlyDictionary<string, HostChannel> channels = HostPlatform.Channels(catalog);

        HostChannel channel = channels["10.0"];
        Assert.Equal("10.0", channel.Channel);
        Assert.Equal(new DateOnly(2028, 11, 14), channel.EndOfSupport);
        Assert.Equal(2, channel.Releases.Count);
        HostRelease first = channel.Releases[0];
        Assert.Equal(new DateOnly(2026, 10, 25), first.Date);
        Assert.True(first.Security);
        Assert.Equal(["CVE-2026-0001"], first.Cves);
        Assert.Equal(LatestRuntime, first.Versions["Microsoft.NETCore.App"]);
        Assert.Equal(LatestRuntime, first.Versions["Microsoft.AspNetCore.App"]);
        Assert.Equal("10.0.13", first.Versions["Microsoft.WindowsDesktop.App"]);
        Assert.Equal(["10.0.403"], first.Sdks);
        Assert.Equal(["Microsoft.NETCore.App"], channel.Releases[1].Versions.Keys, StringComparer.Ordinal);
    }

    // ---- the report parts

    [Fact]
    public void An_error_finding_becomes_a_finding_at_the_component_directory_under_the_DOTNET_ROOT_base()
    {
        HostVerdict verdict = Verdict(Behind("shared/Microsoft.NETCore.App/10.0.6/", isError: true));

        HostReportParts parts = HostPlatform.Report(verdict, Platform);

        Finding finding = Assert.Single(parts.Findings);
        Assert.Equal("SYV0020", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("shared/Microsoft.NETCore.App/10.0.6/", finding.Path);
        Assert.Equal(0, finding.StartLine);
        Assert.Equal("the message of shared/Microsoft.NETCore.App/10.0.6/", finding.Message);
        Assert.Equal("DOTNET_ROOT", finding.Details?.PathBaseId);
    }

    [Fact]
    public void An_advisory_finding_becomes_a_signal_whose_path_names_the_base()
    {
        HostVerdict verdict = Verdict(Behind("sdk/10.0.106/", isError: false));

        HostReportParts parts = HostPlatform.Report(verdict, Platform);

        Assert.Empty(parts.Findings);
        AdvisorySignal signal = SignalOf(parts.Advisory, "SYV0020");
        Assert.Equal("DOTNET_ROOT/sdk/10.0.106/", signal.Path);
        Assert.Equal("the message of sdk/10.0.106/", signal.Message);
    }

    [Fact]
    public void Every_report_carries_the_host_root_signal_naming_the_root_and_the_unchecked_installations()
    {
        HostReportParts parts = HostPlatform.Report(Verdict(), Platform);

        AdvisorySignal signal = SignalOf(parts.Advisory, "host-root");
        Assert.Contains(Root, signal.Message, StringComparison.Ordinal);
        Assert.Contains("not checked in M1", signal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_platform_with_no_SDK_adds_the_host_sdk_signal_naming_the_root_and_one_with_an_SDK_does_not()
    {
        HostVerdict clean = Verdict();

        HostReportParts runtimeOnly = HostPlatform.Report(clean, Listing([Fw("Microsoft.NETCore.App", "10.0.6")], []));
        HostReportParts full = HostPlatform.Report(clean, Platform);

        AdvisorySignal signal = SignalOf(runtimeOnly.Advisory, "host-sdk");
        Assert.Equal($"no SDK installed at {Root}: a runtime-only install; its runtimes are checked", signal.Message);
        Assert.DoesNotContain(full.Advisory, a => string.Equals(a.Kind, "host-sdk", StringComparison.Ordinal));
    }

    [Fact]
    public void The_not_checked_lines_are_listed_under_SYV0020()
    {
        HostVerdict verdict = new([], ["Microsoft.NETCore.App 12.0.0-x: a prerelease or unrecognised version is not compared"], []);

        HostReportParts parts = HostPlatform.Report(verdict, Platform);

        NotCheckedRule line = Assert.Single(parts.NotChecked);
        Assert.Equal("SYV0020", line.RuleId);
        Assert.Equal("Microsoft.NETCore.App 12.0.0-x: a prerelease or unrecognised version is not compared", line.Reason);
    }

    // ---- the report

    [Fact]
    public void A_verdict_with_an_error_finding_is_the_findings_report_naming_only_the_rule_that_fired()
    {
        HostVerdict verdict = Verdict(Behind("sdk/10.0.106/", isError: true), Behind("shared/Microsoft.NETCore.App/10.0.6/", isError: true));

        CheckReport report = DepsReports.Host(verdict, Platform);

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
        Assert.Equal(["SYV0020"], report.Rules.Select(r => r.Id), StringComparer.Ordinal);
        Assert.Equal(2, report.Findings.Count);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void The_report_declares_the_root_as_a_base_and_lists_the_advisory_and_not_checked_sections()
    {
        HostVerdict verdict = new([Behind("sdk/10.0.106/", isError: false)], ["x"], []);

        CheckReport report = DepsReports.Host(verdict, Platform);

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Rules);
        Assert.NotNull(report.Sections);
        Assert.Equal(Root, report.Sections.UriBases?["DOTNET_ROOT"]);
        Assert.Equal(2, report.Sections.Advisory?.Count);
        _ = Assert.Single(report.Sections.NotChecked!);
    }
}
