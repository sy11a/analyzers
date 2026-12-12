using System.Text;
using Sy11a.Opsec.Rules;
using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The shape rules through the tool (case 0013 R-021 to R-024, R-031, R-032): one finding per family and kind at its place
/// with the kind-and-id message and its REFUSE line, binary blobs skipped for shapes and counted, a symbolic link's target text
/// scanned, and allowPaths with real effect - an entry exempts the rules it names and nothing else, SYO0001 never, and the
/// header lists what each entry exempted with the paths masked. Every value is synthetic.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckShapesCliTests
{
    private const string SettingsFile = "sy11a-analyzers.json";

    // A SYO0002 finding at the start of a line, its message spelled from the shipped shape's kind.
    private static (string RuleId, string Uri, int Line, int Column, string Message) Secret(string uri, int line, string id)
        => ("SYO0002", uri, line, 1, OpsecRules.Embedded.Shapes.Single(shape => string.Equals(shape.Id, id, StringComparison.Ordinal)).Kind + " shape (" + id + ")");

    [Fact]
    public async Task Every_family_and_kind_is_one_finding_with_its_kind_and_id_and_one_REFUSE_lineAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.CommitAsync(
            ("config/keys.env", string.Join('\n', OnePerSecretShape.Select(static shape => shape.Value)) + "\n"),
            ("docs/contacts.md", "mail " + PublicEmail + "\nhost " + PublicIpv4 + "\nnet " + PublicIpv6 + "\n"));

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        // One SYO0002 finding per line of the key file, in the shape order the file was written in, then the three kinds.
        Assert.Equal(
            [
                .. OnePerSecretShape.Select(static (shape, index) => Secret("config/keys.env", index + 1, shape.Id)),
                ("SYO0003", "docs/contacts.md", 1, 6, "email address shape (email-address)"),
                ("SYO0003", "docs/contacts.md", 2, 6, "public IPv4 address shape (ipv4-public)"),
                ("SYO0003", "docs/contacts.md", 3, 5, "public IPv6 address shape (ipv6-public)"),
            ],
            result.Sarif.Results);
        Assert.Equal(
            result.Sarif.Results.Select(static hit => "REFUSE " + hit.RuleId + " block " + hit.Message),
            result.Run.RefuseLines,
            StringComparer.Ordinal);
        result.AssertHeader("scanned: 3 files", "binary (shapes not scanned): 0");
    }

    [Fact]
    public async Task A_binary_blob_is_counted_and_its_shapes_are_not_scannedAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.WriteBytes("assets/keys.bin", [0x00, .. Encoding.UTF8.GetBytes(Token("ghp_", 'Q', 36) + " " + PublicEmail), 0x00]);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("scanned: 2 files", "binary (shapes not scanned): 1");
    }

    [Fact]
    public async Task A_blob_with_no_nul_that_is_not_utf8_is_scanned_for_shapes_at_its_columnsAsync()
    {
        // M2 of the review of #1300/#1305: a Windows-1252 .ini with one e-acute byte (0xE9) fails the strict UTF-8 decode but
        // holds no NUL, so it is text for the shape rules (R-012, R-023): the key is a finding at its column, the header counts
        // no binary blob.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.WriteBytes("config/legacy.ini", [.. "caf"u8, 0xE9, (byte)' ', .. Encoding.ASCII.GetBytes(Token("AKIA", 'Q', 16)), (byte)'\n']);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal(("SYO0002", "config/legacy.ini", 1, 6, "AWS access key id shape (aws-access-key)"), Assert.Single(result.Sarif.Results));
        result.AssertHeader("scanned: 2 files", "binary (shapes not scanned): 0");
    }

    [Fact]
    public async Task A_blob_with_a_nul_stays_binary_for_shapes_even_when_it_is_not_utf8Async()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.WriteBytes("assets/legacy.bin", [.. "caf"u8, 0xE9, 0x00, (byte)' ', .. Encoding.ASCII.GetBytes(Token("AKIA", 'Q', 16))]);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("scanned: 2 files", "binary (shapes not scanned): 1");
    }

    [Theory]
    [InlineData("current", "SYO0003", "public IPv4 address shape (ipv4-public)")]
    [InlineData("token", "SYO0002", "GitHub token shape (github-classic)")]
    public async Task A_symbolic_link_target_is_scanned_as_text_for_shapesAsync(string link, string ruleId, string message)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string target = ruleId is "SYO0003" ? "hosts/" + PublicIpv4 + "/conf" : "keys/" + Token("ghp_", 'Q', 36);
        _ = File.CreateSymbolicLink(fixture.FullPath(link), target);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal((ruleId, link, 1, ruleId is "SYO0003" ? 7 : 6, message), Assert.Single(result.Sarif.Results));
        result.AssertHeader("symlinks: 1 (targets scanned)");
    }

    [Theory]
    [InlineData("--full")]
    [InlineData("--staged")]
    public async Task An_entry_exempts_the_rules_it_names_and_never_SYO0001Async(string mode)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(
            SettingsFile,
            """
            {"schemaVersion":1,"opsec":{"allowPaths":[
              {"path":"fixtures/**","rules":["SYO0002"],"reason":"synthetic keys"},
              {"path":"zzqvendor/**","rules":["SYO0002","SYO0003"],"reason":"vendor fixtures"},
              {"path":"docs/**","rules":["SYO0003"],"reason":"documentation"}
            ]}}
            """);
        // One file with all three: the key is exempt, the email and the fragment are not.
        await fixture.StageAsync("fixtures/keys.txt", Token("ghp_", 'Q', 36) + "\n" + PublicEmail + "\nzzqvendor\n");
        // A file under an entry for both shape rules: only the path's fragment remains.
        await fixture.StageAsync("zzqvendor/k.txt", Token("AKIA", 'Q', 16) + " " + PublicIpv4 + "\n");

        OpsecResult result = await fixture.CheckAsync(1, "check", mode);

        Assert.Equal(
            [
                ("SYO0001", "***/k.txt", 1, 1, "protected identifier (list entry 1)"),
                ("SYO0001", "fixtures/keys.txt", 3, 1, "protected identifier (list entry 1)"),
                ("SYO0003", "fixtures/keys.txt", 2, 1, "email address shape (email-address)"),
            ],
            result.Sarif.Results.Where(static hit => hit.Uri is not SettingsFile));
        result.AssertHeader(
            "- `fixtures/**` (SYO0002): synthetic keys",
            "    exempts `fixtures/keys.txt`",
            "- `***/**` (SYO0002, SYO0003): vendor fixtures",
            "- `docs/**` (SYO0003): documentation",
            "    exempts nothing");
        // The entry of both shape rules exempted the file from each (how often it lists it: PathExemptionsTests).
        Assert.Contains("vendor fixtures" + Environment.NewLine + "    exempts `***/k.txt`", result.Run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqvendor", result.Run.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_exempted_file_of_shapes_alone_passesAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(
            SettingsFile,
            """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"fixtures/**","rules":["SYO0002"],"reason":"synthetic shapes"}]}}""");
        await fixture.StageAsync("fixtures/shapes.txt", string.Join('\n', OnePerSecretShape.Select(static shape => shape.Value)));

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("- `fixtures/**` (SYO0002): synthetic shapes", "    exempts `fixtures/shapes.txt`");
    }
}
