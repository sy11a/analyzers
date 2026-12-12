using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Variants;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Cli.Profile;

// The census (R-030, plan-step3 K1+K2): run the full analysis once over
// the whole repository through the shared prologue
// (`Sy11a.Gate.Workspace.WorkspaceAction`, the census command's action is
// `Sy11a.Lint.Cli.CensusAction`) and the shared build step
// (`ProfileBuild`, mode "census"), then write
// <ws>/census/<yyyy-MM-dd>.json with the count of findings per rule, the
// count of files with findings per rule, each project's language version,
// the count of C# files in the repository, and the per-variant counts of
// every variant family the counters cover. The census is not a gate: a
// clean run exits 0. The file holds counts, rule IDs, variant ids and
// project names only - no finding path, no message text, no symbol name
// is ever copied into it (R-030), so a copy of it reveals nothing beyond
// project names. The census also writes the advisory draft profile
// (<date>-profile/profile.globalconfig + sy11a-profile.json, R-033) that
// the operator copies into the profile repository and approves there
// (R-041); it changes no gate on its own.
//
// This type holds the census's own steps: the post-build body the census
// command runs inside the temp root's lifetime (K1) and the writers below
// it. The command itself is `CensusAction` (the CLI layer), because it
// reads the workspace from the command line.
internal static class ProfileCensus
{
    // The census's post-build body, called by the census command inside
    // the temp-root lifetime (K1).
    // The problems-win rule, the no-evidence fail-closed, the compilations,
    // and the day-keyed census write happen here.
    internal static async Task<int> RunCensusWithBuiltAsync(
        string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, TimeProvider clock,
        ProfileBuildOutcome.Built built, CancellationToken ct)
    {
        string baseSha = built.Change.BaseSha;

        // The problems-win rule, as in every profile run: a tool failure or
        // any problem in the pipeline's report means the counts would be
        // incomplete, so the report's problems become the census's error
        // report and the run exits 2.
        if (built.Report.ExitCode == CheckExitCodes.ToolFailure || built.Report.Problems.Count > 0)
        {
            List<ProfileProblem> reportProblems = [.. built.Report.Problems.Select(static p => new ProfileProblem(p.Id, p.Message))];
            return ProfileErrorReport.Census.WriteErrorReport(workspaceFullPath, baseRef, baseSha, toolVersion, reportProblems);
        }

        // No evidence means the build logger recorded nothing to count from;
        // that is not an empty census but an internal failure - fail closed.
        if (built.Evidence is null)
        {
            return ProfileErrorReport.Census.WriteErrorReport(workspaceFullPath, baseRef, baseSha, toolVersion,
                [new ProfileProblem("SY-INTERNAL", "the build recorded no evidence; the census cannot be computed")]);
        }

        // The syntax-only compilations the census counts from: the per-project
        // language versions come from the Csc command lines and the counters
        // read trees, so no metadata reference is created (#494 item 2). A
        // problem here (the evidence translation's SY-EVIDENCE) means the
        // evidence is unusable, so some projects would be missing from the
        // census - fail closed.
        List<ProfileProblem> problems = [];
        VerdictCompilations compilations = await ProfileCompilations.BuildSyntaxOnlyAsync(built.Evidence, settings.Repository, problems, ct).ConfigureAwait(false);
        if (problems.Count > 0)
        {
            return ProfileErrorReport.Census.WriteErrorReport(workspaceFullPath, baseRef, baseSha, toolVersion, problems);
        }

        return await WriteCensusAsync(workspaceFullPath, built.Report, compilations, settings.Repository, clock, ct).ConfigureAwait(false);
    }

