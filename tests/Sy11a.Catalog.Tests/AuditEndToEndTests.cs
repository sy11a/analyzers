using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sy11a.Catalog.Tests;

[Trait("Category", "EndToEnd")]
public sealed class AuditEndToEndTests(AuditFixture fixture) : IClassFixture<AuditFixture>
{
    private JsonElement Root
    {
        get
        {
            Assert.True(fixture.ExitCode is 0, string.Create(CultureInfo.InvariantCulture, $"exit {fixture.ExitCode}{Environment.NewLine}{fixture.Stdout}{Environment.NewLine}{fixture.Stderr}"));
            return fixture.Audit.RootElement;
        }
    }

    private IEnumerable<JsonElement> Rules => Root.GetProperty("rules").EnumerateArray();

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private JsonElement Rule(string id) => Rules.Single(r => Text(r, "id") == id);

    private JsonElement Repository(string name) =>
        Root.GetProperty("repositories").EnumerateArray().Single(r => Text(r, "name") == name);

    private static int Count(JsonElement counts, string repository) =>
        counts.TryGetProperty(repository, out JsonElement value) ? value.GetInt32() : 0;

    private static int SourceLineNumber(string marker)
    {
        string[] lines = File.ReadAllLines(AuditFixture.BasicSourcePath);
        return Array.FindIndex(lines, l => l.Contains(marker, StringComparison.Ordinal)) + 1;
    }

