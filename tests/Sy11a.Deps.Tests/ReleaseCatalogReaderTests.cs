using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The release catalog (0011 R-060) read from a temp mirror through <see cref="MirrorStore"/>: the channels' releases, the end
/// of support dates, the CVE ids and the KEV id set of the fixture mirror, and the problems of a channel file that is
/// missing, malformed or of the wrong type (whole or nothing: a channel with a problem is not given at all).
/// </summary>
public sealed class ReleaseCatalogReaderTests
{
    private static readonly DateTimeOffset _then = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] _both = ["10.0", "9.0"];

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    private static ReleaseCatalog Load(TempRepository directory, params string[] channels)
        => ReleaseCatalogReader.Load(new MirrorStore(MirrorDirectory(directory)), channels);

    private static TempRepository SeededMirror()
    {
        TempRepository directory = TempRepository.CreateNonRepository();
        MirrorFixtures.Seed(MirrorDirectory(directory), _then);
        return directory;
    }

    // The 10.0 channel file of the fixtures, edited as a JSON tree and planted with a sidecar that vouches for the edit.
    private static void PlantChannel10(TempRepository directory, Action<JsonObject> edit)
    {
        JsonObject root = JsonNode.Parse(MirrorFixtures.Read(MirrorFixtures.ChannelsFile10))!.AsObject();
        edit(root);
        MirrorFixtures.PlantBytes(
            MirrorDirectory(directory),
            MirrorFixtures.ChannelsFile10,
            Encoding.UTF8.GetBytes(root.ToJsonString()),
            new Uri(MirrorStub.Channel10),
            _then);
    }

    private static ReleaseCatalog LoadEdited(Action<JsonObject> edit, params string[] channels)
    {
        using TempRepository directory = SeededMirror();
        PlantChannel10(directory, edit);
        return Load(directory, channels);
    }

    private static void PlantKev(TempRepository directory, byte[] data)
        => MirrorFixtures.PlantBytes(MirrorDirectory(directory), "cisa-kev.json", data, new Uri(MirrorStub.Kev), _then);

    private static void AssertOnlyChannel9(ReleaseCatalog catalog)
        => Assert.Equal(["9.0"], catalog.Channels.Keys, StringComparer.Ordinal);

    private static void AssertUnreadableOfFirstRelease(ReleaseCatalog catalog)
    {
        string problem = Assert.Single(catalog.Problems);
        Assert.StartsWith("dotnet-releases-10.0: unreadable: ", problem, StringComparison.Ordinal);
        Assert.EndsWith(" of release 10.0.14", problem, StringComparison.Ordinal);
        Assert.Empty(catalog.Channels);
    }

    private static JsonObject FirstRelease(JsonObject root) => root["releases"]![0]!.AsObject();

    // ---- the fixture mirror

    [Fact]
    public void The_fixture_mirror_gives_both_channels_with_no_problem()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, _both);

        Assert.Empty(catalog.Problems);
        Assert.Equal(["10.0", "9.0"], catalog.Channels.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void A_channel_has_its_end_of_support_date_and_its_releases_in_the_documents_order()
    {
        using TempRepository directory = SeededMirror();

        ChannelReleases channel = Load(directory, _both).Channels["10.0"];

        Assert.Equal("10.0", channel.Channel);
        Assert.Equal(new DateOnly(2028, 11, 14), channel.EndOfSupport);
        Assert.Equal([PlatformFixtures.LatestRuntime, "10.0.13"], channel.Releases.Select(r => r.Version), StringComparer.Ordinal);
        Assert.Equal(new DateOnly(2026, 11, 10), Load(directory, _both).Channels["9.0"].EndOfSupport);
    }

    [Fact]
    public void A_release_has_its_date_its_security_flag_its_CVE_ids_its_runtimes_and_its_SDKs()
    {
        using TempRepository directory = SeededMirror();

        ReleaseEntry release = Load(directory, "10.0").Channels["10.0"].Releases[0];

        Assert.Equal(PlatformFixtures.LatestRuntime, release.Version);
        Assert.Equal(new DateOnly(2026, 10, 25), release.Date);
        Assert.True(release.Security);
        Assert.Equal(["CVE-2026-111497", "CVE-2026-70197", "CVE-2026-102870", "CVE-2026-114148"], release.Cves);
        Assert.Equal(PlatformFixtures.LatestRuntime, release.Runtime);
        Assert.Equal(PlatformFixtures.LatestRuntime, release.AspNetCore);
        Assert.Equal(PlatformFixtures.LatestRuntime, release.WindowsDesktop);
        Assert.Equal(["10.0.403"], release.Sdks);
        Assert.Equal(44, Load(directory, "10.0").Channels["10.0"].Releases[1].Cves.Count);
    }

    [Fact]
    public void The_KEV_feed_gives_its_CVE_ids_as_an_ordinal_set()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Equal(3, catalog.KevCves.Count);
        Assert.Contains("CVE-2026-114625", catalog.KevCves);
        Assert.Contains("CVE-2026-110447", catalog.KevCves);
        Assert.Contains("CVE-2026-106931", catalog.KevCves);
        Assert.DoesNotContain("cve-2026-114625", catalog.KevCves);
    }

    [Fact]
    public void Only_the_requested_channels_are_in_the_catalog()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, "9.0");

        AssertOnlyChannel9(catalog);
        Assert.Empty(catalog.Problems);
    }

    [Fact]
    public void A_requested_channel_the_index_does_not_list_is_a_problem_and_the_others_are_still_given()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, "8.0", "10.0");

        Assert.Equal(["8.0: no mirror source for the channel"], catalog.Problems);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    // ---- sources that are not there

    [Fact]
    public void A_channel_file_that_is_missing_is_a_problem_and_no_channel()
    {
        using TempRepository directory = SeededMirror();
        File.Delete(Path.Combine(MirrorDirectory(directory), MirrorFixtures.ChannelsFile10));

        ReleaseCatalog catalog = Load(directory, _both);

        Assert.Equal(["dotnet-releases-10.0: missing"], catalog.Problems);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_missing_index_is_a_problem_and_every_requested_channel_reads_as_unlisted()
    {
        using TempRepository directory = SeededMirror();
        File.Delete(Path.Combine(MirrorDirectory(directory), "dotnet-releases-index.json"));

        ReleaseCatalog catalog = Load(directory, _both);

        Assert.Equal(
            ["dotnet-releases-index: missing", "10.0: no mirror source for the channel", "9.0: no mirror source for the channel"],
            catalog.Problems);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void A_missing_KEV_feed_is_a_problem_and_an_empty_set()
    {
        using TempRepository directory = SeededMirror();
        File.Delete(Path.Combine(MirrorDirectory(directory), "cisa-kev.json"));

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Equal(["cisa-kev: missing"], catalog.Problems);
        Assert.Empty(catalog.KevCves);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void A_KEV_document_without_its_array_is_an_unreadable_problem_and_an_empty_set()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, "{\"vulnerabilities\":{}}"u8.ToArray());

        ReleaseCatalog catalog = Load(directory, "10.0");

        string problem = Assert.Single(catalog.Problems);
        Assert.StartsWith("cisa-kev: unreadable: ", problem, StringComparison.Ordinal);
        Assert.Empty(catalog.KevCves);
    }

    [Fact]
    public void A_channel_file_nested_deeper_than_the_limit_is_refused_and_no_channel_is_given()
    {
        using TempRepository directory = SeededMirror();
        MirrorFixtures.PlantBytes(
            MirrorDirectory(directory), MirrorFixtures.ChannelsFile10, MirrorFixtures.ArrayHolding("releases", 100), new Uri(MirrorStub.Channel10), _then);

        ReleaseCatalog catalog = Load(directory, _both);

        string problem = Assert.Single(catalog.Problems);
        Assert.StartsWith("dotnet-releases-10.0: unreadable: ", problem, StringComparison.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_channel_file_whose_hash_does_not_match_its_sidecar_is_unreadable_and_no_channel()
    {
        using TempRepository directory = SeededMirror();
        string file = Path.Combine(MirrorDirectory(directory), MirrorFixtures.ChannelsFile10);
        byte[] data = File.ReadAllBytes(file);
        data[data.Length / 2] ^= 1;
        File.WriteAllBytes(file, data);

        ReleaseCatalog catalog = Load(directory, _both);

        string problem = Assert.Single(catalog.Problems);
        Assert.StartsWith("dotnet-releases-10.0: unreadable: ", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("10.0", catalog.Channels.Keys, StringComparer.Ordinal);
    }

    // ---- members of the wrong shape (whole or nothing)

    [Theory]
    [InlineData("release-date", "\"25/10/2026\"", "release-date of release 10.0.14")]
    [InlineData("release-date", "20261025", "release-date of release 10.0.14")]
    [InlineData("release-date", "\"2026-10-25T00:00:00Z\"", "release-date of release 10.0.14")]
    [InlineData("security", "\"yes\"", "security of release 10.0.14")]
    [InlineData("security", "1", "security of release 10.0.14")]
    [InlineData("cve-list", "{}", "cve-list of release 10.0.14")]
    [InlineData("cve-list", "\"CVE-2026-1\"", "cve-list of release 10.0.14")]
    public void A_release_member_of_the_wrong_shape_is_one_unreadable_problem_and_the_channel_is_not_given(
        string member, string json, string expectedTail)
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)[member] = JsonNode.Parse(json), _both);

        string problem = Assert.Single(catalog.Problems);
        Assert.Equal("dotnet-releases-10.0: unreadable: " + expectedTail, problem);
        AssertOnlyChannel9(catalog);
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("2028/11/14")]
    public void An_end_of_support_date_that_is_not_a_date_is_unreadable_and_the_channel_is_not_given(string text)
    {
        ReleaseCatalog catalog = LoadEdited(root => root["eol-date"] = text, _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: eol-date"], catalog.Problems);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void An_end_of_support_date_that_is_a_number_is_unreadable_too()
    {
        ReleaseCatalog catalog = LoadEdited(root => root["eol-date"] = 2028, "10.0");

        Assert.Equal(["dotnet-releases-10.0: unreadable: eol-date"], catalog.Problems);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void A_CVE_entry_whose_id_is_not_a_string_is_unreadable()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["cve-list"]![0]!["cve-id"] = 5, "10.0");

        AssertUnreadableOfFirstRelease(catalog);
    }

    [Fact]
    public void A_runtime_version_that_is_not_a_string_is_unreadable()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["runtime"]!["version"] = 5, "10.0");

        AssertUnreadableOfFirstRelease(catalog);
    }

    [Fact]
    public void An_SDK_version_that_is_not_a_string_is_unreadable()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["sdks"]![0]!["version"] = 403, "10.0");

        AssertUnreadableOfFirstRelease(catalog);
    }

    [Theory]
    [InlineData("5", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    [InlineData("{}", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    [InlineData("[\"10.0.14\"]", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    public void A_release_version_that_is_not_a_string_is_unreadable_and_the_channel_is_not_given(string json, string expected)
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["release-version"] = JsonNode.Parse(json), _both);

        Assert.Equal([expected], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Theory]
    [InlineData("v8.0.9", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    [InlineData("8.0", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    [InlineData("", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    [InlineData("8.0.99999999999", "dotnet-releases-10.0: unreadable: release-version of releases[0]")]
    public void A_release_version_string_that_is_not_a_version_is_unreadable_and_the_channel_is_not_given(string version, string expected)
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["release-version"] = version, _both);

        Assert.Equal([expected], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Theory]
    [InlineData("10.0.0-preview.7.25380.108")]
    [InlineData("9.0.0-rc.1.24431.7")]
    public void A_prerelease_release_version_reads_without_a_problem_and_the_rules_ignore_it(string version)
    {
        using TempRepository directory = SeededMirror();
        int before = ReleaseCountOfChannel10(directory);
        PlantChannel10(directory, root =>
        {
            JsonNode copy = FirstRelease(root).DeepClone();
            copy["release-version"] = version;
            root["releases"]!.AsArray().Add(copy);
        });

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal(before + 1, catalog.Channels["10.0"].Releases.Count);
        Assert.Contains(catalog.Channels["10.0"].Releases, r => string.Equals(r.Version, version, StringComparison.Ordinal));
    }

    [Fact]
    public void A_version_component_of_nine_digits_reads()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["release-version"] = "8.0.999999999", "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal("8.0.999999999", catalog.Channels["10.0"].Releases[0].Version);
    }

    [Theory]
    [InlineData("runtime", "v8.0.9", "runtime.version")]
    [InlineData("aspnetcore-runtime", "8.0", "aspnetcore-runtime.version")]
    [InlineData("windowsdesktop", "8.0.99999999999", "windowsdesktop.version")]
    public void A_component_version_of_the_wrong_shape_is_unreadable_and_the_channel_is_not_given(string member, string version, string label)
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)[member]!["version"] = version, _both);

        Assert.Equal([$"dotnet-releases-10.0: unreadable: {label} of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void The_single_sdk_of_a_release_without_an_sdks_array_is_checked_for_its_version_shape()
    {
        using TempRepository directory = SeededMirror();
        PlantChannel10(directory, root =>
        {
            JsonObject release = FirstRelease(root);
            _ = release.Remove("sdks");
            release["sdk"]!["version"] = "v10.0.403";
        });

        ReleaseCatalog catalog = Load(directory, _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: sdk.version of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void An_sdks_entry_version_of_the_wrong_shape_is_unreadable_and_the_channel_is_not_given()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["sdks"]![0]!["version"] = "8.0", _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: sdks.version of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_prerelease_runtime_and_SDK_version_reads_without_a_problem()
    {
        using TempRepository directory = SeededMirror();
        PlantChannel10(directory, root =>
        {
            FirstRelease(root)["runtime"]!["version"] = "10.0.0-preview.7.25380.108";
            FirstRelease(root)["sdks"]![0]!["version"] = "9.0.100-rc.1.24431.7";
        });

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    private static int ReleaseCountOfChannel10(TempRepository directory)
        => Load(directory, "10.0").Channels["10.0"].Releases.Count;

    [Fact]
    public void A_releases_entry_that_is_not_an_object_is_unreadable_and_the_channel_is_not_given()
    {
        int position = -1;
        ReleaseCatalog catalog = LoadEdited(
            root =>
            {
                JsonArray releases = root["releases"]!.AsArray();
                position = releases.Count;
                releases.Add(JsonValue.Create("10.0.99"));
            },
            _both);

        string expected = string.Create(
            CultureInfo.InvariantCulture, $"dotnet-releases-10.0: unreadable: releases entry of releases[{position}]");
        Assert.Equal([expected], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_releases_entry_that_is_not_an_object_at_the_front_names_position_zero()
    {
        ReleaseCatalog catalog = LoadEdited(root => root["releases"]!.AsArray().Insert(0, JsonValue.Create(7)), _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: releases entry of releases[0]"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_releases_array_of_two_hundred_thousand_entries_is_read_in_linear_time_and_the_last_entry_names_its_position()
    {
        const int Empty = 200_000;
        using TempRepository directory = SeededMirror();
        PlantChannel10(directory, root =>
        {
            JsonArray releases = root["releases"]!.AsArray();
            releases.Clear();
            for (int index = 0; index < Empty; index++)
            {
                releases.Add(new JsonObject());
            }

            releases.Add(JsonValue.Create(7));
        });
        Stopwatch watch = Stopwatch.StartNew();

        ReleaseCatalog catalog = Load(directory, _both);

        watch.Stop();
        // An empty object has no date, so its release is skipped without a problem: the one problem is the entry after them.
        Assert.Equal(
            [string.Create(CultureInfo.InvariantCulture, $"dotnet-releases-10.0: unreadable: releases entry of releases[{Empty}]")],
            catalog.Problems,
            StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the read returned after " + watch.Elapsed.ToString("c", CultureInfo.InvariantCulture));
    }

    private const string CapLine = "dotnet-releases-10.0: unreadable: more problems not listed";

    private static void AddBad(JsonArray array, int count)
    {
        for (int index = 0; index < count; index++)
        {
            array.Add(JsonValue.Create(7));
        }
    }

    [Fact]
    public void A_hostile_releases_array_adds_at_most_one_hundred_problems_and_one_closing_line()
    {
        ReleaseCatalog catalog = LoadEdited(root => AddBad(root["releases"]!.AsArray(), 10_000), "10.0");

        // The fixture's own two releases read clean, so every problem is one of the bad entries.
        Assert.Equal(101, catalog.Problems.Count);
        Assert.All(catalog.Problems.Take(100), problem => Assert.StartsWith("dotnet-releases-10.0: unreadable: releases entry of releases[", problem, StringComparison.Ordinal));
        Assert.Equal(CapLine, catalog.Problems[100]);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void A_hostile_cve_list_is_capped_with_the_closing_line_once_and_the_later_releases_add_nothing()
    {
        ReleaseCatalog catalog = LoadEdited(
            root =>
            {
                JsonArray list = [];
                AddBad(list, 10_000);
                FirstRelease(root)["cve-list"] = list;
            },
            "10.0");

        Assert.Equal(101, catalog.Problems.Count);
        Assert.All(catalog.Problems.Take(100), problem => Assert.Equal("dotnet-releases-10.0: unreadable: cve-list entry of release 10.0.14", problem));
        Assert.Equal(CapLine, catalog.Problems[100]);
        Assert.Equal(1, catalog.Problems.Count(problem => string.Equals(problem, CapLine, StringComparison.Ordinal)));
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void A_valid_channel_requested_beside_a_hostile_one_is_still_given_and_adds_no_problem()
    {
        ReleaseCatalog catalog = LoadEdited(root => AddBad(root["releases"]!.AsArray(), 10_000), _both);

        Assert.Equal(101, catalog.Problems.Count);
        Assert.Equal(CapLine, catalog.Problems[100]);
        Assert.DoesNotContain(catalog.Problems, problem => problem.StartsWith("dotnet-releases-9.0", StringComparison.Ordinal));
        AssertOnlyChannel9(catalog);
        Assert.NotEmpty(catalog.Channels["9.0"].Releases);
    }

    [Fact]
    public void A_release_without_a_release_version_names_its_position_for_a_faulty_member()
    {
        ReleaseCatalog catalog = LoadEdited(
            root =>
            {
                _ = FirstRelease(root).Remove("release-version");
                FirstRelease(root)["security"] = "yes";
            },
            _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: security of releases[0]"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_release_without_a_release_version_and_no_fault_reads_with_an_empty_version()
    {
        ReleaseCatalog catalog = LoadEdited(root => _ = FirstRelease(root).Remove("release-version"), "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal(string.Empty, catalog.Channels["10.0"].Releases[0].Version);
    }

    [Fact]
    public void The_position_of_a_release_counts_a_preceding_entry_that_is_not_an_object()
    {
        ReleaseCatalog catalog = LoadEdited(
            root =>
            {
                JsonObject first = FirstRelease(root);
                root["releases"]!.AsArray().Insert(0, JsonValue.Create(7));
                first["release-version"] = string.Empty;
            },
            _both);

        Assert.Equal(
            [
                "dotnet-releases-10.0: unreadable: releases entry of releases[0]",
                "dotnet-releases-10.0: unreadable: release-version of releases[1]",
            ],
            catalog.Problems,
            StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void An_sdks_entry_version_of_the_wrong_kind_is_unreadable_under_the_full_label()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["sdks"]![0]!["version"] = 403, _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: sdks.version of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void A_runtime_version_of_the_wrong_kind_is_unreadable_under_the_full_label()
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)["runtime"]!["version"] = 5, _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: runtime.version of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Fact]
    public void An_sdks_version_of_the_wrong_shape_is_refused_while_the_cve_id_reads_as_before()
    {
        ReleaseCatalog catalog = LoadEdited(
            root =>
            {
                FirstRelease(root)["sdks"]![0]!["version"] = "v10.0.403";
                FirstRelease(root)["cve-list"]![0]!["cve-id"] = "not-a-version-at-all";
            },
            _both);

        Assert.Equal(["dotnet-releases-10.0: unreadable: sdks.version of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Theory]
    [InlineData("cve-list")]
    [InlineData("sdks")]
    public void An_array_entry_that_is_not_an_object_is_unreadable_and_the_channel_is_not_given(string array)
    {
        ReleaseCatalog catalog = LoadEdited(root => FirstRelease(root)[array]!.AsArray().Add(JsonValue.Create(7)), _both);

        Assert.Equal([$"dotnet-releases-10.0: unreadable: {array} entry of release 10.0.14"], catalog.Problems, StringComparer.Ordinal);
        AssertOnlyChannel9(catalog);
    }

    [Theory]
    [InlineData("{\"vulnerabilities\":[\"CVE-2026-1\"]}", "cisa-kev: unreadable: vulnerabilities entry")]
    [InlineData("{\"vulnerabilities\":[{\"cveID\":\"CVE-2026-1\"},5]}", "cisa-kev: unreadable: vulnerabilities entry")]
    [InlineData("{\"vulnerabilities\":[{\"cveID\":7}]}", "cisa-kev: unreadable: cveID")]
    public void A_KEV_entry_of_the_wrong_shape_is_an_unreadable_problem_and_an_empty_set(string json, string expected)
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, Encoding.UTF8.GetBytes(json));

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Equal([expected], catalog.Problems, StringComparer.Ordinal);
        Assert.Empty(catalog.KevCves);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void A_KEV_entry_without_a_cveID_is_absent_and_not_a_problem()
    {
        using TempRepository directory = SeededMirror();
        byte[] kev = Encoding.UTF8.GetBytes("{\"vulnerabilities\":[{\"cveID\":\"CVE-2026-1\"},{\"cveID\":null},{}]}");
        PlantKev(directory, kev);

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal(["CVE-2026-1"], catalog.KevCves, StringComparer.Ordinal);
    }

    [Fact]
    public void A_wrong_shape_in_one_channel_does_not_hide_the_other_channels_data()
    {
        ReleaseCatalog catalog = LoadEdited(root => root["eol-date"] = "soon", _both);

        Assert.Equal(new DateOnly(2026, 11, 10), catalog.Channels["9.0"].EndOfSupport);
        Assert.Equal(3, catalog.KevCves.Count);
    }

    // ---- absent is not wrong

    [Fact]
    public void Members_that_are_missing_or_null_are_absent_and_not_a_problem()
    {
        using TempRepository directory = SeededMirror();
        PlantChannel10(directory, root =>
        {
            root["eol-date"] = null;
            JsonObject release = FirstRelease(root);
            release["cve-list"] = null;
            release["aspnetcore-runtime"] = null;
            _ = release.Remove("windowsdesktop");
        });

        ReleaseCatalog catalog = Load(directory, "10.0");

        Assert.Empty(catalog.Problems);
        ChannelReleases channel = catalog.Channels["10.0"];
        Assert.Null(channel.EndOfSupport);
        Assert.Empty(channel.Releases[0].Cves);
        Assert.Null(channel.Releases[0].AspNetCore);
        Assert.Null(channel.Releases[0].WindowsDesktop);
        Assert.Equal(PlatformFixtures.LatestRuntime, channel.Releases[0].Runtime);
    }

    [Fact]
    public void A_release_that_predates_the_sdks_array_reads_its_one_sdk()
    {
        ReleaseCatalog catalog = LoadEdited(root => _ = FirstRelease(root).Remove("sdks"), "10.0");

        Assert.Empty(catalog.Problems);
        Assert.Equal(["10.0.403"], catalog.Channels["10.0"].Releases[0].Sdks);
    }

    [Fact]
    public void The_catalog_copies_its_inputs_so_that_the_comparers_are_ordinal()
    {
        ReleaseCatalog catalog = new(
            new Dictionary<string, ChannelReleases>(StringComparer.OrdinalIgnoreCase) { ["10.0"] = new ChannelReleases("10.0", EndOfSupport: null, []) },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CVE-2026-1" },
            []);

        Assert.False(catalog.KevCves.Contains("cve-2026-1"));
        Assert.True(catalog.KevCves.Contains("CVE-2026-1"));
        _ = Assert.Single(catalog.Channels);
    }
}
