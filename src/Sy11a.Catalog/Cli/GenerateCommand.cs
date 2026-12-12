using System.CommandLine;
using System.Globalization;
using System.Reflection;
using System.Security;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Model;
using Sy11a.Gate.FileTree;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static class GenerateCommand
{
    private static readonly JsonSerializerOptions _writerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        Encoder = StringifyJsonEncoder.Instance,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private static readonly JsonSerializerOptions _readerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // The generate command's action: the body of the command, with the repository
    // root resolved when the action runs (the git probe delegate is the seam:
    // the probe that answers with a root, no repository, or a refusal, supplied
    // by the caller in place of the gate's own git) and the output path read
    // from the parse. The probe project comes first: the command refuses it
    // before it reads the global config and the package version, the order it
    // has always had.
    internal static Func<ParseResult, CancellationToken, Task<int>> Invocation(
        Option<string?> output,
        Func<string, GitProbeResult> showToplevel)
    {
        return async (parseResult, cancellationToken) =>
        {
            // The repository root, resolved when the action runs by the
            // gate's own git probe: a probe that refuses (no trusted git, a
            // start failure, a timeout) fails the command closed - the
            // refusal is on stderr and the exit code is 2 - and a probe
            // that finds no repository keeps the current directory as the
            // root.
            string? repositoryRoot = await RepositoryRoot.ResolveAsync(showToplevel).ConfigureAwait(false);
            if (repositoryRoot is null)
            {
                return 2;
            }

            return await RunAsync(parseResult, output, repositoryRoot, cancellationToken).ConfigureAwait(false);
        };
    }

    // The command body once the root is known: split from Invocation so the
    // fail-closed root check stays the first thing the action does.
    private static async Task<int> RunAsync(
        ParseResult parseResult,
        Option<string?> output,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        string? outputPath = parseResult.GetValue(output);
        string resolvedOutputPath = ResolveOutputPath(repositoryRoot, outputPath);
        if (!await CatalogPaths.RequireProbeProjectAsync(repositoryRoot).ConfigureAwait(false))
        {
            return 2;
        }

        IReadOnlyDictionary<string, Decision>? decisions = await TryLoadGlobalConfigAsync(repositoryRoot).ConfigureAwait(false);
        if (decisions is null)
        {
            return 2;
        }

        Source? sy11aAnalyzersSource = TryLoadSy11aAnalyzersSource(repositoryRoot);
        if (sy11aAnalyzersSource is null)
        {
            return 2;
        }

        (AnalyzerListProbeResult? probe, string? probeFailure) = await AnalyzerListProbe.TryRunAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (probe is null)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + probeFailure, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        List<LoadOutcome> outcomes = await LoadAnalyzersAsync(probe, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Source> sources = BuildSources(outcomes, probe.SdkVersion, sy11aAnalyzersSource);
        RuleCatalog ruleCatalog = RuleCatalogBuilder.Build(outcomes, decisions, probe.SdkVersion, sy11aAnalyzersSource);

        IReadOnlyDictionary<string, RuleText> ruleTexts = LoadRuleTexts(Path.Combine(repositoryRoot, "catalog", "rule-text.json"), out string? ruleTextsError);
        if (ruleTextsError is not null)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + ruleTextsError, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        IReadOnlyList<RuleEntry> rules = ApplyRuleTexts(ruleCatalog.Rules, ruleTexts, out string? textError);
        if (textError is not null)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + textError, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        Model.Catalog catalog = new(1, sources, rules);
        TreeWriteRefusal? writeRefusal = WriteCatalog(catalog, resolvedOutputPath, repositoryRoot);
        if (writeRefusal is not null)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + writeRefusal.Message, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        PrintSummary(sources, rules, ruleCatalog.PerPackage, ruleCatalog.SkippedTypes, resolvedOutputPath);
        await PrintWarningsAsync(outcomes).ConfigureAwait(false);
        return 0;
    }

    private static string ResolveOutputPath(string repositoryRoot, string? outputPath)
        => CatalogPaths.RootAgainstRepository(repositoryRoot, outputPath ?? Path.Combine(repositoryRoot, "catalog", "rules.json"));

    private static Source? TryLoadSy11aAnalyzersSource(string repositoryRoot)
    {
        string packagingProjectPath = Path.Combine(repositoryRoot, "src", "Sy11a.Analyzers", "Sy11a.Analyzers.csproj");
        try
        {
            XDocument document = XDocument.Load(packagingProjectPath);
            string version = document.Descendants("Version")
                .Select(v => v.Value.Trim())
                .FirstOrDefault(v => v.Length > 0)
                ?? throw new InvalidOperationException($"No <Version> element in '{packagingProjectPath}'.");
            return new Source("Sy11a.Analyzers", version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
            or XmlException or InvalidOperationException)
        {
            Console.Error.WriteLine("Sy11a.Catalog: cannot read the Sy11a.Analyzers package version: " + ex.Message);
            return null;
        }
    }

    private static string GlobalConfigPath(string repositoryRoot)
        => Path.Combine(repositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig");

    private static async Task<IReadOnlyDictionary<string, Decision>?> TryLoadGlobalConfigAsync(string repositoryRoot)
    {
        string globalConfigPath = GlobalConfigPath(repositoryRoot);
        if (!File.Exists(globalConfigPath))
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: global config not found at '{globalConfigPath}'.", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        try
        {
            return GlobalConfigPolicy.Parse(globalConfigPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + ex.Message, CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<List<LoadOutcome>> LoadAnalyzersAsync(AnalyzerListProbeResult probe, CancellationToken cancellationToken)
    {
        List<LoadOutcome> outcomes = [];
        foreach (string analyzerPath in probe.AnalyzerPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await TryLoadAnalyzerAsync(analyzerPath, cancellationToken).ConfigureAwait(false));
        }
        return outcomes;
    }

    private static async Task<LoadOutcome> TryLoadAnalyzerAsync(string analyzerPath, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => AnalyzerReader.Load(analyzerPath, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            return new LoadOutcome(
                analyzerPath,
                Array.Empty<AnalyzerInfo>(),
                Array.Empty<CodeFixInfo>(),
                new[] { $"Failed to load '{analyzerPath}': {ex.Message}" },
                Array.Empty<string>());
        }
    }

    private static bool IsLoadFailure(Exception ex)
    {
        return ex is OperationCanceledException
            or IOException or UnauthorizedAccessException or BadImageFormatException
            or ArgumentException or NotSupportedException or SecurityException
            or TypeLoadException or ReflectionTypeLoadException or InvalidOperationException;
    }

    private static IReadOnlyList<Source> BuildSources(IReadOnlyList<LoadOutcome> outcomes, string sdkVersion, Source sy11aAnalyzersSource)
    {
        SortedSet<string> seen = [with(StringComparer.Ordinal)];
        List<Source> sources = [];
        foreach (LoadOutcome outcome in outcomes)
        {
            Source source;
            try
            {
                source = SourceIdentifier.Identify(outcome.AssemblyPath, sdkVersion, sy11aAnalyzersSource);
            }
            catch (Exception ex) when (SourceIdentifier.IsSourceIdentificationFailure(ex))
            {
                Console.Error.WriteLine("warning: " + ex.Message);
                continue;
            }

            if (seen.Add(source.Package + "|" + source.Version))
            {
                sources.Add(source);
            }
        }
        return sources
            .OrderBy(s => s.Package, StringComparer.Ordinal)
            .ThenBy(s => s.Version, StringComparer.Ordinal)
            .ToList();
    }

    // The catalog's JSON through the link-safe write the fleet's reports
    // share (TreeReportFile): the directories come with the write, a link
    // below the repository root is refused before anything could follow
    // it, and the refusal is the command's own failure — the message on
    // stderr, the exit code 2.
    private static TreeWriteRefusal? WriteCatalog(Model.Catalog catalog, string outputPath, string repositoryRoot)
    {
        return TreeReportFile.Write(
            outputPath,
            repositoryRoot,
            stream =>
            {
                JsonSerializer.Serialize(stream, catalog, _writerOptions);
                stream.WriteByte((byte)'\n');
            });
    }

    private static void PrintSummary(
        IReadOnlyList<Source> sources,
        IReadOnlyList<RuleEntry> rules,
        IReadOnlyDictionary<string, int> perPackage,
        IReadOnlyList<string> skippedTypes,
        string outputPath)
    {
        string summaryPerPackage = string.Join(", ",
            perPackage.OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                     .Select(kvp => string.Create(CultureInfo.InvariantCulture, $"{kvp.Key}={kvp.Value}")));

        Console.WriteLine(
            $"Sy11a.Catalog: wrote {rules.Count} rules across {sources.Count} sources to '{outputPath}'."
            + $" Skipped types: {skippedTypes.Count}. Per source: {summaryPerPackage}.");
    }

    private static async Task PrintWarningsAsync(IReadOnlyList<LoadOutcome> outcomes)
    {
        List<string> warnings = [.. outcomes
            .SelectMany(o => o.Warnings)
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Distinct(StringComparer.Ordinal),];
        foreach (string warning in warnings)
        {
            await Console.Error.WriteLineAsync("warning: " + warning, CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static IReadOnlyDictionary<string, RuleText> LoadRuleTexts(string path, out string? error)
    {
        if (!File.Exists(path))
        {
            error = null;
            return new Dictionary<string, RuleText>(StringComparer.Ordinal);
        }

        RuleTextFile? file;
        try
        {
            using FileStream stream = File.OpenRead(path);
            file = JsonSerializer.Deserialize<RuleTextFile>(stream, _readerOptions);
        }
        catch (JsonException ex)
        {
            error = $"catalog/rule-text.json is not valid JSON: {ex.Message}";
            return new Dictionary<string, RuleText>(StringComparer.Ordinal);
        }

        if (file is null)
        {
            error = "catalog/rule-text.json is not valid JSON: document is null.";
            return new Dictionary<string, RuleText>(StringComparer.Ordinal);
        }
        if (file.SchemaVersion is not 1)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"catalog/rule-text.json has schemaVersion {file.SchemaVersion}; expected 1.");
            return new Dictionary<string, RuleText>(StringComparer.Ordinal);
        }
        if (file.Rules is null)
        {
            error = "catalog/rule-text.json is missing the 'rules' object.";
            return new Dictionary<string, RuleText>(StringComparer.Ordinal);
        }

        Dictionary<string, RuleText> result = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, RuleTextEntry> kvp in file.Rules)
        {
            string id = kvp.Key;
            RuleTextEntry? entry = kvp.Value;
            if (entry is null
                || string.IsNullOrWhiteSpace(entry.Why)
                || string.IsNullOrWhiteSpace(entry.Do)
                || string.IsNullOrWhiteSpace(entry.Not))
            {
                error = $"catalog/rule-text.json entry '{id}' has an empty why, do, or not.";
                return new Dictionary<string, RuleText>(StringComparer.Ordinal);
            }
            result[id] = new RuleText(entry.Why, entry.Do, entry.Not);
        }

        error = null;
        return result;
    }

    internal static IReadOnlyList<RuleEntry> ApplyRuleTexts(
        IReadOnlyList<RuleEntry> rules,
        IReadOnlyDictionary<string, RuleText> ruleTexts,
        out string? error)
    {
        if (ruleTexts.Count is 0)
        {
            error = null;
            return rules;
        }

        Dictionary<string, RuleEntry> byId = [with(StringComparer.Ordinal)];
        foreach (RuleEntry entry in rules)
        {
            byId[entry.Id] = entry;
        }

        foreach (KeyValuePair<string, RuleText> kvp in ruleTexts)
        {
            string id = kvp.Key;
            if (!byId.TryGetValue(id, out RuleEntry? existing))
            {
                error = $"rule '{id}' in catalog/rule-text.json is not in the generated catalog.";
                return rules;
            }
            if (string.Equals(existing.Decision.Severity, GlobalConfigPolicy.NoneSeverity, StringComparison.Ordinal))
            {
                error = $"rule '{id}' has text in catalog/rule-text.json but its decision is 'none'.";
                return rules;
            }
        }

        List<RuleEntry> merged = [with(rules.Count)];
        foreach (RuleEntry entry in rules)
        {
            if (ruleTexts.TryGetValue(entry.Id, out RuleText? text))
            {
                merged.Add(entry with { Text = text });
            }
            else
            {
                merged.Add(entry);
            }
        }

        error = null;
        return merged;
    }
}