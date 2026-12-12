using Sy11a.Opsec.Rules;
using static Sy11a.Opsec.SmallTests.ShapeRows;
using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// SYO0003 on one scanned file (case 0013 R-022 to R-024): every reserved IPv4 block at both edges against its first public
/// neighbour, leading zeros, version prefixes, longer dotted and alphanumeric runs, the IPv6 public scope, and emails on every
/// reserved domain form against an ordinary one; the path at 1:1, binary blobs skipped, and the message of kind and id only.
/// </summary>
public sealed class EngagementDataRuleTests
{

    [Theory]
    // 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12: the first and last address, and the public neighbour on each side.
    [InlineData("0.0.0.0", "0.255.255.255", "", "1.0.0.0")]
    [InlineData("10.0.0.0", "10.255.255.255", "9.255.255.255", "11.0.0.0")]
    [InlineData("100.64.0.0", "100.127.255.255", "100.63.255.255", "100.128.0.0")]
    [InlineData("127.0.0.0", "127.255.255.255", "126.255.255.255", "128.0.0.0")]
    [InlineData("169.254.0.0", "169.254.255.255", "169.253.255.255", "169.255.0.0")]
    [InlineData("172.16.0.0", "172.31.255.255", "172.15.255.255", "172.32.0.0")]
    // 192.0.0/24, 192.0.2/24, 192.88.99/24, 192.168/16, 198.18/15, 198.51.100/24, 203.0.113/24.
    [InlineData("192.0.0.0", "192.0.0.255", "191.255.255.255", "192.0.1.0")]
    [InlineData("192.0.2.0", "192.0.2.255", "192.0.1.255", "192.0.3.0")]
    [InlineData("192.88.99.0", "192.88.99.255", "192.88.98.255", "192.88.100.0")]
    [InlineData("192.168.0.0", "192.168.255.255", "192.167.255.255", "192.169.0.0")]
    [InlineData("198.18.0.0", "198.19.255.255", "198.17.255.255", "198.20.0.0")]
    [InlineData("198.51.100.0", "198.51.100.255", "198.51.99.255", "198.51.101.0")]
    [InlineData("203.0.113.0", "203.0.113.255", "203.0.112.255", "203.0.114.0")]
    // 224/4 and 240/4 run to the top of the space: no public neighbour above.
    [InlineData("224.0.0.0", "239.255.255.255", "223.255.255.255", "")]
    [InlineData("240.0.0.0", "255.255.255.255", "", "")]
    public void A_reserved_block_is_no_finding_at_either_edge_and_its_public_neighbours_are(string first, string last, string below, string above)
    {
        Assert.Equal(string.Empty, OnALine(Engagement, first));
        Assert.Equal(string.Empty, OnALine(Engagement, last));
        Assert.All(new[] { below, above }.Where(static neighbour => neighbour.Length > 0), neighbour => Assert.Equal("1:3:ipv4-public", OnALine(Engagement, neighbour)));
    }