    // Build the census from the report and the per-project compilations
    // and write it. The variant counts and the C# file count both read
    // the same deduplicated tree list (K2), so this method composes the
    // two halves and hands the result to the writer. The census also
    // writes the advisory draft profile (<date>-profile/profile.globalconfig
    // + sy11a-profile.json, R-033) that the operator copies into the
    // profile repository and approves there (R-041); it changes no gate
    // on its own.
    private static async Task<int> WriteCensusAsync(
        string workspaceFullPath,
        CheckReport report, VerdictCompilations compilations, string repository, TimeProvider clock, CancellationToken ct)
    {
        VariantCensusResult variants = VariantCensus.Count(compilations.All, repository, ct);

        CensusReport census = new(
            CensusRules(report),
            CensusProjects(compilations),
            variants.CSharpFiles,
            CensusVariants(variants.Families));

        // The census is not a gate: write the day's file, name it on
        // stdout, and exit 0 regardless of what the findings were.
        DateOnly date = CensusDate(clock);
        string censusFileName = WorkspaceCensusWriter.CensusFileName(date);

        // K4: the draft profile shares the day's date so the two folders
        // sit next to each other; the commit anchors the draft in the
        // repository history and the engine version is what gate.json's
        // engine.version must match (R-031/R-033, review
        // 2026-10-19). `rev-parse HEAD` is the only git call; failure is
        // a tool failure the census surfaces through git's own error.
        // Both the git call and the render run BEFORE any write so a
        // half-written folder cannot stay on disk when either fails.
        string commit = (await GitChanges.RunGitAsync(repository, ["rev-parse", "HEAD"], hint: string.Empty, tempIndex: null, ct).ConfigureAwait(false)).Trim();
        string engineVersion = WorkspaceEngine.VersionOf(typeof(ProfileCensus).Assembly);
        string draft = CensusProposal.Render(
            census, RuleKinds.Embedded, VariantOptions.Embedded, HousePolicy.Embedded, censusFileName, commit, engineVersion);

        // The stdout lines name the command line that ran the census
        // ("sy11a-lint check --census", #1229), as its error reports do.
        // #1447: nothing goes into a workspace that is no longer the one
        // the run's sandboxes pinned (WorkspacePinRecord).
        if (WorkspacePinRecord.MovedRefusal(workspaceFullPath) is { } moved)
        {
            await Console.Error.WriteLineAsync($"{ProfileReportWriter.CensusTool.Name}: SY-SANDBOX: {moved}", CancellationToken.None).ConfigureAwait(false);
            return CheckExitCodes.ToolFailure;
        }

        string path = WorkspaceCensusWriter.Write(workspaceFullPath, census, date);
        Console.WriteLine($"{ProfileReportWriter.CensusTool.Name}: {path}");
        string profileDirectory = WorkspaceCensusWriter.WriteProposal(workspaceFullPath, date, draft, engineVersion);
        Console.WriteLine($"{ProfileReportWriter.CensusTool.Name}: draft profile: {profileDirectory}");
        return CheckExitCodes.Clean;
    }

    // The day the census files are named after: the UTC day, as the report
    // stamps are, so two runs on one machine never disagree about the day
    // with a report written at the same moment, and the clock is the
    // caller's to set (K1 minor 3, #494).
    internal static DateOnly CensusDate(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    }

    // Per-rule counts (R-030): the rule's finding count and the count of
    // distinct files (ordinal) its findings sit in; a finding without a
    // location is not a file. Only the rule ID and
    // the two counts survive the grouping; the writer sorts the rows.
    private static IReadOnlyList<CensusRule> CensusRules(CheckReport report)
    {
        return [.. report.Findings
            .GroupBy(static f => f.RuleId, StringComparer.Ordinal)
            .Select(static g => new CensusRule(
                g.Key,
                g.Count(),
                g.Select(static f => f.Path).Where(static p => p.Length > 0).Distinct(StringComparer.Ordinal).Count())),
            ];
    }

    // Per-project rows (R-030): project name, target framework and the
    // effective C# language version of each compilation the evidence
    // translation built (VerdictCompilations.LanguageVersions, read from the
    // Csc command line and already sorted by project then framework).
    private static IReadOnlyList<CensusProject> CensusProjects(VerdictCompilations compilations)
    {
        return [.. compilations.LanguageVersions()
            .Select(static v => new CensusProject(v.Project, v.TargetFramework, v.LanguageVersion)),
            ];
    }

    // The variant counts and the C# file count both live in `VariantCensus`
    // (Sy11a.Gate.Variants) so this layer never names `Compilation` or
    // `SyntaxTree` - the profile rule says profile code is Roslyn-free.
    // `VerdictCompilations.BuildAsync` and `VariantCensus.Count` are the
    // two calls into the shared gate; both are Roslyn-free by
    // construction (see ProfileCompilations.cs). `VariantCensus.Count`
    // takes the lint's `compilations.All` (a `IReadOnlyList<Compilation>`)
    // and returns its own `VariantCensusResult`; the conversion to the
    // gate's `CensusVariant` lives here so the variant layer does not
    // depend on the gate's workspace types.
    private static IReadOnlyList<CensusVariant> CensusVariants(IReadOnlyList<VariantFamilyCount> families)
    {
        return [.. families
            .Select(static f => new CensusVariant(
                f.Family,
                f.RuleIds,
                [.. f.Counts.Select(static c => new CensusVariantCount(c.Key, c.Value))])),
            ];
    }
}