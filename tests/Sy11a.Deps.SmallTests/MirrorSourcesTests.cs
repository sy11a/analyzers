using System.Net;
using System.Text.Json;
using Sy11a.Deps.Cli;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The sources of the mirror (0011 R-020): the fixed ones, the accept and refuse table for an index entry, and the reading
/// of an index document in memory.
/// </summary>
public sealed class MirrorSourcesTests
{
    private const string ValidUrl = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json";

    private static IReadOnlyList<(string Channel, string Url)>? Listed(string json)
    {
        using JsonDocument index = JsonDocument.Parse(json);
        return MirrorSources.ListedChannels(index);
    }

    private static void AssertSource(MirrorSource source, string id, string fileName, string address)
    {
        Assert.Equal(id, source.Id);
        Assert.Equal(fileName, source.FileName);
        Assert.Equal(new Uri(address), source.Uri);
    }

    [Fact]
    public void The_release_index_is_one_fixed_https_url_and_file()
    {
        MirrorSource source = MirrorSources.ReleaseIndex;

        AssertSource(source, "dotnet-releases-index", "dotnet-releases-index.json", "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json");
    }

    [Fact]
    public void The_kev_feed_is_one_fixed_https_url_and_file()
    {
        MirrorSource source = MirrorSources.Kev;

        AssertSource(source, "cisa-kev", "cisa-kev.json", "https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json");
    }

    [Fact]
    public void The_caps_are_64_megabytes_and_a_json_depth_of_64()
    {
        Assert.Equal(64L * 1024 * 1024, MirrorSources.MaxBytes);
        Assert.Equal(64, MirrorSources.MaxJsonDepth);
    }

    [Fact]
    public void The_mirror_error_id_is_the_one_the_command_line_reports()
    {
        Assert.Equal("SYV-MIRROR", MirrorErrors.Mirror);
        Assert.Equal(MirrorErrors.Mirror, GateErrors.Mirror);
    }

    [Fact]
    public void The_default_handler_follows_no_redirect_and_decompresses_nothing()
    {
        using HttpMessageHandler handler = MirrorDownloader.CreateDefaultHandler();

        SocketsHttpHandler sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.Equal(DecompressionMethods.None, sockets.AutomaticDecompression);
    }

    [Theory]
    [InlineData("10.0")]
    [InlineData("9.0")]
    [InlineData("0.0")]
    [InlineData("1.1")]
    [InlineData("999.999")]
    public void A_channel_version_of_digits_dot_digits_is_accepted(string channel)
    {
        MirrorSource? source = MirrorSources.Channel(channel, ValidUrl);

        Assert.NotNull(source);
        AssertSource(source, $"dotnet-releases-{channel}", $"dotnet-releases-{channel}.json", ValidUrl);
    }

    [Theory]
    [InlineData("10")]
    [InlineData("1.0.0")]
    [InlineData("../1.0")]
    [InlineData("..")]
    [InlineData("10.0\n")]
    [InlineData("10.0\r\n")]
    [InlineData("\n10.0")]
    [InlineData(" 10.0")]
    [InlineData("10.0 ")]
    [InlineData("1234.0")]
    [InlineData("10.1234")]
    [InlineData("10.")]
    [InlineData(".0")]
    [InlineData("a.b")]
    [InlineData("-1.0")]
    [InlineData("1.0/..")]
    [InlineData("1/0.0")]
    [InlineData("")]
    [InlineData("١٠.٠")]
    public void A_channel_version_that_is_not_digits_dot_digits_is_refused(string channel)
        => Assert.Null(MirrorSources.Channel(channel, ValidUrl));

    [Theory]
    [InlineData("https://BUILDS.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://builds.dotnet.microsoft.com:443/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://builds.dotnet.microsoft.com/anything/at/all.json")]
    public void A_https_url_on_the_one_host_and_default_port_is_accepted(string address)
    {
        MirrorSource? source = MirrorSources.Channel("10.0", address);

        Assert.NotNull(source);
        Assert.Equal(new Uri(address), source.Uri);
    }