    [Theory]
    // Leading zeros and octets out of range are not an honest address.
    [InlineData("11.022.33.44", "")]
    [InlineData("011.22.33.44", "")]
    [InlineData("11.22.33.00", "")]
    [InlineData("11.22.33.256", "")]
    [InlineData("11.22.33.0", "1:3:ipv4-public")]
    // A longer dotted or alphanumeric run is no address of its own.
    [InlineData("11.22.33.44.55", "")]
    [InlineData("1.11.22.33.44", "")]
    [InlineData("x11.22.33.44", "")]
    [InlineData("11.22.33.44x", "")]
    [InlineData("11.22.33.44.dll", "")]
    // A sentence's trailing dot, a port, brackets and a URL are punctuation, not a run.
    [InlineData("11.22.33.44.", "1:3:ipv4-public")]
    [InlineData("11.22.33.44:8080", "1:3:ipv4-public")]
    [InlineData("(11.22.33.44)", "1:4:ipv4-public")]
    [InlineData("http://11.22.33.44/x", "1:10:ipv4-public")]
    // A version prefix - v, V or version in any case, then an optional '=', ':', '"' or space - is a version string.
    [InlineData("v11.22.33.44", "")]
    [InlineData("V11.22.33.44", "")]
    [InlineData("v=11.22.33.44", "")]
    [InlineData("Version=11.22.33.44", "")]
    [InlineData("version 11.22.33.44", "")]
    [InlineData("VERSION:11.22.33.44", "")]
    [InlineData("version\"11.22.33.44", "")]
    [InlineData("System.Runtime, Version=4.0.0.0, Culture=neutral", "")]
    // An identifier ending in version, any case, then at most three of '=', ':', '"', '\'' and space (amended 2026-11-17).
    [InlineData("subversion 11.22.33.44", "")]
    [InlineData("newVersion: 11.22.33.44", "")]
    [InlineData("oldVersion=11.22.33.44", "")]
    [InlineData("assemblyVersion=\"11.22.33.44\"", "")]
    [InlineData("assemblyVersion='11.22.33.44'", "")]
    [InlineData("assemblyVersion = 11.22.33.44", "")]
    [InlineData("NEWVERSION:\"'11.22.33.44", "")]
    [InlineData("assembly_version 11.22.33.44", "")]
    [InlineData("version   11.22.33.44", "")]
    // Four separators or more, another character between, or an identifier that does not end in version: an address.
    [InlineData("version    11.22.33.44", "1:14:ipv4-public")]
    [InlineData("assemblyVersion = '11.22.33.44'", "1:22:ipv4-public")]
    [InlineData("version -> 11.22.33.44", "1:14:ipv4-public")]
    [InlineData("version, 11.22.33.44", "1:12:ipv4-public")]
    [InlineData("version\t11.22.33.44", "1:11:ipv4-public")]
    [InlineData("versioned 11.22.33.44", "1:13:ipv4-public")]
    [InlineData("versions 11.22.33.44", "1:12:ipv4-public")]
    // A v that ends a longer word is no version word.
    [InlineData("srv 11.22.33.44", "1:7:ipv4-public")]
    [InlineData("srv=11.22.33.44", "1:7:ipv4-public")]
    public void An_IPv4_candidate_is_a_finding_only_when_honest_on_its_own_and_not_a_version(string value, string expected)
        => Assert.Equal(expected, OnALine(Engagement, value));

