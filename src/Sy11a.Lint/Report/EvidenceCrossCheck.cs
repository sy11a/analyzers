using System.Text;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Plan 0001 M7, T72: cross-check the logger's diagnostics against the SARIF findings,
// per compiled project. L is every error/warning diagnostic the logger captured from
// that project's Csc task. S is every unsuppressed SARIF result at level error or
// warning (an empty level reads as warning, as ReportBuilder already does). The two
// are compared as sets of (code, full file path, start line, start column); a
// missing location is ("", 0, 0). A difference raises a SY-EVIDENCE tool problem.
//
// This is the plan's "findings from the logger" rule expressed as a cross-check:
// every finding the lint reports comes from the SARIF, so an agreement proves no
// consumer-side script can rewrite, suppress or drop a result without the logger
// disagreeing. Up to 5 differences per side are named in the message.
//
// Per bug 7 of m7-lint-fix1: the cross-check runs from ReportBuilder's per-project
// loop on the SarifRoot it has already read; a project whose SARIF read failed
// (already reported as SY-NOSARIF) is skipped here.
internal static class EvidenceCrossCheck
{
    public const string EvidenceProblemId = "SY-EVIDENCE";

    private const string CscTaskName = "Csc";
    private const int MaxDifferencesNamed = 5;

    // Builds the per-project diagnostic index once for the whole run: every Csc
    // diagnostic is keyed by (project path, TargetFramework) the logger attributed
    // it to, so the per-project call below looks up one bucket per project. A
    // diagnostic whose Configuration is not the outer configuration belongs to a
    // different build context (operator ruling 2026-10-16: other-configuration
    // builds are listed, not gated): the report lists those contexts, but the
    // cross-check still compares only the outer configuration, so non-outer
    // diagnostics are skipped here.
    public static Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>>
        IndexDiagnosticsByProject(BuildEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> map = [];
        foreach (BuildEvidenceDiagnostic diagnostic in evidence.Diagnostics)
        {
            if (string.IsNullOrEmpty(diagnostic.ProjectPath))
            {
                continue;
            }

            if (!string.Equals(diagnostic.Configuration, evidence.OuterConfiguration, StringComparison.Ordinal))
            {
                continue;
            }

            (string Path, string TargetFramework) key =
                (diagnostic.ProjectPath, diagnostic.TargetFramework ?? string.Empty);
            if (!map.TryGetValue(key, out List<BuildEvidenceDiagnostic>? list))
            {
                list = [];
                map[key] = list;
            }

            list.Add(diagnostic);
        }

        return map;
    }

    public static void CheckProject(
        CompiledProject project,
        SarifRoot sarifRoot,
        Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> diagnosticsByProject,
        ICollection<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sarifRoot);
        ArgumentNullException.ThrowIfNull(diagnosticsByProject);
        ArgumentNullException.ThrowIfNull(problems);

        (string Path, string TargetFramework) key =
            (project.ProjectPath ?? string.Empty, project.TargetFramework ?? string.Empty);
        List<BuildEvidenceDiagnostic> projectDiagnostics =
            diagnosticsByProject.TryGetValue(key, out List<BuildEvidenceDiagnostic>? list)
                ? list
                : [];

        HashSet<DiagnosticKey> loggerKeys = BuildLoggerKeySet(projectDiagnostics);
        HashSet<DiagnosticKey> sarifKeys = ExtractSarifKeys(sarifRoot);

        List<DiagnosticKey> onlyInLogger = [.. loggerKeys.Except(sarifKeys)];
        List<DiagnosticKey> onlyInSarif = [.. sarifKeys.Except(loggerKeys)];

        if (onlyInLogger.Count is 0 && onlyInSarif.Count is 0)
        {
            return;
        }

