using System.Globalization;
using System.Text.Json;
using Sy11a.Catalog.Analysis;

namespace Sy11a.Catalog.Cli;

// Reads the four inputs the audit loop needs: the corpus (validated against
// schema 2), the optional --at snapshot (validated against the corpus entries),
// the catalog at `<repo>/catalog/rules.json`, and the analyzer list probe from
// the in-tree Probe project. The probe and the catalog are needed by every
// per-repository audit; the snapshot is only needed when --at is set.
internal static class AuditInputPreparer
{
    public static async Task<AuditInputs?> PrepareAsync(
        string repositoryRoot,
        string corpusPath,
        string? onlyName,
        bool usePolicy,
        bool noFetch,
        string? atPath,
        CancellationToken cancellationToken)
    {
        CorpusDocument? corpus = await ReadCorpusAsync(corpusPath, cancellationToken).ConfigureAwait(false);
        if (corpus is null)
        {
            return null;
        }

        if (!await ValidateCorpusAsync(corpusPath, corpus).ConfigureAwait(false))
        {
            return null;
        }

        AtSnapshot? atSnapshot = null;
        if (atPath is not null)
        {
            atSnapshot = await LoadAtSnapshotAsync(atPath, cancellationToken).ConfigureAwait(false);
            if (atSnapshot is null)
            {
                return null;
            }
        }

        List<CorpusRepositoryEntry> repositories = SelectRepositories(corpus, onlyName);

        if (atSnapshot is not null && atPath is not null && !await ValidateSelectedShasAsync(
            atPath, atSnapshot, repositories).ConfigureAwait(false))
        {
            return null;
        }

        CatalogDocument? catalog = await ReadCatalogAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (catalog is null)
        {
            return null;
        }

        AnalyzerListProbeResult? probe = await RunProbeAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (probe is null)
        {
            return null;
        }

        HashSet<string> auditFileNames = BuildAuditFileNames(probe.AnalyzerPaths);
        IReadOnlyDictionary<string, string>? atShas = atSnapshot is null
            ? null
            : BuildAtShas(atSnapshot);

        return new AuditInputs(
            repositoryRoot,
            catalog,
            probe.AnalyzerPaths,
            auditFileNames,
            repositories,
            usePolicy,
            noFetch,
            atShas);
    }