    [Theory]
    [InlineData("2345:6789::abcd", true)]
    [InlineData("2000::", true)]
    [InlineData("3fff:ffff::1", true)]
    [InlineData("2001:db7:ffff::1", true)]
    [InlineData("2001:db9::1", true)]
    [InlineData("[2345:6789::abcd]:443", true)]
    // The documentation prefix, below and above 2000::/3, link-local, multicast, loopback and unspecified.
    [InlineData("2001:db8::1", false)]
    [InlineData("2001:db8:ffff:ffff::1", false)]
    [InlineData("1fff:ffff::1", false)]
    [InlineData("4000::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff00::1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    // Colon runs that are no address: a time, a MAC address, a C++ scope, a token glued to letters.
    [InlineData("12:30:45", false)]
    [InlineData("aa:bb:cc:dd:ee:ff", false)]
    [InlineData("std::vector", false)]
    [InlineData("x2345:6789::abcd", false)]
    [InlineData("2345:6789::abcdx", false)]
    public void An_IPv6_candidate_is_a_finding_only_inside_2000_3_and_outside_the_documentation_prefix(string value, bool isPublic)
        => Assert.Equal(isPublic, OnALine(Engagement, value).EndsWith(":ipv6-public", StringComparison.Ordinal));

    [Theory]
    // FAILING UNTIL FIXED (known, from the security review): the candidate pattern swallows the colons around the address,
    // TouchingRun or IPAddress.TryParse then rejects the whole run, and the walk resumes after it - the public address is lost.
    [InlineData("a:b:", "")]
    [InlineData(":", "")]
    [InlineData("x::", "")]
    [InlineData("", ":")]
    public void A_public_IPv6_address_glued_to_extra_colons_is_still_found(string before, string after)
        => Assert.Contains(":ipv6-public", OnALine(Engagement, before + PublicIpv6 + after), StringComparison.Ordinal);

    [Theory]
    // M5 of the review of #1300/#1305 (R-022: a rejected candidate does not hide an address inside it): a key that ends in a
    // hex letter, glued to the address by its colon, starts the leftmost candidate inside the word; the word touches it on the
    // left, and the address after the colon is still a finding at its own first character. Every address is invented.
    [InlineData("src:", "2345:6789:4001:82a::200e")]
    [InlineData("id:", "2345::1")]
    [InlineData("code:", "2345::1")]
    [InlineData("node:", "2345::1")]
    [InlineData("mode:", "2345::1")]
    [InlineData("source:", "2345:6789::abcd")]
    [InlineData("interface:", "2345:6789::abcd")]
    // A key that ends in a letter that is no hex digit: the candidate starts at the address already.
    [InlineData("host:", "2345::1")]
    public void A_public_IPv6_address_glued_to_a_key_by_its_colon_is_a_finding_at_its_first_character(string key, string address)
        => Assert.Equal("1:" + (3 + key.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":ipv6-public", OnALine(Engagement, key + address));

    [Theory]
    // The sub-span after the key keeps the right-hand touch check: an address glued to a word on its right is no finding.
    [InlineData("src:", "2345:6789::abcdx")]
    [InlineData("id:", "2345::1z")]
    public void A_public_IPv6_address_after_a_key_that_runs_into_a_word_on_its_right_is_no_finding(string key, string address)
        => Assert.Equal(string.Empty, OnALine(Engagement, key + address));

    [Theory]
    [InlineData("example.com")]
    [InlineData("EXAMPLE.ORG")]
    [InlineData("example.net")]
    // Every subdomain of the three documentation domains (amended 2026-11-17).
    [InlineData("mail.example.com")]
    [InlineData("x.y.example.org")]
    [InlineData("Deep.Mail.EXAMPLE.NET")]
    [InlineData("mail.example")]
    [InlineData("host.test")]
    [InlineData("host.invalid")]
    [InlineData("host.localhost")]
    [InlineData("users.noreply.github.com")]
    [InlineData("Users.NoReply.GitHub.com")]
    public void An_email_on_a_reserved_domain_is_no_finding(string domain)
    {
        Assert.Equal(string.Empty, OnALine(Engagement, "someone@" + domain));
        Assert.Equal(string.Empty, OnALine(Engagement, "12345+someone@" + domain + "."));
    }

    [Theory]
    [InlineData("someone@zzqcorp.io", "1:3:email-address")]
    [InlineData("first.last+tag@mail.zzqcorp.co", "1:3:email-address")]
    [InlineData("<someone@zzqcorp.io>", "1:4:email-address")]
    // A sentence's trailing dot is trimmed before the domain is read.
    [InlineData("write to someone@zzqcorp.io.", "1:12:email-address")]
    // The noreply suffix is the users. one: the bare noreply domain is an ordinary domain.
    [InlineData("someone@noreply.github.com", "1:3:email-address")]
    // A documentation domain is reserved with its subdomains only: one it is a label run inside of is an ordinary domain.
    [InlineData("someone@example.com.zzqcorp.io", "1:3:email-address")]
    [InlineData("someone@notexample.com", "1:3:email-address")]
    [InlineData("someone@mail-example.org", "1:3:email-address")]
    // Exactly two labels, <digits>x and an image extension (any case), is an asset scale name, not a mailbox (amended 2026-11-17).
    [InlineData("logo@2x.png", "")]
    [InlineData("icon@3x.webp", "")]
    [InlineData("img@10x.jpg", "")]
    [InlineData("logo@2X.PNG", "")]
    [InlineData("icon@4x.svg", "")]
    [InlineData("a@2x.tiff", "")]
    // A third label, or a last label that is no image extension, is a domain's.
    [InlineData("logo@2x.zzqcorp.io", "1:3:email-address")]
    [InlineData("a@2x.agency", "1:3:email-address")]
    [InlineData("a@2x.zzqcorp.io", "1:3:email-address")]
    [InlineData("a@3x.zzqcorp.com", "1:3:email-address")]
    [InlineData("a@2x.pngx", "1:3:email-address")]
    [InlineData("a@2x.png.zzqcorp.io", "1:3:email-address")]
    // Any other first label is a domain's: x before the digits, letters after the x, no digit, no x.
    [InlineData("someone@x2.zzqcorp.io", "1:3:email-address")]
    [InlineData("someone@2xy.zzqcorp.io", "1:3:email-address")]
    [InlineData("someone@x.zzqcorp.io", "1:3:email-address")]
    [InlineData("someone@22.zzqcorp.io", "1:3:email-address")]
    [InlineData("someone@zzq2x.io", "1:3:email-address")]
    [InlineData("logo@mail.2x.io", "1:3:email-address")]
    // No top-level domain of two letters or more, an empty or hyphen-edged label, no local part: no email.
    [InlineData("someone@zzqcorp", "")]
    [InlineData("someone@zzqcorp.c", "")]
    [InlineData("someone@zzqcorp.i0", "")]
    [InlineData("someone@zzqcorp..io", "")]
    [InlineData("someone@-zzqcorp.io", "")]
    [InlineData("someone@zzqcorp-.io", "")]
    [InlineData("@zzqcorp.io", "")]
    [InlineData("someone@localhost", "")]
    public void An_email_is_a_finding_only_on_an_ordinary_domain(string value, string expected)
        => Assert.Equal(expected, OnALine(Engagement, value));

    [Fact]
    public void The_path_itself_is_scanned_and_a_public_value_there_is_at_1_1()
    {
        Assert.Equal("1:1:email-address", Spelled(Engagement, Text("clean\n", "people/" + PublicEmail + ".md")));
        Assert.Equal("1:1:ipv4-public", Spelled(Engagement, Text("clean\n", "hosts/" + PublicIpv4 + "/notes.md")));
        // The path hit and a content hit at 1:1 are one finding; content elsewhere is its own.
        Assert.Equal("1:1:ipv4-public 2:1:ipv4-public", Spelled(Engagement, Text(PublicIpv4 + "\n" + PublicIpv4 + "\n", PublicIpv4 + "/a.txt")));
    }

    [Theory]
    // FAILING UNTIL FIXED: EngagementDataRule.Check emits every raw candidate of the path as a finding - the path never goes
    // through IsFinding - so a version directory or a documentation address in a path is a finding.
    [InlineData("lib/v1.2.3.4/notes.md")]
    [InlineData("net/192.0.2.10/notes.md")]
    [InlineData("docs/mail-someone@example.com")]
    public void A_path_is_classified_like_a_line_of_content(string path)
        => Assert.Equal(string.Empty, Spelled(Engagement, Text("clean\n", path)));

    [Fact]
    public void A_binary_blob_is_never_scanned_for_engagement_data()
        => Assert.Equal(string.Empty, Spelled(Engagement, Binary(PublicIpv4 + " " + PublicEmail + " " + PublicIpv6)));

    [Fact]
    public void Several_kinds_on_several_lines_are_one_finding_each_in_shape_order()
    {
        string text = "first " + PublicIpv4 + " and " + PublicEmail + "\r\nthen " + PublicIpv6 + "\r\n";

        Assert.Equal("1:23:email-address 1:7:ipv4-public 2:6:ipv6-public", Spelled(Engagement, Text(text)));
    }

    [Fact]
    public void A_shape_of_the_file_with_no_classifier_is_refused()
    {
        OpsecShape secret = OpsecRules.Embedded.Of(OpsecRules.SecretRuleId)[0];

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => new EngagementDataRule([secret]));

        Assert.Equal("opsec-rules.json: the shape '" + secret.Id + "' names no engagement classifier of SYO0003.", refused.Message);
    }
}
