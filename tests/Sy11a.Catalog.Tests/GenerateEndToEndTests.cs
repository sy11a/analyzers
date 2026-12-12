using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sy11a.Catalog.Tests;

[Trait("Category", "EndToEnd")]
public sealed partial class GenerateEndToEndTests(GenerateFixture fixture) : IClassFixture<GenerateFixture>
{
    private static readonly string[] _nuGetPackages =
    [
        "Meziantou.Analyzer",
        "Microsoft.VisualStudio.Threading.Analyzers",
        "Roslynator.Analyzers",
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
    ];

    private static readonly string[] _sdkPackages = ["SDK NetAnalyzers", "SDK CodeStyle"];

    [GeneratedRegex(@"^\s*dotnet_diagnostic\.(?<id>[^.]+)\.severity\s*=\s*(?<value>\S+)\s*$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SeverityLine { get; }

    private JsonElement Root
    {
        get
        {
            Assert.True(fixture.ExitCode is 0, string.Create(CultureInfo.InvariantCulture, $"exit {fixture.ExitCode}{Environment.NewLine}{fixture.Stdout}{Environment.NewLine}{fixture.Stderr}"));
            return fixture.Catalog.RootElement;
        }
    }

    private IEnumerable<JsonElement> Rules => Root.GetProperty("rules").EnumerateArray();

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    [Fact]
    public void Exits_zero_and_summary_names_output_path_and_every_source()
    {
        Assert.True(fixture.ExitCode is 0, string.Create(CultureInfo.InvariantCulture, $"exit {fixture.ExitCode}{Environment.NewLine}{fixture.Stderr}"));
        string summary = Assert.Single(fixture.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(fixture.FirstOutputPath, summary, StringComparison.Ordinal);
        foreach (string? package in _nuGetPackages.Concat(_sdkPackages))
        {
            Assert.Contains(package, summary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Schema_version_is_1() => Assert.Equal(1, Root.GetProperty("schemaVersion").GetInt32());

    [Fact]
    public void Sources_have_pinned_package_versions_and_sdk_version()
    {
        Dictionary<string, string> sources = Root.GetProperty("sources").EnumerateArray()
            .ToDictionary(s => Text(s, "package"), s => Text(s, "version"), StringComparer.Ordinal);

        XDocument props = XDocument.Load(Path.Combine(fixture.RepositoryRoot, "Directory.Packages.props"));
        foreach (string package in _nuGetPackages)
        {
            string pinned = props.Descendants("PackageVersion")
                .Single(e => (string?)e.Attribute("Include") == package)
                .Attribute("Version")!.Value.Trim('[', ']');
            Assert.Equal(pinned, sources[package]);
        }
        foreach (string package in _sdkPackages)
        {
            Assert.Equal(fixture.SdkVersion, sources[package]);
        }
        string packageVersion = XDocument.Load(Path.Combine(fixture.RepositoryRoot, "src", "Sy11a.Analyzers", "Sy11a.Analyzers.csproj"))
            .Descendants("Version").First().Value.Trim();
        Assert.Equal(packageVersion, sources["Sy11a.Analyzers"]);
        Assert.Equal(_nuGetPackages.Length + _sdkPackages.Length + 1, sources.Count);
    }

    [Theory]
    [InlineData("SYT0001")]
    [InlineData("SYT0002")]
    public void Test_gate_rule_is_present_with_the_sy11a_analyzers_package(string id) =>
        Assert.Contains(Rules, r => string.Equals(Text(r, "id"), id, StringComparison.Ordinal) && string.Equals(Text(r, "package"), "Sy11a.Analyzers", StringComparison.Ordinal));

    [Fact]
    public void Sources_are_sorted_by_package()
    {
        List<string> order = [.. Root.GetProperty("sources").EnumerateArray().Select(s => Text(s, "package"))];
        Assert.Equal(order.Order(StringComparer.Ordinal), order, StringComparer.Ordinal);
    }

    [Fact]
    public void Rules_are_sorted_by_id_then_package_and_unique()
    {
        List<(string Id, string Package)> keys = [.. Rules.Select(r => (Id: Text(r, "id"), Package: Text(r, "package")))];

        Assert.NotEmpty(keys);
        Assert.Equal(
            keys.OrderBy(k => k.Id, StringComparer.Ordinal).ThenBy(k => k.Package, StringComparer.Ordinal),
            keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void Contains_no_compiler_diagnostics()
    {
        Assert.DoesNotContain(Rules, r => Text(r, "id").StartsWith("CS", StringComparison.Ordinal));
        Assert.DoesNotContain(Rules, r => Text(r, "id").StartsWith("BC", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CA1001", "SDK NetAnalyzers")]
    [InlineData("IDE0005", "SDK CodeStyle")]
    [InlineData("MA0004", "Meziantou.Analyzer")]
    [InlineData("RCS1013", "Roslynator.Analyzers")]
    [InlineData("VSTHRD200", "Microsoft.VisualStudio.Threading.Analyzers")]
    [InlineData("RS0030", "Microsoft.CodeAnalysis.BannedApiAnalyzers")]
    public void Known_rule_is_present_with_its_package(string id, string package) => Assert.Contains(Rules, r => Text(r, "id") == id && Text(r, "package") == package);

    [Theory]
    [InlineData("Meziantou.Analyzer")]
    [InlineData("Roslynator.Analyzers")]
    [InlineData("SDK CodeStyle")]
    [InlineData("Microsoft.VisualStudio.Threading.Analyzers")]
    [InlineData("SDK NetAnalyzers")]
    public void Package_has_rules_with_code_fix(string package) => Assert.Contains(Rules, r => Text(r, "package") == package && r.GetProperty("hasCodeFix").GetBoolean());

    [Fact]
    public void Fix_all_only_where_code_fix()
    {
        Assert.DoesNotContain(Rules, r => r.GetProperty("fixAll").GetBoolean() && !r.GetProperty("hasCodeFix").GetBoolean());
        Assert.Contains(Rules, r => r.GetProperty("fixAll").GetBoolean());
    }

    [Fact]
    public void Decisions_match_the_globalconfig()
    {
        string[] lines = File.ReadAllLines(Path.Combine(fixture.RepositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig"));
        Dictionary<string, (string Severity, string? Reason)> expected = [with(StringComparer.Ordinal)];
        for (int i = 0; i < lines.Length; i++)
        {
            Match match = SeverityLine.Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }
            string? reason = i > 0 && lines[i - 1].TrimStart().StartsWith('#', StringComparison.Ordinal)
                ? lines[i - 1].Trim().TrimStart('#').Trim()
                : null;
            expected[match.Groups["id"].Value] = (match.Groups["value"].Value, reason);
        }

        foreach (JsonElement rule in Rules)
        {
            JsonElement decision = rule.GetProperty("decision");
            (string? severity, string? reason) = expected.GetValueOrDefault(Text(rule, "id"), ("error", null));
            Assert.Equal(severity, Text(decision, "severity"));
            Assert.Equal(reason, decision.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public void File_is_utf8_without_bom_with_lf_and_one_trailing_newline()
    {
        byte[] bytes = fixture.FirstBytes;

        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "BOM present");
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.NotEqual((byte)'\n', bytes[^2]);
        _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
    }

    [Fact]
    public void Two_runs_produce_identical_bytes()
    {
        Assert.NotEmpty(Root.GetProperty("rules").EnumerateArray());
        Assert.Equal(fixture.FirstBytes, fixture.SecondBytes);
    }

    [Fact]
    public void A_symlink_on_the_output_path_refuses_the_write_with_exit_2_and_nothing_through_the_link()
    {
        Assert.Equal(2, fixture.RefusalExitCode);
        // The packages the probe cannot name warn on stderr of every run, so the
        // refusal is the one "Sy11a.Catalog:" line of the run, not its first line.
        string refusal = Assert.Single(
            fixture.RefusalStderr.Split('\n', StringSplitOptions.RemoveEmptyEntries),
            l => l.StartsWith("Sy11a.Catalog: ", StringComparison.Ordinal));
        Assert.Contains("is a symbolic link", refusal, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.RefusalOutsidePath));
    }
}
