using System.Globalization;
using Sy11a.Git.Inputs;
using Sy11a.Gate.Settings;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-built <see cref="RunContext"/> for SYG0106: the settings that name the signal files, a fake reader that serves the
/// text of each file at the base and at the head, and realistic catalog and globalconfig snippets.
/// </summary>
internal static class GateSignalsRuleTestSupport
{
    public const string Catalog = "catalog/rules.json";

    public const string GlobalConfig = "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig";

    public const string RuleKindsPath = "policy/rule-kinds.json";

    public const string BaseSha = "base";

    public const string HeadSha = "head";

    public static GateSettings SignalSettings(string catalog = Catalog, string[]? globalConfigs = null, string? dialect = null, string? ruleKinds = null)
    {
        string[] configs = globalConfigs ?? [GlobalConfig];
        string list = GitSectionSettings.Quoted(configs);
        string dialectPart = dialect is null ? string.Empty : "\"dialect\": \"" + dialect + "\", ";
        string kindsPart = ruleKinds is null ? string.Empty : ", \"ruleKinds\": \"" + ruleKinds + "\"";
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            [catalog] = "{}",
            [GitSectionSettings.SettingsFile] = "{ \"schemaVersion\": 1, \"git\": { " + dialectPart + "\"gateSignals\": { \"catalog\": \"" + catalog
                + "\", \"globalconfig\": [" + list + "]" + kindsPart + " } } }",
        };
        if (ruleKinds is not null)
        {
            files[ruleKinds] = "[]";
        }

        // The loader refuses a globalconfig path the repository does not hold.
        foreach (string config in configs)
        {
            files[config] = string.Empty;
        }

        return GitSectionSettings.LoadFiles(files);
    }

    public static RunContext Context(
        string title,
        string[] paths,
        IReadOnlyDictionary<string, string> files,
        GateSettings? settings = null,
        string branch = "feature/x",
        bool withGit = true,
        string[]? deleted = null,
        string[]? headFiles = null,
        string[]? baseFiles = null,
        string? baseSha = null,
        string? repositoryRoot = null)
    {
        string[] gone = deleted ?? [];
        RunContext context = TypeRuleTestSupport.Context(
            title,
            paths,
            branch,
            settings: settings ?? SignalSettings(),
            baseSha: baseSha,
            repositoryRoot: repositoryRoot);
        List<ChangedPath> changed = [.. paths.Select(path => new ChangedPath(path, gone.Contains(path, StringComparer.Ordinal) ? 'D' : 'M'))];
        string[] listed = headFiles ?? [.. new[] { Catalog, GlobalConfig }.Where(path => !gone.Contains(path, StringComparer.Ordinal))];
        FakeGitReader git = new()
        {
            Files = files,
            HeadFiles = listed,
            BaseFiles = baseFiles,
            BaseSha = baseSha ?? BaseSha,
        };
        return context with { Change = context.Change with { ChangedPaths = changed }, Git = withGit ? git : null };
    }

    public static Dictionary<string, string> Files(string path, string? baseText, string? headText, string? baseSha = null)
    {
        Dictionary<string, string> files = [with(StringComparer.Ordinal)];
        if (baseText is not null)
        {
            files[(baseSha ?? BaseSha) + ":" + path] = baseText;
        }

        if (headText is not null)
        {
            files[HeadSha + ":" + path] = headText;
        }

        return files;
    }

    /// <summary>
    /// The settings file as JSON text, naming the given catalog and globalconfigs (a base revision holds it as text).
    /// </summary>
    public static string SettingsJson(string catalog, params string[] globalConfigs)
    {
        string list = GitSectionSettings.Quoted(globalConfigs);
        return "{ \"schemaVersion\": 1, \"git\": { \"gateSignals\": { \"catalog\": \"" + catalog
            + "\", \"globalconfig\": [" + list + "] } } }";
    }

    /// <summary>
    /// The settings file as JSON text, naming a rule-kinds file as well.
    /// </summary>
    public static string SettingsJsonWithRuleKinds(string catalog, string ruleKinds, params string[] globalConfigs)
    {
        string list = GitSectionSettings.Quoted(globalConfigs);
        return "{ \"schemaVersion\": 1, \"git\": { \"gateSignals\": { \"catalog\": \"" + catalog
            + "\", \"globalconfig\": [" + list + "], \"ruleKinds\": \"" + ruleKinds + "\" } } }";
    }

    /// <summary>
    /// The settings of a head that names no gateSignals at all.
    /// </summary>
    public static GateSettings NoSignalSettings() => TypeRuleTestSupport.Context("fix: x", []).Settings;

    /// <summary>
    /// The files of a revision: the given texts, keyed by revision and path.
    /// </summary>
    public static Dictionary<string, string> With(Dictionary<string, string> files, string sha, string path, string text)
    {
        files[sha + ":" + path] = text;
        return files;
    }

    public static string CatalogOf(params string[] ids)
    {
        string rules = string.Join(
            ",\n",
            ids.Select(static id => "    { \"id\": \"" + id + "\", \"title\": \"title of " + id + "\", \"why\": \"w\", \"do\": \"d\", \"not\": \"n\" }"));
        return "{\n  \"schemaVersion\": 1,\n  \"sources\": [ { \"package\": \"Sy11a.Analyzers\", \"version\": \"0.29.6\" } ],\n  \"rules\": [\n"
            + rules + "\n  ]\n}\n";
    }

    /// <summary>
    /// A catalog whose rules carry a default severity and a decision severity (a null one is left out, as the catalog may).
    /// </summary>
    public static string CatalogWith(params (string Id, string? DefaultSeverity, string? Decision)[] rules)
    {
        IEnumerable<string> lines = rules.Select(static rule =>
            "    { \"id\": \"" + rule.Id + "\", \"title\": \"t\""
            + (rule.DefaultSeverity is null ? string.Empty : ", \"defaultSeverity\": \"" + rule.DefaultSeverity + "\"")
            + (rule.Decision is null ? string.Empty : ", \"decision\": { \"severity\": \"" + rule.Decision + "\", \"reason\": null }")
            + " }");
        return "{\n  \"schemaVersion\": 1,\n  \"rules\": [\n" + string.Join(",\n", lines) + "\n  ]\n}\n";
    }

    /// <summary>
    /// A rule-kinds file: one entry per (id, effect), in the order given (the reader wants strictly increasing ids).
    /// </summary>
    public static string RuleKindsOf(params (string Id, string Effect)[] entries)
    {
        IEnumerable<string> lines = entries.Select(static entry =>
            "  { \"id\": \"" + entry.Id + "\", \"kind\": \"quality\", \"effect\": \"" + entry.Effect
            + "\", \"variant\": null, \"reason\": \"r\" }");
        return "[\n" + string.Join(",\n", lines) + "\n]\n";
    }

    public static string GlobalConfigOf(params (string Id, string Severity)[] rules)
    {
        IEnumerable<string> lines = rules.Select(static rule => "dotnet_diagnostic." + rule.Id + ".severity = " + rule.Severity);
        return "is_global = true\nglobal_level = 100\n\n# the policy\ndotnet_analyzer_diagnostic.severity = error\n\n"
            + string.Join('\n', lines) + "\n";
    }

    public static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}
