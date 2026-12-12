using System.Globalization;
using Sy11a.Deps.Rules;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The host comparison (0011 R-060, R-004): SYV0020 behind a security patch with its clock and KEV span, SYV0021 past end of
/// support, the SDK feature bands, the guards, and the order. Pure: every input is built in memory and today is an argument.
/// </summary>
public sealed class HostRulesTests
{
    private const string Runtime = "Microsoft.NETCore.App";

    private const string AspNet = "Microsoft.AspNetCore.App";

    private static readonly DateOnly _today = new(2026, 10, 24);

    private static string Cve(int number) => "CVE-2026-" + number.ToString("D4", CultureInfo.InvariantCulture);

    private static DateOnly Day(int month, int day) => new(2026, month, day);

    private static HostComponent Framework(string version, string kind = Runtime)
        => new(kind, version, $"shared/{kind}/{version}/");

    private static HostComponent Sdk(string version) => new(HostInput.Sdk, version, $"sdk/{version}/");

    /// <summary>
    /// A release listing one runtime version (as NETCore, and as AspNetCore when asked) and optional SDKs.
    /// </summary>
    private static HostRelease Release(
        string version,
        DateOnly date,
        bool security = true,
        string[]? cves = null,
        string[]? sdks = null,
        bool aspNet = false)
    {
        Dictionary<string, string> versions = new(StringComparer.Ordinal) { [Runtime] = version };
        if (aspNet)
        {
            versions[AspNet] = version;
        }

        IReadOnlyList<string> listedCves = cves ?? [];
        IReadOnlyList<string> listedSdks = sdks ?? [];
        return new HostRelease(version, date, security, listedCves, versions, listedSdks);
    }

    private static Dictionary<string, HostChannel> Channels(params HostChannel[] channels)
        => channels.ToDictionary(c => c.Channel, StringComparer.Ordinal);

    private static HostChannel Channel(string channel, DateOnly? eos, params HostRelease[] releases)
        => new(channel, eos, releases);

    private static HostVerdict Evaluate(
        IReadOnlyList<HostComponent> installed,
        IReadOnlyDictionary<string, HostChannel> channels,
        DateOnly? today = null,
        params string[] kev)
        => HostRules.Evaluate(installed, channels, new HashSet<string>(kev, StringComparer.Ordinal), today ?? _today);

    private static HostVerdict RuntimeVerdict(HostChannel channel, DateOnly? today = null)
        => Evaluate([Framework("10.0.6")], Channels(channel), today);

    private static HostFinding RuntimeFinding(HostChannel channel, DateOnly? today = null, params string[] kev)
        => Single(Evaluate([Framework("10.0.6")], Channels(channel), today, kev));

    private static HostFinding SdkFinding(string installed, HostChannel channel, DateOnly? today = null)
        => Single(Evaluate([Sdk(installed)], Channels(channel), today));

    private static HostFinding Single(HostVerdict verdict)
    {
        Assert.Empty(verdict.NotChecked);
        Assert.Empty(verdict.MissingChannels);
        return Assert.Single(verdict.Findings);
    }

    // ---- SYV0020, runtimes

    [Fact]
    public void No_later_release_at_all_is_clean()
    {
        HostVerdict verdict = Evaluate(
            [Framework("10.0.6")],
            Channels(Channel("10.0", eos: null, Release("10.0.6", Day(9, 1), cves: [Cve(1)]))));

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
        Assert.Empty(verdict.MissingChannels);
    }

