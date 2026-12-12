using System.Globalization;
using System.Text.Json;

namespace Sy11a.Catalog.Cli;

internal static class SarifFindingCollector
{
    public static void CollectFindings(CompiledProject project, RepoFindingContext ctx)
    {
        string sarifRelative = TryRelativize(project.SarifPath, ctx.CopyRootPrefix);
        SarifRoot? sarif = ReadSarifOrRecordWarning(project, sarifRelative, ctx);
        if (sarif is null || sarif.Runs is null)
        {
            return;
        }

        int ordinal = 0;
        foreach (SarifRun run in sarif.Runs)
        {
            ordinal = ProcessRun(run, ordinal, ctx);
        }
    }

    private static SarifRoot? ReadSarifOrRecordWarning(CompiledProject project, string sarifRelative, RepoFindingContext ctx)
    {
        if (!File.Exists(project.SarifPath))
        {
            RecordSarifProblem(sarifRelative, ctx.RepositoryName, ctx.Errors, "SARIF file missing");
            return null;
        }
        try
        {
            using FileStream stream = File.OpenRead(project.SarifPath);
            return JsonSerializer.Deserialize<SarifRoot>(stream, AuditJson.ReaderOptions);
        }
        catch (IOException ex)
        {
            RecordSarifProblem(sarifRelative, ctx.RepositoryName, ctx.Errors, ex.Message);
            return null;
        }
        catch (JsonException ex)
        {
            RecordSarifProblem(sarifRelative, ctx.RepositoryName, ctx.Errors, ex.Message);
            return null;
        }
    }

    private static void RecordSarifProblem(string sarifRelative, string repositoryName, List<string> repoErrors, string message)
    {
        repoErrors.Add(sarifRelative + ": " + message);
        Console.Error.WriteLine($"warning: {repositoryName}: {sarifRelative}: {message}");
    }

    private static int ProcessRun(SarifRun run, int ordinal, RepoFindingContext ctx)
    {
        if (run.Results is null)
        {
            return ordinal;
        }
        foreach (SarifResult result in run.Results)
        {
            ordinal = ProcessResult(result, ordinal, ctx);
        }
        return ordinal;
    }

    private static int ProcessResult(SarifResult result, int ordinal, RepoFindingContext ctx)
    {
        string ruleId = result.RuleId ?? string.Empty;
        if (string.IsNullOrEmpty(ruleId))
        {
            ordinal++;
            return ordinal;
        }

        if (ruleId is "AD0001")
        {
            RecordAnalyzerFailure(result, ctx);
            ordinal++;
            return ordinal;
        }

        if (!ctx.CatalogIds.Contains(ruleId))
        {
            ordinal++;
            return ordinal;
        }

        LocationRef? location = ExtractLocation(result, ctx.CopyRootPrefix);
        if (location is null || IsExcludedPath(location.Path))
        {
            ordinal++;
            return ordinal;
        }

        if (!ctx.RuleStates.TryGetValue(ruleId, out RuleState? state))
        {
            ordinal++;
            return ordinal;
        }

        LocationKey key = new(ruleId, location.Path, location.Line, location.Column);
        if (result.Suppressions is { Count: > 0 })
        {
            if (ctx.SuppressedLocations.Add(key))
            {
                state.Suppressed.Increment(ctx.RepositoryName);
            }
            ordinal++;
            return ordinal;
        }

        if (ctx.HitLocations.Add(key))
        {
            state.ByRepository.Increment(ctx.RepositoryName);
            state.AddLineKey(LineKeyFor(ctx.RepositoryName, location.Path, location.Line));
            state.AddHitCandidate(new HitCandidate(
                ctx.RepositoryName, location.Path, location.Line, location.Column, ordinal));
        }
        ordinal++;
        return ordinal;
    }

    private static void RecordAnalyzerFailure(SarifResult result, RepoFindingContext ctx)
    {
        string msg = result.Message?.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(msg))
        {
            return;
        }
        if (!ctx.AnalyzerFailures.TryGetValue("AD0001", out List<AnalyzerFailureEntry>? list))
        {
            List<AnalyzerFailureEntry> newList = [];
            ctx.AnalyzerFailures["AD0001"] = newList;
            list = newList;
        }
        list.Add(new AnalyzerFailureEntry(ctx.RepositoryName, msg));
    }

    private static string TryRelativize(string path, string copyRootPrefix)
    {
        string normalized = path.Replace('\\', '/');
        if (string.IsNullOrEmpty(copyRootPrefix))
        {
            return normalized;
        }
        string prefix = copyRootPrefix;
        if (!prefix.EndsWith('/', StringComparison.Ordinal))
        {
            prefix += "/";
        }
        return normalized.StartsWith(prefix, StringComparison.Ordinal)
            ? normalized[prefix.Length..]
            : normalized;
    }

    public static LocationRef? ExtractLocation(SarifResult result, string copyRootPrefix)
    {
        if (result.Locations is not { Count: > 0 })
        {
            return null;
        }
        SarifPhysicalLocation? phys = result.Locations[0].PhysicalLocation;
        if (phys is null)
        {
            return null;
        }
        string? uri = phys.ArtifactLocation?.Uri;
        if (string.IsNullOrEmpty(uri))
        {
            return null;
        }

        string local = uri;
        if (local.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try { local = new Uri(local).LocalPath; } catch (UriFormatException) { local = uri; }
        }
        local = TryRelativize(local, copyRootPrefix);

        int lineNo = phys.Region?.StartLine ?? 0;
        int colNo = phys.Region?.StartColumn ?? 0;
        return new LocationRef(local, lineNo, colNo);
    }

    private static bool IsExcludedPath(string relativePath)
    {
        string normalized = relativePath.Replace('\\', '/');
        foreach (string segment in normalized.Split('/'))
        {
            if (segment is "obj" or "bin")
            {
                return true;
            }
        }
        return false;
    }

    private static string LineKeyFor(string repository, string path, int line)
        => repository + "|" + path + "|" + line.ToString(CultureInfo.InvariantCulture);
}