using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Catalog.SmallTests;

public sealed partial class DuplicateRuleTests
{
    private const string DuplicatePrefix = "duplicate of ";

    private static readonly string _repositoryRoot = Sy11a.Lint.Tests.RepositoryRoot.Find();

    [GeneratedRegex(@"^(?<key>[a-z_]+(\.[A-Za-z0-9_-]+)*)\s*=", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyLine { get; }

    private static List<(string Id, string Package, string Severity, string? Reason)> ReadRules()
    {
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(_repositoryRoot, "catalog", "rules.json")));
        List<(string Id, string Package, string Severity, string? Reason)> rules =
        [
            .. catalog.RootElement.GetProperty("rules").EnumerateArray().Select(rule =>
            {
                JsonElement decision = rule.GetProperty("decision");
                return (
                    rule.GetProperty("id").GetString()!,
                    rule.GetProperty("package").GetString()!,
                    decision.GetProperty("severity").GetString()!,
                    decision.GetProperty("reason").GetString());
            }),
        ];
        return rules;
    }

    private static bool IsDuplicate(string? reason) => reason?.StartsWith(DuplicatePrefix, StringComparison.Ordinal) is true;

    [Fact]
    public void Catalog_has_duplicate_rules() => Assert.Contains(ReadRules(), r => IsDuplicate(r.Reason));

    [Fact]
    public void Every_duplicate_points_to_a_kept_error_rule_from_another_package()
    {
        List<(string Id, string Package, string Severity, string? Reason)> rules = ReadRules();

        foreach ((string? Id, string? Package, string? Severity, string? Reason) in rules.Where(r => IsDuplicate(r.Reason)))
        {
            string keptId = Reason![DuplicatePrefix.Length..].Trim();
            List<(string Id, string Package, string Severity, string? Reason)> kept = [.. rules.Where(r => r.Id == keptId)];

            (string Id, string Package, string Severity, string? Reason) target = Assert.Single(kept);
            Assert.True(target.Severity is "error", $"{Id} duplicates {keptId}, which is '{target.Severity}'");
            Assert.False(IsDuplicate(target.Reason), $"{Id} duplicates {keptId}, which is itself a duplicate");
            Assert.NotEqual(Package, target.Package, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Production_globalconfig_has_no_repeated_key()
    {
        List<string> keys =
        [
            .. File.ReadAllLines(Path.Combine(_repositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig"))
            .Select(line => KeyLine.Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups["key"].Value),
        ];

        Assert.NotEmpty(keys);
        Assert.Empty(keys.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key));
    }
}