    [Fact]
    public void Exits_zero_and_prints_a_line_per_repository_and_a_summary()
    {
        Assert.True(fixture.ExitCode is 0, string.Create(CultureInfo.InvariantCulture, $"exit {fixture.ExitCode}{Environment.NewLine}{fixture.Stderr}"));
        string[] lines = fixture.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains(lines, l => l.Contains("basic", StringComparison.Ordinal) && l.Contains("status=ok", StringComparison.Ordinal) && l.Contains("findings=", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("broken", StringComparison.Ordinal) && l.Contains("status=build-failed", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("missing", StringComparison.Ordinal) && l.Contains("status=path-missing", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("total-hits=", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_mode_is_all() => Assert.Equal("all", Text(Root, "mode"));

    [Fact]
    public void Header_has_schema_version_and_sdk_version()
    {
        Assert.Equal(1, Root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(
            JsonElement.Parse(File.ReadAllText(Path.Combine(fixture.RepositoryRoot, "catalog", "rules.json")))
                .GetProperty("sources").EnumerateArray()
                .First(s => Text(s, "package") is "SDK NetAnalyzers").GetProperty("version").GetString(),
            Text(Root, "sdkVersion"));
    }

    [Fact]
    public void Repositories_are_sorted_by_name_with_shas()
    {
        List<JsonElement> repositories = [.. Root.GetProperty("repositories").EnumerateArray()];

        Assert.Equal(["basic", "broken", "missing"], repositories.Select(r => Text(r, "name")), StringComparer.Ordinal);
        Assert.Equal(fixture.BasicSha, Text(Repository("basic"), "sha"));
        Assert.Equal(fixture.BrokenSha, Text(Repository("broken"), "sha"));
    }

    [Fact]
    public void Repositories_record_the_corpus_ref_between_name_and_sha()
    {
        JsonElement basic = Repository("basic");

        Assert.Equal("HEAD", Text(basic, "ref"));
        Assert.Equal(["name", "ref", "sha"], basic.EnumerateObject().Take(3).Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(string.Empty, Text(Repository("missing"), "sha"));
        Assert.Contains(
            fixture.Stdout.Split('\n'),
            l => l.Contains("audit: basic: ref=HEAD sha=" + fixture.BasicSha[..12] + " status=ok", StringComparison.Ordinal));
    }

    [Fact]
    public void Basic_repository_is_ok_with_one_removed_severity_line()
    {
        JsonElement basic = Repository("basic");

        Assert.Equal("ok", Text(basic, "status"));
        Assert.True(basic.GetProperty("projects").GetInt32() >= 1);
        Assert.Equal(1, basic.GetProperty("removedSeverityLines").GetInt32());
        Assert.Empty(basic.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public void Broken_repository_reports_relative_errors_and_does_not_stop_the_audit()
    {
        JsonElement broken = Repository("broken");
        List<string> errors = [.. broken.GetProperty("errors").EnumerateArray().Select(e => e.GetString()!)];

        Assert.Equal("build-failed", Text(broken, "status"));
        Assert.NotEmpty(errors);
        Assert.InRange(errors.Count, 1, 10);
        Assert.Contains(errors, e => e.Contains("Broken.cs", StringComparison.Ordinal));
        string temp = Path.GetTempPath().Replace('\\', '/').TrimEnd('/');
        foreach (string? error in errors)
        {
            Assert.DoesNotContain("sy11a-catalog-audit-", error, StringComparison.Ordinal);
            Assert.DoesNotContain(temp, error, StringComparison.Ordinal);
        }
        Assert.Equal("ok", Text(Repository("basic"), "status"));
    }

    [Fact]
    public void Missing_path_is_reported_as_path_missing()
    {
        JsonElement missing = Repository("missing");

        Assert.Equal("path-missing", Text(missing, "status"));
        Assert.Equal(0, missing.GetProperty("projects").GetInt32());
    }

    [Fact]
    public void Every_catalog_rule_is_listed_sorted_by_id_then_package()
    {
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.RepositoryRoot, "catalog", "rules.json")));
        List<(string Id, string Package)> expected =
        [
            .. catalog.RootElement.GetProperty("rules").EnumerateArray()
            .Select(r => (Id: Text(r, "id"), Package: Text(r, "package")))
            .OrderBy(k => k.Id, StringComparer.Ordinal).ThenBy(k => k.Package, StringComparer.Ordinal),
        ];
        List<(string Id, string Package)> actual = [.. Rules.Select(r => (Id: Text(r, "id"), Package: Text(r, "package")))];

        Assert.Equal(expected, actual);
        Assert.Contains(Rules, r => r.GetProperty("hits").GetInt32() is 0);
    }

    [Fact]
    public void By_repository_and_suppressed_list_only_non_zero_counts_in_sorted_keys()
    {
        foreach (JsonElement rule in Rules)
        {
            int total = 0;
            foreach (string? name in new[] { "byRepository", "suppressed" })
            {
                List<JsonProperty> counts = [.. rule.GetProperty(name).EnumerateObject()];
                Assert.All(counts, c => Assert.True(c.Value.GetInt32() > 0, $"{Text(rule, "id")}.{name}.{c.Name}"));
                Assert.Equal(counts.Select(c => c.Name).Order(StringComparer.Ordinal), counts.Select(c => c.Name), StringComparer.Ordinal);
                if (name is "byRepository")
                {
                    total = counts.Sum(c => c.Value.GetInt32());
                }
            }
            Assert.Equal(total, rule.GetProperty("hits").GetInt32());
        }
    }

    [Fact]
    public void Sdk_rule_hits_once_despite_two_target_frameworks_and_editorconfig_none()
    {
        JsonElement rule = Rule("CA1822");

        Assert.Equal(1, rule.GetProperty("hits").GetInt32());
        Assert.Equal(1, Count(rule.GetProperty("byRepository"), "basic"));
        JsonElement sample = Assert.Single(rule.GetProperty("samples").EnumerateArray());
        Assert.Equal(SourceLineNumber("Describe"), sample.GetProperty("line").GetInt32());
        Assert.Equal("public int Describe() => 42;", Text(sample, "code").Trim());
        Assert.Equal("Widget.cs", Text(sample, "path"));
    }

    [Fact]
    public void Sample_code_is_trimmed()
    {
        JsonElement rule = Rule("CA1822");

        Assert.Equal(1, rule.GetProperty("hits").GetInt32());
        Assert.Equal(1, Count(rule.GetProperty("byRepository"), "basic"));
        JsonElement sample = Assert.Single(rule.GetProperty("samples").EnumerateArray());
        Assert.Equal(SourceLineNumber("Describe"), sample.GetProperty("line").GetInt32());
        Assert.Equal("public int Describe() => 42;", Text(sample, "code"));
        Assert.Equal("Widget.cs", Text(sample, "path"));
    }

    [Fact]
    public void Pragma_suppressed_finding_counts_as_suppressed_not_as_hit()
    {
        JsonElement rule = Rule("CA1822");

        Assert.Equal(1, Count(rule.GetProperty("suppressed"), "basic"));
        Assert.DoesNotContain(
            rule.GetProperty("samples").EnumerateArray(),
            s => s.GetProperty("line").GetInt32() == SourceLineNumber("Suppressed"));
    }

    [Fact]
    public void Rule_disabled_by_default_runs_through_the_audit_globalconfig() => Assert.True(Rule("MA0107").GetProperty("hits").GetInt32() >= 1);

    [Fact]
    public void Rule_hidden_by_default_runs_through_the_audit_globalconfig() => Assert.True(Rule("MA0101").GetProperty("hits").GetInt32() >= 1);

    [Fact]
    public void Await_without_configure_await_overlaps_across_packages()
    {
        List<JsonElement> overlaps = [.. Root.GetProperty("overlaps").EnumerateArray()];
        int line = SourceLineNumber("return await task");

        foreach (string? id in new[] { "CA2007", "MA0004", "VSTHRD111" })
        {
            JsonElement sample = Assert.Single(Rule(id).GetProperty("samples").EnumerateArray());
            Assert.Equal(line, sample.GetProperty("line").GetInt32());
        }

        JsonElement pair = Assert.Single(overlaps, o => Text(o, "a") is "CA2007" && Text(o, "b") is "MA0004");
        Assert.Equal("SDK NetAnalyzers", Text(pair, "aPackage"));
        Assert.Equal("Meziantou.Analyzer", Text(pair, "bPackage"));
        Assert.True(pair.GetProperty("shared").GetInt32() >= 1);
        Assert.Contains(overlaps, o => Text(o, "a") is "CA2007" && Text(o, "b") is "VSTHRD111");
        Assert.Contains(overlaps, o => Text(o, "a") is "MA0004" && Text(o, "b") is "VSTHRD111");
    }

    [Fact]
    public void Overlaps_pair_different_packages_in_order_and_meet_the_keep_threshold()
    {
        List<JsonElement> overlaps = [.. Root.GetProperty("overlaps").EnumerateArray()];

        Assert.NotEmpty(overlaps);
        foreach (JsonElement o in overlaps)
        {
            int shared = o.GetProperty("shared").GetInt32();
            int min = Math.Min(o.GetProperty("aLines").GetInt32(), o.GetProperty("bLines").GetInt32());
            Assert.NotEqual(Text(o, "aPackage"), Text(o, "bPackage"), StringComparer.Ordinal);
            Assert.True(string.CompareOrdinal(Text(o, "a"), Text(o, "b")) < 0);
            Assert.True(shared >= 3 || shared * 2 >= min);
            Assert.True(shared <= min);
        }
        List<(int Shared, string A, string B)> keys = overlaps.ConvertAll(o => (Shared: o.GetProperty("shared").GetInt32(), A: Text(o, "a"), B: Text(o, "b")));
        Assert.Equal(
            keys.OrderByDescending(k => k.Shared).ThenBy(k => k.A, StringComparer.Ordinal).ThenBy(k => k.B, StringComparer.Ordinal),
            keys);
    }

    [Fact]
    public void Samples_are_at_most_three_and_quote_the_source_line()
    {
        string[] lines = File.ReadAllLines(AuditFixture.BasicSourcePath);
        int checkedSamples = 0;
        foreach (JsonElement rule in Rules)
        {
            List<JsonElement> samples = [.. rule.GetProperty("samples").EnumerateArray()];
            Assert.InRange(samples.Count, 0, 3);
            Assert.Equal(samples.Count is 0, rule.GetProperty("hits").GetInt32() is 0);
            foreach (JsonElement sample in samples.Where(s => Text(s, "repository") is "basic" && Text(s, "path") is "Widget.cs"))
            {
                Assert.Equal(lines[sample.GetProperty("line").GetInt32() - 1].Trim(), Text(sample, "code"));
                checkedSamples++;
            }
        }
        Assert.True(checkedSamples >= 4, string.Create(CultureInfo.InvariantCulture, $"checked {checkedSamples} samples"));
    }

    [Fact]
    public void Corpus_repositories_are_left_untouched()
    {
        Assert.Equal(string.Empty, fixture.BasicStatusAfter);
        Assert.Equal(string.Empty, fixture.BrokenStatusAfter);
        Assert.Equal(fixture.BasicSha, fixture.BasicHeadAfter);
        Assert.Equal(fixture.BrokenSha, fixture.BrokenHeadAfter);
    }

    [Fact]
    public void Two_runs_produce_identical_bytes()
    {
        Assert.NotEmpty(Rules);
        Assert.Equal(fixture.FirstBytes, fixture.SecondBytes);
    }

    // An analyzer that throws (AD0001) is missing from the audit. On a warm compiler server it can
    // also borrow a dependency another build registered, so the runs then disagree (#356).
    [Fact]
    public void No_analyzer_fails_in_any_run()
    {
        Assert.NotEmpty(Rules);
        foreach ((string name, byte[] bytes) in new[] { ("first", fixture.FirstBytes), ("second", fixture.SecondBytes), ("only", fixture.OnlyBytes) })
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            List<string> failures = [.. document.RootElement.GetProperty("analyzerFailures").EnumerateArray().Select(f => Text(f, "repository") + ": " + Text(f, "message"))];
            Assert.True(failures.Count is 0, $"{name} run: {string.Join(Environment.NewLine, failures)}");
        }
    }

    [Fact]
    public void File_is_utf8_without_bom_with_lf_and_one_trailing_newline()
    {
        byte[] bytes = fixture.FirstBytes;

        Assert.NotEmpty(Rules);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "BOM present");
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.NotEqual((byte)'\n', bytes[^2]);
    }

    [Fact]
    public void Only_writes_a_full_file_with_just_the_named_repository()
    {
        Assert.NotEmpty(Rules);
        JsonElement only = fixture.Only.RootElement;

        JsonElement repository = Assert.Single(only.GetProperty("repositories").EnumerateArray());
        Assert.Equal("basic", Text(repository, "name"));
        Assert.Equal(Rules.Count(), only.GetProperty("rules").GetArrayLength());
    }

    [Fact]
    public void Temporary_copies_are_deleted()
    {
        Assert.NotEmpty(Rules);
        Assert.Empty(fixture.LeftoverTempDirectories);
    }

    [Fact]
    public void A_symlink_on_the_output_path_refuses_the_write_with_exit_2_and_nothing_through_the_link()
    {
        Assert.Equal(2, fixture.RefusalExitCode);
        Assert.StartsWith("Sy11a.Catalog: ", fixture.RefusalStderr, StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", fixture.RefusalStderr, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.RefusalOutsidePath));
    }
}