        problems.Add(new ToolProblem(EvidenceProblemId, FormatDisagreement(
            project, onlyInLogger, onlyInSarif)));
    }

    private static string FormatDisagreement(CompiledProject project,
        List<DiagnosticKey> onlyInLogger, List<DiagnosticKey> onlyInSarif)
    {
        StringBuilder builder = new();
        _ = builder.Append(project.ProjectName);
        if (!string.IsNullOrEmpty(project.TargetFramework))
        {
            _ = builder.Append(" (").Append(project.TargetFramework).Append(')');
        }

        _ = builder.Append(": the build logger and the SARIF disagree on ");
        _ = builder.Append((onlyInLogger.Count + onlyInSarif.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        _ = builder.Append(" result(s)");

        if (onlyInLogger.Count > 0)
        {
            _ = builder.Append("; only in the logger: ");
            AppendSample(builder, onlyInLogger);
        }

        if (onlyInSarif.Count > 0)
        {
            _ = builder.Append("; only in the SARIF: ");
            AppendSample(builder, onlyInSarif);
        }

        return builder.ToString();
    }

    private static void AppendSample(StringBuilder builder, List<DiagnosticKey> keys)
    {
        keys.Sort(static (a, b) =>
        {
            int c = string.CompareOrdinal(a.Code, b.Code);
            if (c is not 0)
            {
                return c;
            }

            c = string.CompareOrdinal(a.Path, b.Path);
            if (c is not 0)
            {
                return c;
            }

            c = a.Line.CompareTo(b.Line);
            if (c is not 0)
            {
                return c;
            }

            return a.Column.CompareTo(b.Column);
        });

        int count = Math.Min(keys.Count, MaxDifferencesNamed);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                _ = builder.Append(", ");
            }

            DiagnosticKey key = keys[i];
            _ = builder.Append(key.Code);
            if (!string.IsNullOrEmpty(key.Path))
            {
                _ = builder.Append('@').Append(key.Path);
            }

            AppendLocation(builder, key);
        }

        AppendOverflowSuffix(builder, keys.Count - count);
    }

    private static void AppendOverflowSuffix(StringBuilder builder, int overflow)
    {
        if (overflow <= 0)
        {
            return;
        }

        _ = builder.Append(" (+")
            .Append(overflow.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(" more)");
    }

    private static void AppendLocation(StringBuilder builder, DiagnosticKey key)
    {
        if (key.Line <= 0 && key.Column <= 0)
        {
            return;
        }

        AppendLineColumn(builder, key.Line, key.Column);
    }

    // The "(<line>,<column>)" suffix, invariant-culture formatted. Shared with
    // BuildClassifier's SY-BUILD error text: one assembly, one location shape.
    internal static void AppendLineColumn(StringBuilder builder, int line, int column)
    {
        _ = builder.Append('(')
            .Append(line.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(',')
            .Append(column.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(')');
    }

    private static HashSet<DiagnosticKey> BuildLoggerKeySet(List<BuildEvidenceDiagnostic> diagnostics)
    {
        HashSet<DiagnosticKey> keys = [];
        foreach (BuildEvidenceDiagnostic diagnostic in diagnostics)
        {
            if (!string.Equals(diagnostic.TaskName, CscTaskName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _ = keys.Add(new DiagnosticKey(diagnostic.Code, NormalizeLoggerPath(diagnostic.File),
                diagnostic.Line, diagnostic.Column));
        }

        return keys;
    }

    private static HashSet<DiagnosticKey> ExtractSarifKeys(SarifRoot root)
    {
        HashSet<DiagnosticKey> keys = [];
        if (root.Runs is null)
        {
            return keys;
        }

        foreach (SarifRun run in root.Runs)
        {
            if (run.Results is null)
            {
                continue;
            }

            foreach (SarifResult result in run.Results)
            {
                if (TryCreateDiagnosticKey(result, out DiagnosticKey key))
                {
                    _ = keys.Add(key);
                }
            }
        }

        return keys;
    }

    private static bool TryCreateDiagnosticKey(SarifResult result, out DiagnosticKey key)
    {
        if (IsSuppressedOrIrrelevantLevel(result))
        {
            key = default;
            return false;
        }

        key = CreateKey(result);
        return true;
    }

    private static bool IsSuppressedOrIrrelevantLevel(SarifResult result)
    {
        if (result.Suppressions is { Count: > 0 })
        {
            return true;
        }

        string level = string.IsNullOrEmpty(result.Level) ? "warning" : result.Level;
        return level is not "error" and not "warning";
    }

    private static DiagnosticKey CreateKey(SarifResult result)
    {
        SarifPhysicalLocation? phys = FirstPhysicalLocation(result);
        SarifRegion? region = phys?.Region;
        return new DiagnosticKey(
            result.RuleId ?? string.Empty,
            NormalizeSarifPath(phys?.ArtifactLocation?.Uri),
            region?.StartLine ?? 0,
            region?.StartColumn ?? 0);
    }

    private static SarifPhysicalLocation? FirstPhysicalLocation(SarifResult result)
    {
        SarifLocation? firstLocation = result.Locations is { Count: > 0 } ? result.Locations[0] : null;
        return firstLocation?.PhysicalLocation;
    }

    // A diagnostic's File is a plain path the compiler saw; normalize it the same
    // way the compiled-project builder does so the cross-check compares apples to
    // apples (a relative `Sources` item the SARIF reports back as absolute has to
    // reach the same canonical form).
    private static string NormalizeLoggerPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        return BuildEvidencePaths.Normalize(path);
    }

    // SARIF artifactLocation.uri is a file:// URI; convert it to a local path and
    // normalize the same way the logger-side paths are normalized, so a URI of
    // `file:///path/to/file.cs` and a logger File of `/path/to/file.cs` compare
    // equal. Anything that does not parse as a `file:` URI is taken as-is (so a
    // relative URI or a path the SARIF kept verbatim still matches a logger File
    // with the same lexical form).
    private static string NormalizeSarifPath(string? uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            return string.Empty;
        }

        string local;
        if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                local = new Uri(uri).LocalPath;
            }
            catch (UriFormatException)
            {
                local = uri;
            }
        }
        else
        {
            local = uri;
        }

        return BuildEvidencePaths.Normalize(local);
    }

    private readonly record struct DiagnosticKey(string Code, string Path, int Line, int Column);
}