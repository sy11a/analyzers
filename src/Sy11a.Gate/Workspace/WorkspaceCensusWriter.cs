using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sy11a.Gate.Workspace;

// Writes the census (R-030): <ws>/census/<yyyy-MM-dd>.json holds the count
// of findings per rule, the count of files with findings per rule, each
// project's language version, the count of C# files in the repository, and
// the per-variant counts of each variant family the counters cover.
// Counts, rule IDs, variant ids and project names only - no code, no
// paths, no symbol names, no timestamp, no path inside the file. A
// same-day rerun overwrites the same day's file, so the folder holds one
// file per day; nothing is ever pruned. The camelCase JSON is the same
// options the report writer uses, and the lists are sorted before
// serialising (rules by rule ID, projects by name, then TFM, then
// language version, then variants by family, and each variant's counts
// by variant and rule IDs, all ordinal), so a second run over the same
// findings is byte-identical. `WriteProposal` writes the same-day draft
// profile (R-031) into `<ws>/census/<yyyy-MM-dd>-profile/`: the rendered
// globalconfig next to a small `sy11a-profile.json` sidecar that records
// the schema and policy versions.
public static class WorkspaceCensusWriter
{
    // The day's census file name (R-030): `<yyyy-MM-dd>.json` with the
    // invariant culture, so the same day in any locale names the same
    // file. Both the writer and the render-before-write call site use it
    // so the file name on disk and the `# census: <name>` line in the
    // draft are always the same string.
    public static string CensusFileName(DateOnly date)
        => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json";

    // Both writes refuse (BuildSandboxException, SY-SANDBOX) a workspace that
    // is no longer the one the run's sandboxes pinned (WorkspacePinRecord,
    // #1447).
    public static string Write(string workspaceFullPath, CensusReport report, DateOnly date)
    {
        WorkspacePinRecord.RequireStillPinned(workspaceFullPath);
        string censusDirectory = Path.Combine(workspaceFullPath, "census");
        _ = Directory.CreateDirectory(censusDirectory);
        string jsonPath = Path.Combine(censusDirectory, CensusFileName(date));
        // Written to a sibling temp file first, then moved over the day's
        // file, so a crash mid-write never leaves a truncated census behind.
        string tempPath = jsonPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(Sorted(report), WorkspaceReportWriter.JsonOptions));
        File.Move(tempPath, jsonPath, overwrite: true);
        return jsonPath;
    }

    public static string WriteProposal(string workspaceFullPath, DateOnly date, string globalConfig, string policyVersion)
    {
        ArgumentException.ThrowIfNullOrEmpty(workspaceFullPath);
        ArgumentNullException.ThrowIfNull(globalConfig);
        ArgumentException.ThrowIfNullOrEmpty(policyVersion);
        WorkspacePinRecord.RequireStillPinned(workspaceFullPath);

        string dateStamp = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string profileDirectory = Path.Combine(workspaceFullPath, "census", dateStamp + "-profile");
        _ = Directory.CreateDirectory(profileDirectory);

        string globalConfigPath = Path.Combine(profileDirectory, "profile.globalconfig");
        string globalConfigTempPath = globalConfigPath + ".tmp";
        // The S3 overlay guard reads the draft by byte, so the BOM is off
        // and the temp-then-move pattern is the same one `Write` uses: a
        // crash mid-write never leaves a half-written profile behind.
        File.WriteAllText(globalConfigTempPath, globalConfig, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(globalConfigTempPath, globalConfigPath, overwrite: true);

        string jsonPath = Path.Combine(profileDirectory, "sy11a-profile.json");
        string jsonTempPath = jsonPath + ".tmp";
        File.WriteAllText(jsonTempPath, JsonSerializer.Serialize(new ProposalDocument(1, policyVersion), WorkspaceReportWriter.JsonOptions));
        File.Move(jsonTempPath, jsonPath, overwrite: true);

        return profileDirectory;
    }

    // The schema-versioned payload the S3 guard pairs with the draft: one
    // record, two fields. camelCase comes from `WorkspaceReportWriter.JsonOptions`.
    private sealed record ProposalDocument(int SchemaVersion, string PolicyVersion);

    // The writer owns the deterministic order and does not rely on the
    // caller's list order: rules by rule ID, projects by name, then target
    // framework, then language version, then variants by family, and each
    // variant's counts by variant and rule IDs, all ordinal. CSharpFiles is
    // carried through untouched.
    private static CensusReport Sorted(CensusReport report)
    {
        return new(
            [.. report.Rules.OrderBy(static r => r.RuleId, StringComparer.Ordinal)],
            [.. report.Projects
                .OrderBy(static p => p.Name, StringComparer.Ordinal)
                .ThenBy(static p => p.TargetFramework, StringComparer.Ordinal)
                .ThenBy(static p => p.LanguageVersion, StringComparer.Ordinal),
            ],
            report.CSharpFiles,
            [.. report.Variants
                .OrderBy(static v => v.Family, StringComparer.Ordinal)
                .Select(static v => new CensusVariant(
                    v.Family,
                    [.. v.RuleIds.Order(StringComparer.Ordinal)],
                    [.. v.Counts.OrderBy(static c => c.Variant, StringComparer.Ordinal)])),
            ]);
    }
}