    private static async Task<bool> ValidateCorpusAsync(
        string corpusPath, CorpusDocument corpus)
    {
        if (corpus.SchemaVersion is not 2)
        {
            await Console.Error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"Sy11a.Catalog: corpus file '{corpusPath}' has schemaVersion {corpus.SchemaVersion}; version 2 is required: replace each entry's \"sha\" with \"ref\" (for example \"origin/master\") and set \"schemaVersion\": 2."),
                CancellationToken.None)
                .ConfigureAwait(false);
            return false;
        }

        if (corpus.Repositories is null || corpus.Repositories.Count is 0)
        {
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: corpus file '{corpusPath}' has no repositories.",
                CancellationToken.None)
                .ConfigureAwait(false);
            return false;
        }
        foreach (CorpusRepositoryEntry entry in corpus.Repositories)
        {
            if (!string.IsNullOrEmpty(entry.Sha))
            {
                await Console.Error.WriteLineAsync(
                    $"Sy11a.Catalog: corpus entry '{entry.Name}' has \"sha\"; schema 2 takes \"ref\" (pin the fetched commit with \"url\" and \"commit\", or a run's commits with --at).",
                    CancellationToken.None)
                    .ConfigureAwait(false);
                return false;
            }
            if (string.IsNullOrEmpty(entry.Ref))
            {
                await Console.Error.WriteLineAsync(
                    $"Sy11a.Catalog: corpus entry '{entry.Name}' has no \"ref\".",
                    CancellationToken.None)
                    .ConfigureAwait(false);
                return false;
            }
            string? pinError = PinError(entry);
            if (pinError is not null)
            {
                await Console.Error.WriteLineAsync(
                    $"Sy11a.Catalog: corpus entry '{entry.Name}' {pinError}",
                    CancellationToken.None)
                    .ConfigureAwait(false);
                return false;
            }
        }
        return true;
    }

    // The fetch's provenance (#913): `url` and `commit` come as a pair or
    // not at all, and each in the one form the fetch takes. A malformed
    // pin ends the run before any repository is touched, with or without
    // --no-fetch: the corpus file is wrong either way. An entry with
    // neither is valid here; the fetch refuses it per entry
    // (CorpusRevision), and --no-fetch and --at never need them.
    private static string? PinError(CorpusRepositoryEntry entry)
    {
        bool hasUrl = entry.Url is not null;
        bool hasCommit = entry.Commit is not null;
        if (hasUrl != hasCommit)
        {
            return "names one of \"url\" and \"commit\" without the other; the fetch takes both from the corpus file.";
        }
        if (hasUrl && CorpusRevision.CanonicalFetchUrl(entry.Url) is null)
        {
            return $"has \"url\" '{entry.Url}', which is not an https URL with a host and no user, query or fragment.";
        }
        return hasCommit && !CorpusRevision.IsPinnedCommit(entry.Commit)
            ? $"has \"commit\" '{entry.Commit}', which is not a full commit id (40 lowercase hex digits)."
            : null;
    }

    private static async Task<AtSnapshot?> LoadAtSnapshotAsync(
        string atPath, CancellationToken cancellationToken)
    {
        AtSnapshot? snapshot;
        try
        {
            snapshot = await CorpusRevision.LoadAtSnapshotAsync(atPath, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: invalid --at file '{atPath}': {ex.Message}",
                CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: --at file '{atPath}' is unreadable: {ex.Message}",
                CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        if (snapshot is null || snapshot.Repositories is null)
        {
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: invalid --at file '{atPath}': empty or missing repositories.",
                cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        return snapshot;
    }

    private static async Task<bool> ValidateSelectedShasAsync(
        string atPath,
        AtSnapshot snapshot,
        IReadOnlyList<CorpusRepositoryEntry> selected)
    {
        Dictionary<string, string> shasByName = BuildAtShas(snapshot);

        List<string> missing = [];
        foreach (CorpusRepositoryEntry entry in selected)
        {
            if (!shasByName.ContainsKey(entry.Name!))
            {
                missing.Add(entry.Name!);
            }
        }
        if (missing.Count is 0)
        {
            return true;
        }

        await Console.Error.WriteLineAsync(
            $"Sy11a.Catalog: --at file '{atPath}' has no commit for: {string.Join(", ", missing)}",
            CancellationToken.None)
            .ConfigureAwait(false);
        return false;
    }

    private static Dictionary<string, string> BuildAtShas(AtSnapshot snapshot)
    {
        Dictionary<string, string> shasByName = [with(StringComparer.Ordinal)];
        foreach (AtRepositoryEntry atEntry in snapshot.Repositories!)
        {
            if (!string.IsNullOrEmpty(atEntry.Name) && !string.IsNullOrEmpty(atEntry.Sha))
            {
                shasByName[atEntry.Name] = atEntry.Sha;
            }
        }
        return shasByName;
    }

    private static async Task<CorpusDocument?> ReadCorpusAsync(string corpusPath, CancellationToken cancellationToken)
    {
        FileStream corpusStream = File.OpenRead(corpusPath);
        try
        {
            CorpusDocument? corpusDoc = await JsonSerializer.DeserializeAsync<CorpusDocument>(
                corpusStream, AuditJson.ReaderOptions, cancellationToken).ConfigureAwait(false);
            return corpusDoc ?? throw new InvalidOperationException("Empty corpus file.");
        }
        catch (JsonException ex)
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: invalid corpus file '{corpusPath}': {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        finally
        {
            await corpusStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<CatalogDocument?> ReadCatalogAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        string rulesPath = Path.Combine(repositoryRoot, "catalog", "rules.json");
        if (!File.Exists(rulesPath))
        {
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: catalog/rules.json not found at '{rulesPath}'."
                + " Run `generate` first.",
                cancellationToken).ConfigureAwait(false);
            return null;
        }
        FileStream rulesStream = File.OpenRead(rulesPath);
        try
        {
            CatalogDocument? catalog = await JsonSerializer.DeserializeAsync<CatalogDocument>(
                rulesStream, AuditJson.ReaderOptions, cancellationToken).ConfigureAwait(false);
            return catalog ?? throw new InvalidOperationException("Empty catalog file.");
        }
        catch (JsonException ex)
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: invalid catalog/rules.json: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        finally
        {
            await rulesStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The probe the audit reads the analyzer list from: the in-tree
    // probe project must be there, and a run that fails — a failure
    // `IsProbeFailure` lists — is a soft failure, named on stderr and
    // answered as no probe.
    private static async Task<AnalyzerListProbeResult?> RunProbeAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        if (!await CatalogPaths.RequireProbeProjectAsync(repositoryRoot).ConfigureAwait(false))
        {
            return null;
        }

        (AnalyzerListProbeResult? probe, string? probeFailure) = await AnalyzerListProbe.TryRunAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (probe is null)
        {
            await Console.Error.WriteLineAsync("Sy11a.Catalog: " + probeFailure, cancellationToken).ConfigureAwait(false);
            return null;
        }
        return probe;
    }

    private static HashSet<string> BuildAuditFileNames(IReadOnlyList<string> analyzerPaths)
    {
        HashSet<string> auditFileNames = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string p in analyzerPaths)
        {
            string name = Path.GetFileName(p);
            if (!string.IsNullOrEmpty(name))
            {
                _ = auditFileNames.Add(name);
            }
        }
        return auditFileNames;
    }

    private static List<CorpusRepositoryEntry> SelectRepositories(CorpusDocument corpus, string? onlyName)
        => [.. corpus.Repositories!.Where(r => onlyName is null || string.Equals(r.Name, onlyName, StringComparison.Ordinal))];
}