    [Theory]
    [InlineData("http://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://evil.example/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://builds.dotnet.microsoft.com.evil.example/10.0/releases.json")]
    [InlineData("https://evilbuilds.dotnet.microsoft.com/10.0/releases.json")]
    [InlineData("https://dotnet.microsoft.com/10.0/releases.json")]
    [InlineData("https://builds.dotnet.microsoft.com:8443/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://user@builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("https://user:secret@builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("ftp://builds.dotnet.microsoft.com/10.0/releases.json")]
    [InlineData("file:///etc/passwd")]
    [InlineData("//builds.dotnet.microsoft.com/10.0/releases.json")]
    [InlineData("/dotnet/release-metadata/10.0/releases.json")]
    [InlineData("10.0/releases.json")]
    [InlineData("not a uri")]
    [InlineData("")]
    public void A_url_that_is_not_https_on_the_one_host_and_port_without_user_info_is_refused(string address)
        => Assert.Null(MirrorSources.Channel("10.0", address));

    [Fact]
    public void An_index_object_lists_its_channels_in_the_order_of_the_index()
    {
        IReadOnlyList<(string Channel, string Url)>? channels = Listed(
            """
            {"releases-index":[
              {"channel-version":"10.0","releases.json":"https://a.example/10.0"},
              {"channel-version":"9.0","releases.json":"https://a.example/9.0"},
              {"channel-version":"8.0","releases.json":"https://a.example/8.0"}
            ]}
            """);

        Assert.Equal(
            [("10.0", "https://a.example/10.0"), ("9.0", "https://a.example/9.0"), ("8.0", "https://a.example/8.0")],
            channels);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"releases-index\":[]}")]
    [InlineData("{\"releases-index\":{}}")]
    [InlineData("{\"releases-index\":\"x\"}")]
    [InlineData("{\"releases-index\":null}")]
    [InlineData("{\"other\":[{\"channel-version\":\"10.0\",\"releases.json\":\"https://a.example/10.0\"}]}")]
    public void An_index_object_without_a_non_empty_releases_index_array_is_not_an_index(string json)
        => Assert.Null(Listed(json));

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"channel-version\":\"10.0\",\"releases.json\":\"https://a.example/10.0\"}]")]
    [InlineData("\"releases-index\"")]
    [InlineData("null")]
    [InlineData("42")]
    public void An_index_that_is_not_an_object_lists_no_channels(string json)
    {
        IReadOnlyList<(string Channel, string Url)>? channels = Listed(json);

        Assert.True(channels is null || channels.Count is 0);
    }

    [Theory]
    [InlineData("{\"releases-index\":[{}]}")]
    [InlineData("{\"releases-index\":[{\"channel-version\":\"10.0\"}]}")]
    [InlineData("{\"releases-index\":[{\"channel-version\":10,\"releases.json\":5}]}")]
    [InlineData("{\"releases-index\":[{\"channel-version\":null,\"releases.json\":null}]}")]
    [InlineData("{\"releases-index\":[\"10.0\"]}")]
    [InlineData("{\"releases-index\":[null]}")]
    [InlineData("{\"releases-index\":[[]]}")]
    public void An_entry_with_a_missing_or_wrong_member_is_listed_with_empty_strings_for_the_rules_to_refuse(string json)
    {
        IReadOnlyList<(string Channel, string Url)>? channels = Listed(json);

        Assert.NotNull(channels);
        _ = Assert.Single(channels);
        Assert.Null(MirrorSources.Channel(channels[0].Channel, channels[0].Url));
        if (json.Contains("\"channel-version\":\"10.0\"", StringComparison.Ordinal))
        {
            Assert.Equal(("10.0", string.Empty), channels[0]);
        }
        else
        {
            Assert.Equal((string.Empty, string.Empty), channels[0]);
        }
    }

    [Fact]
    public void A_missing_or_wrong_member_in_one_entry_does_not_hide_the_others()
    {
        IReadOnlyList<(string Channel, string Url)>? channels = Listed(
            """
            {"releases-index":[
              {"channel-version":"10.0","releases.json":"https://a.example/10.0"},
              {"channel-version":7},
              {"channel-version":"9.0","releases.json":"https://a.example/9.0"}
            ]}
            """);

        Assert.Equal(
            [("10.0", "https://a.example/10.0"), (string.Empty, string.Empty), ("9.0", "https://a.example/9.0")],
            channels);
    }
}