    [Fact]
    public void A_later_security_release_with_no_CVEs_starts_no_clock()
    {
        HostVerdict verdict = Evaluate(
            [Framework("10.0.6")],
            Channels(Channel("10.0", eos: null, Release("10.0.7", Day(10, 1), security: true, cves: []))));

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void A_later_release_that_lists_CVEs_but_is_not_a_security_release_starts_no_clock()
    {
        HostVerdict verdict = Evaluate(
            [Framework("10.0.6")],
            Channels(Channel("10.0", eos: null, Release("10.0.7", Day(10, 1), security: false, cves: [Cve(1)]))));

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void Before_the_deadline_the_finding_is_an_advisory_with_the_days_left_and_the_exact_message()
    {
        HostVerdict verdict = Evaluate(
            [Framework("10.0.6")],
            Channels(Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)]))));

        HostFinding finding = Single(verdict);

        Assert.Equal("SYV0020", finding.RuleId);
        Assert.False(finding.IsError);
        Assert.Equal("shared/Microsoft.NETCore.App/10.0.6/", finding.Path);
        Assert.Equal(
            "Microsoft.NETCore.App 10.0.6 is behind 10.0.7 (channel 10.0): 1 CVEs in later patches (CVE-2026-0001); "
            + "clock from 2026-10-20 (10.0.7), deadline 2026-10-27, 3 days left",
            finding.Message);
    }

    [Fact]
    public void Six_days_after_the_release_is_still_an_advisory_and_the_seventh_day_is_the_error()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)]));

        HostFinding sixth = RuntimeFinding(channel, Day(10, 26));
        HostFinding seventh = RuntimeFinding(channel, Day(10, 27));
        HostFinding eighth = RuntimeFinding(channel, Day(10, 28));

        Assert.False(sixth.IsError);
        Assert.EndsWith("deadline 2026-10-27, 1 days left", sixth.Message, StringComparison.Ordinal);
        Assert.True(seventh.IsError);
        Assert.EndsWith("deadline 2026-10-27, 0 days overdue", seventh.Message, StringComparison.Ordinal);
        Assert.True(eighth.IsError);
        Assert.EndsWith("deadline 2026-10-27, 1 days overdue", eighth.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_clock_starts_at_the_earliest_qualifying_release_and_the_message_names_the_latest_later_version()
    {
        // The documents list the newest first; the order must not decide which release starts the clock. 10.0.7 lists
        // no CVEs, so it starts nothing even though it is the earliest of all.
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.9", Day(10, 20), cves: [Cve(2), Cve(3)]),
            Release("10.0.8", Day(10, 10), cves: [Cve(1), Cve(2)]),
            Release("10.0.7", Day(9, 1), security: true, cves: []),
            Release("10.0.6", Day(8, 1), cves: [Cve(99)]));

        HostFinding finding = RuntimeFinding(channel, Day(10, 15));

        Assert.False(finding.IsError);
        Assert.StartsWith("Microsoft.NETCore.App 10.0.6 is behind 10.0.9 (channel 10.0): 3 CVEs in later patches (", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith("); clock from 2026-10-10 (10.0.8), deadline 2026-10-17, 2 days left", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_CVE_count_is_distinct_across_the_qualifying_releases()
    {
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.8", Day(10, 20), cves: [Cve(2), Cve(3)]),
            Release("10.0.7", Day(10, 10), cves: [Cve(1), Cve(2)]));

        HostFinding finding = RuntimeFinding(channel, Day(10, 12));

        Assert.Contains("3 CVEs in later patches", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_to_five_ids_are_listed_in_full()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1), Cve(2), Cve(3), Cve(4), Cve(5)]));

        HostFinding finding = RuntimeFinding(channel);

        Assert.Contains("5 CVEs in later patches (CVE-2026-0001, CVE-2026-0002, CVE-2026-0003, CVE-2026-0004, CVE-2026-0005);", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('…', finding.Message);
    }

    [Fact]
    public void More_than_five_ids_show_the_first_five_then_an_ellipsis_and_the_whole_count()
    {
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.7", Day(10, 20), cves: [Cve(1), Cve(2), Cve(3), Cve(4), Cve(5), Cve(6), Cve(7)]));

        HostFinding finding = RuntimeFinding(channel);

        Assert.Contains(
            "7 CVEs in later patches (CVE-2026-0001, CVE-2026-0002, CVE-2026-0003, CVE-2026-0004, CVE-2026-0005, …);",
            finding.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("CVE-2026-0006", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_KEV_listed_CVE_makes_the_span_zero_so_the_release_day_is_the_error_and_the_message_names_it()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1), Cve(2)]));

        HostFinding finding = RuntimeFinding(channel, Day(10, 20), Cve(2));

        Assert.True(finding.IsError);
        Assert.Equal(
            "Microsoft.NETCore.App 10.0.6 is behind 10.0.7 (channel 10.0): 2 CVEs in later patches (CVE-2026-0001, CVE-2026-0002); "
            + "clock from 2026-10-20 (10.0.7), deadline 2026-10-20, 0 days overdue; in CISA KEV: CVE-2026-0002",
            finding.Message);
    }

    [Fact]
    public void A_KEV_id_that_no_later_release_lists_changes_nothing()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)]));

        HostFinding finding = RuntimeFinding(channel, Day(10, 20), Cve(77));

        Assert.False(finding.IsError);
        Assert.DoesNotContain("KEV", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_prerelease_release_in_the_metadata_is_ignored()
    {
        HostRelease prerelease = new(
            "10.0.7-rc.1",
            Day(10, 1),
            Security: true,
            [Cve(1)],
            new Dictionary<string, string>(StringComparer.Ordinal) { [Runtime] = "10.0.7" },
            []);

        HostVerdict verdict = Evaluate([Framework("10.0.6")], Channels(Channel("10.0", eos: null, prerelease)));

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void A_release_whose_versions_lack_the_kind_is_ignored_for_that_kind()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)], aspNet: false));

        HostVerdict aspNet = Evaluate([Framework("10.0.6", AspNet)], Channels(channel));
        HostVerdict runtime = RuntimeVerdict(channel);

        Assert.Empty(aspNet.Findings);
        _ = Assert.Single(runtime.Findings);
    }

    [Fact]
    public void A_runtime_at_the_latest_version_is_clean()
    {
        HostVerdict verdict = Evaluate(
            [Framework("10.0.7")],
            Channels(Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)]), Release("10.0.6", Day(9, 1), cves: [Cve(2)]))));

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void The_ids_that_are_not_CVE_ids_are_not_counted_and_not_shown()
    {
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.7", Day(10, 20), cves: [Cve(1), "not-a-cve", "CVE-26-1", "CVE-2026-123", "cve-2026-0009", "CVE-2026-0002 ", "CVE-2026-0003\n"]));

        HostFinding finding = RuntimeFinding(channel);

        Assert.Contains("1 CVEs in later patches (CVE-2026-0001);", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-cve", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_release_with_only_bad_ids_counts_as_having_no_CVEs()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: ["junk", "CVE-1-1"]));

        HostVerdict verdict = RuntimeVerdict(channel);

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void A_CVE_id_with_a_long_serial_number_is_a_CVE_id()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: ["CVE-2026-1234567"]));

        HostFinding finding = RuntimeFinding(channel);

        Assert.Contains("(CVE-2026-1234567)", finding.Message, StringComparison.Ordinal);
    }

    // ---- SYV0020, SDK bands

    [Fact]
    public void An_SDK_is_behind_a_later_patch_of_its_own_band()
    {
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.7", Day(10, 20), cves: [Cve(1)], sdks: ["10.0.107"]),
            Release("10.0.6", Day(9, 20), sdks: ["10.0.106"]));

        HostFinding finding = SdkFinding("10.0.106", channel);

        Assert.Equal("SYV0020", finding.RuleId);
        Assert.Equal("sdk/10.0.106/", finding.Path);
        Assert.StartsWith("sdk 10.0.106 is behind 10.0.107 (channel 10.0): 1 CVEs", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_SDK_whose_band_nothing_later_carries_falls_back_to_any_later_SDK()
    {
        // Only 10.0.200 is later, and no later release lists a 1xx SDK anywhere in the channel.
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.8", Day(10, 20), cves: [Cve(1)], sdks: ["10.0.200"]),
            Release("10.0.6", Day(9, 20), sdks: ["10.0.106"]));

        HostFinding finding = SdkFinding("10.0.106", channel);

        Assert.StartsWith("sdk 10.0.106 is behind 10.0.200 (channel 10.0)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_SDK_with_no_shipping_release_and_no_later_SDK_of_its_band_falls_back_too()
    {
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.8", Day(10, 20), cves: [Cve(1)], sdks: ["10.0.200"]));

        HostFinding finding = SdkFinding("10.0.106", channel);

        Assert.StartsWith("sdk 10.0.106 is behind 10.0.200", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_band_that_still_has_a_later_non_security_patch_stops_at_its_last_patch_and_a_later_security_release_of_another_band_makes_it_behind()
    {
        // The 1xx band ends at 10.0.7; 10.0.8, a later release, is compared through its newest SDK of any band (d08a).
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.8", Day(10, 20), security: true, cves: [Cve(1)], sdks: ["10.0.201"]),
            Release("10.0.7", Day(10, 1), security: false, sdks: ["10.0.107"]),
            Release("10.0.6", Day(9, 1), sdks: ["10.0.106"]));

        HostVerdict verdict = Evaluate([Sdk("10.0.106")], Channels(channel));

        HostFinding finding = Single(verdict);

        Assert.StartsWith("sdk 10.0.106 is behind 10.0.201 (channel 10.0): 1 CVEs", finding.Message, StringComparison.Ordinal);
        Assert.Contains("clock from 2026-10-20 (10.0.8)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_band_the_channel_stopped_patching_is_behind_through_the_other_bands()
    {
        // 8.0.205 shipped in 8.0.5; the later security releases list only 1xx and 4xx SDKs.
        HostChannel channel = Channel(
            "8.0",
            eos: null,
            Release("8.0.7", Day(9, 1), cves: [Cve(2)], sdks: ["8.0.107", "8.0.407"]),
            Release("8.0.6", Day(8, 1), cves: [Cve(1)], sdks: ["8.0.106", "8.0.406"]),
            Release("8.0.5", Day(7, 1), sdks: ["8.0.105", "8.0.205", "8.0.405"]));

        HostFinding finding = SdkFinding("8.0.205", channel, Day(9, 3));

        Assert.Equal("SYV0020", finding.RuleId);
        Assert.StartsWith("sdk 8.0.205 is behind 8.0.407 (channel 8.0): 2 CVEs", finding.Message, StringComparison.Ordinal);
        Assert.Contains("clock from 2026-08-01 (8.0.6)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_SDK_shipped_with_a_newer_band_in_the_latest_release_is_not_behind_that_other_band()
    {
        // 10.0.107 shipped in 10.0.7 together with 10.0.201, and no later release exists.
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.7", Day(10, 20), security: true, cves: [Cve(1)], sdks: ["10.0.107", "10.0.201"]));

        HostVerdict verdict = Evaluate([Sdk("10.0.107")], Channels(channel));

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    [Fact]
    public void The_same_SDK_is_behind_through_a_later_security_release_that_lists_only_another_band()
    {
        HostChannel channel = Channel(
            "10.0",
            eos: null,
            Release("10.0.8", Day(10, 22), security: true, cves: [Cve(2)], sdks: ["10.0.202"]),
            Release("10.0.7", Day(10, 20), security: true, cves: [Cve(1)], sdks: ["10.0.107", "10.0.201"]));

        HostFinding finding = SdkFinding("10.0.107", channel);

        Assert.Equal("SYV0020", finding.RuleId);
        Assert.StartsWith("sdk 10.0.107 is behind 10.0.202 (channel 10.0): 1 CVEs", finding.Message, StringComparison.Ordinal);
        Assert.Contains("clock from 2026-10-22 (10.0.8)", finding.Message, StringComparison.Ordinal);
    }

    private static HostChannel EightZero()
    {
        return Channel(
            "8.0",
            eos: null,
            Release("8.0.9", Day(10, 20), security: true, cves: [Cve(1)], sdks: ["8.0.109", "8.0.309"]),
            Release("8.0.8", Day(10, 1), security: false, sdks: ["8.0.108", "8.0.208", "8.0.308"]),
            Release("8.0.7", Day(9, 1), security: false, sdks: ["8.0.107", "8.0.207", "8.0.307"]));
    }

    [Theory]
    [InlineData("8.0.207")]
    [InlineData("8.0.208")]
    public void An_SDK_of_a_band_the_latest_release_dropped_is_behind_it_through_the_newest_SDK_of_any_band(string installed)
    {
        HostFinding finding = SdkFinding(installed, EightZero());

        Assert.Equal("SYV0020", finding.RuleId);
        Assert.StartsWith($"sdk {installed} is behind 8.0.309 (channel 8.0): 1 CVEs", finding.Message, StringComparison.Ordinal);
        Assert.Contains("clock from 2026-10-20 (8.0.9)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_SDK_of_a_band_the_latest_release_still_lists_is_behind_through_its_own_band()
    {
        HostFinding finding = SdkFinding("8.0.108", EightZero());

        Assert.StartsWith("sdk 8.0.108 is behind 8.0.109 (channel 8.0): 1 CVEs", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_CVE_id_with_non_ASCII_digits_is_not_a_CVE_id()
    {
        const string arabicIndic = "CVE-\u0662\u0660\u0662\u0666-\u0661\u0662\u0663\u0664";
        HostChannel channel = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [arabicIndic]));

        HostVerdict verdict = RuntimeVerdict(channel);

        Assert.Empty(verdict.Findings);
    }

    // ---- guards

    [Fact]
    public void An_unparseable_installed_version_is_not_checked_with_the_exact_text()
    {
        HostVerdict verdict = Evaluate([Framework("10.0.6-rc.1")], Channels(Channel("10.0", eos: null)));

        Assert.Empty(verdict.Findings);
        Assert.Equal(
            ["Microsoft.NETCore.App 10.0.6-rc.1: a prerelease or unrecognised version is not compared"],
            verdict.NotChecked);
        Assert.Empty(verdict.MissingChannels);
    }

    [Fact]
    public void A_framework_the_metadata_does_not_carry_is_not_checked_with_the_exact_text()
    {
        HostVerdict verdict = Evaluate([Framework("10.0.6", "Microsoft.Foo.App")], Channels(Channel("10.0", eos: null)));

        Assert.Empty(verdict.Findings);
        Assert.Equal(
            ["Microsoft.Foo.App 10.0.6: a framework the release metadata does not carry is not compared"],
            verdict.NotChecked);
    }

    [Fact]
    public void An_unparseable_version_of_an_unknown_framework_is_named_for_its_version_first()
    {
        HostVerdict verdict = Evaluate([Framework("1.0.0-x", "Microsoft.Foo.App")], Channels());

        Assert.Equal(["Microsoft.Foo.App 1.0.0-x: a prerelease or unrecognised version is not compared"], verdict.NotChecked);
    }

    [Fact]
    public void A_channel_absent_from_the_catalog_is_listed_once_for_two_components_of_it()
    {
        HostVerdict verdict = Evaluate(
            [Framework("9.0.1"), Sdk("9.0.100"), Framework("10.0.1"), Framework("9.0.1", AspNet)],
            Channels(Channel("10.0", eos: null)));

        Assert.Equal(["9.0"], verdict.MissingChannels);
        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    [Fact]
    public void Nothing_installed_gives_an_empty_verdict()
    {
        HostVerdict verdict = Evaluate([], Channels());

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
        Assert.Empty(verdict.MissingChannels);
    }

    // ---- SYV0021

    [Fact]
    public void Past_the_end_of_support_date_is_an_error_with_the_exact_message()
    {
        HostFinding finding = Single(Evaluate([Framework("9.0.1")], Channels(Channel("9.0", Day(11, 10))), Day(11, 11)));

        Assert.Equal("SYV0021", finding.RuleId);
        Assert.True(finding.IsError);
        Assert.Equal("shared/Microsoft.NETCore.App/9.0.1/", finding.Path);
        Assert.Equal("Microsoft.NETCore.App 9.0.1: channel 9.0 reached end of support on 2026-11-10", finding.Message);
    }

    [Fact]
    public void On_the_end_of_support_date_itself_it_is_an_error()
    {
        HostFinding finding = Single(Evaluate([Framework("9.0.1")], Channels(Channel("9.0", Day(11, 10))), Day(11, 10)));

        Assert.True(finding.IsError);
        Assert.Contains("reached end of support on 2026-11-10", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ninety_days_before_the_end_of_support_date_it_is_an_advisory_with_the_days_left()
    {
        DateOnly eos = Day(11, 10);

        HostFinding finding = Single(Evaluate([Framework("9.0.1")], Channels(Channel("9.0", eos)), eos.AddDays(-90)));

        Assert.Equal("SYV0021", finding.RuleId);
        Assert.False(finding.IsError);
        Assert.Equal("Microsoft.NETCore.App 9.0.1: channel 9.0 reaches end of support on 2026-11-10, 90 days left", finding.Message);
    }

    [Fact]
    public void The_day_before_the_end_of_support_date_is_an_advisory_with_one_day_left()
    {
        HostFinding finding = SdkFinding("9.0.100", Channel("9.0", Day(11, 10)), Day(11, 9));

        Assert.False(finding.IsError);
        Assert.EndsWith("reaches end of support on 2026-11-10, 1 days left", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ninety_one_days_before_the_end_of_support_date_is_silent()
    {
        DateOnly eos = Day(11, 10);

        HostVerdict verdict = Evaluate([Framework("9.0.1")], Channels(Channel("9.0", eos)), eos.AddDays(-91));

        Assert.Empty(verdict.Findings);
    }

    [Fact]
    public void A_channel_without_an_end_of_support_date_has_no_SYV0021()
    {
        HostVerdict verdict = Evaluate([Framework("9.0.1")], Channels(Channel("9.0", eos: null)), Day(12, 31));

        Assert.Empty(verdict.Findings);
    }

    // ---- order

    [Fact]
    public void Findings_follow_the_input_order_and_SYV0020_comes_before_SYV0021_for_one_component()
    {
        HostChannel channel = Channel("9.0", Day(10, 1), Release("9.0.2", Day(9, 1), cves: [Cve(1)], sdks: ["9.0.101"]));
        HostComponent first = Sdk("9.0.100");
        HostComponent second = Framework("9.0.1");

        HostVerdict verdict = Evaluate([first, second], Channels(channel));

        Assert.Equal(
            [("SYV0020", first.Path), ("SYV0021", first.Path), ("SYV0020", second.Path), ("SYV0021", second.Path)],
            verdict.Findings.Select(f => (f.RuleId, f.Path)));
    }

    [Fact]
    public void The_verdict_does_not_change_when_the_catalog_is_keyed_with_another_comparer()
    {
        Dictionary<string, HostChannel> channels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["10.0"] = Channel("10.0", eos: null, Release("10.0.7", Day(10, 20), cves: [Cve(1)])),
        };

        HostVerdict verdict = HostRules.Evaluate([Framework("10.0.6")], channels, new HashSet<string>(StringComparer.OrdinalIgnoreCase), _today);

        _ = Assert.Single(verdict.Findings);
    }
}
