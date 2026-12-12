using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// What CheckPipeline.BuildAndReportAsync needs for one run: the entry file to
// build, the temp root and the targets file, the run info template, either the
// affected selection or the full-mode expected set, and the trust objects.
// BuildProperties (profile mode, #293: gate.json's build.properties, and
// affected mode's two Directory.Solution import switches for a *proj target,
// #499) reaches the build invocation alone as -p:Name=Value pairs — never the
// project-graph reads. The output path and the mutation summary stay with the caller: the
// pipeline computes the final report, the caller writes it.
//
// PolicyResolution is set by profile mode (the inject consumes it from
// BuildRunner via T3 - 0006 step 2); null outside profile mode so 0001 and
// --full callers see no change. InjectFile is profile-mode's path to the
// generated sy11a.inject.props (T3 - 0006 step 2); null outside profile mode.
// InjectGlobalConfigPath is profile-mode's path to the generated
// sy11a.inject.globalconfig (0006 R-060), null outside profile mode so the 0001
// config-file scanner has no own-file to exempt. InjectGlobalConfigHash is the
// SHA-256 (hex) of the exact text the writer wrote to that file (maintainer
// 2026-10-17, plan-step2 Decisions); ConfigFileScanner verifies the file's bytes
// at scan time match the hash before exempting any line. All four null outside
// profile mode.
//
// 0006 step 2 round 11 (ruling 2026-10-17, "findings never stop the build"):
// InjectDemotedMainConfigPath/Hash carry the path + hash of the demoted copy
// of Sy11a.Analyzers.globalconfig and InjectDemotedTestProjectsConfigPath/Hash
// the same for the test-projects file. Both end up under <tempRoot>/inject/
// demoted/, written by InjectFileWriter. InjectPolicy keeps the recorded path
// + hash, ConfigFileScanner and PackageLocation consult it before exempting a
// file from the bypass scan; the producer and the trust check agree on the
// exact bytes they saw. null outside profile mode.
//
// Step 7 R-070: InjectBannedSymbolsCopyPath/Hash carry the workspace's
// BannedSymbols.txt COPY at <tempRoot>/house-rules/BannedSymbols.txt (NOT
// <tempRoot>/policy/ - that directory holds only the verified package
// copies; the file the inject loads through AdditionalFiles; see
// InjectFileWriter.Write). Both are null when the workspace has no
// BannedSymbols.txt (the inject skips the property and the build never sees
// the file). InjectPolicy.WithBannedSymbolsCopy records them so the
// scan-time check (same GetObservedHash mechanism the demoted copies use)
// can verify the copy did not change between the snapshot and the scan;
// a mismatch becomes SY-TRUST.
//
// 0006 step 2 round msbuild (R-002, ruling 2026-10-18): BuildTool + MsBuildPath
// + MsBuildRoot carry the msbuild command line's executable and the
// MSBuild directory CompilerChecks pins the Csc / Csc task assembly
// against. BuildTool defaults to Dotnet for 0001 callers, so the existing
// call sites (CheckCommand, all the BuildRunner.RunAsync(...) overloads
// without BuildTool) compile unchanged. MsBuildPath / MsBuildRoot are null
// for BuildTool.Dotnet; CompilerChecks.CheckAll only consults them when
// BuildTool is MsBuild.
//
// 0006 step 4 plan item 15 (S3e2 wiring): InjectProfileConfigPath/Hash carry
// the path + SHA-256 of the profile overlay. Both null when gate.json names
// no profile - no overlay, no trust entry.
//
// SandboxReadOnlyBinds (decision 0009): the extra paths the sandbox must keep
// visible read-only under its tmpfs mounts - the NuGet config chain (config
// files and local feeds) plus the walked-up build files (AncestorBuildFiles) -
// resolved on the host by the sandbox decision (BuildSandboxStage's
// DecideSandboxAsync, run by BuildSandboxStage.PrepareAsync) and bound
// read-only by BuildSandboxPlan. Entries already visible through a
// writable root (or the packages root) are skipped there. Null until that
// resolution ran; still null on the platforms without sandbox support
// (nothing hides the NuGet chain there) and when the resolution failed (the
// run fails closed with SY-SANDBOX before any build, so no plan is ever
// built from a null chain).
//
// #499: SelectionHash is the SHA-256 (hex) of the affected selection file the
// gate wrote under `<base>/artifacts/sy11a-lint/<run-id>` - request.Target in
// affected mode. It is verified before each build so the selection file the
// build opens is the file this run wrote, never a swapped one. Null outside
// affected mode (--full builds a repository file the gate never wrote).
//
// #1369: InjectFileHash is the SHA-256 (hex) of the sy11a.inject.props bytes
// InjectFileWriter wrote (InjectFile); GateFilesCheck compares it right
// before the build, which imports the file. Null outside profile mode.
//
// SY-LAYOUT (DF-001, operator 2026-10-22): LayoutRoot is the directory the
// tests/-versus-production split is measured from (the directory of the solution
// the run builds; LayoutInputs.RootOf computes it) and ProjectDependents
// the direct dependents of every project in the graph the caller read
// (LayoutInputs.DependentsOf: a normalized full project path to the normalized
// full paths of the projects that reference it). Both null when the caller could
// not supply them - the layout check then measures nothing rather than guessing
// a root.
//
// #1447: Workspace is the profile workspace's full path (`--workspace`), which
// the restore and the build sandboxes (and the graph read under the
// restore's plan) bind read-only and pin (BuildSandboxPlan,
// ProfileWorkspaceBind): the manifest, gate.json and the verdicts a later run
// judges by. Null outside profile mode; every caller names it (no default),
// so no profile caller can drop the bind by leaving it out.
internal sealed record BuildRequest(
    string Target,
    string TempRoot,
    string TargetsPath,
    string RepositoryRoot,
    string? Workspace,
    CheckRunInfo RunInfoTemplate,
    IReadOnlyList<SelectedProject>? SelectedProjects,
    bool SelfPolicy,
    string BuildWorkingDirectory,
    string DotnetPath,
    TrustRoots Trust,
    TrackedFiles TrackedFiles,
    HashSet<string>? ExpectedProjectsForFull,
    PolicyResolution? Policy,
    IReadOnlyDictionary<string, string>? BuildProperties = null,
    string? InjectFile = null,
    string? InjectGlobalConfigPath = null,
    string? InjectGlobalConfigHash = null,
    string? InjectDemotedMainConfigPath = null,
    string? InjectDemotedMainConfigHash = null,
    string? InjectDemotedTestProjectsConfigPath = null,
    string? InjectDemotedTestProjectsConfigHash = null,
    string? InjectBannedSymbolsCopyPath = null,
    string? InjectBannedSymbolsCopyHash = null,
    BuildTool BuildTool = BuildTool.Dotnet,
    string? MsBuildPath = null,
    string? MsBuildRoot = null,
    string? InjectProfileConfigPath = null,
    string? InjectProfileConfigHash = null,
    IReadOnlyList<string>? SandboxReadOnlyBinds = null,
    string? SelectionHash = null,
    string? LayoutRoot = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ProjectDependents = null,
    string? InjectFileHash = null)
{
    // #499: the selection file the build opens must still hold the bytes this
    // run wrote - the restore runs repository code and the selection lives in
    // the writable repository, so a project could rewrite it and drop itself
    // out of the build. A current hash of null (the file is gone or unreadable)
    // never equals SelectionHash, so that case fails closed too. Null outside
    // affected mode (SelectionHash is null there) and null when the bytes still
    // hash to what the gate wrote. The comparison lives here because
    // CheckPipeline sits at its SYA0103 coupling ceiling (case 0003 R-050) and
    // may not name one more type for a two-line check.
    //
    // #601: MSBuild also imports before.<solution file name>.targets and
    // after.<solution file name>.targets from the solution's directory, and
    // the gate never writes either, so one standing there at build time (an
    // unsandboxed restore could drop it) is the same SY-TRUST outcome: the
    // hash covers the selection file alone, and refusing the names is the
    // smaller change than hashing files that must not exist. SDK 10's MSBuild
    // drops the trailing "x" of a .slnx name before it builds the import
    // names (selection.slnx imports before.selection.sln.targets), SDK 9 keeps
    // it (before.selection.slnx.targets), so both spellings are refused. For a
    // .slnf selection MSBuild imports the parent solution's targets from the
    // parent's directory, not from the run directory, so the .slnf name here
    // is a no-op guard kept for symmetry. The check runs before every attempt
    // and again before a retry is considered, so a changed selection is never
    // retried (BuildRetry.ShouldRetry).
    internal ToolProblem? SelectionTrustProblem()
    {
        if (SelectionHash is null)
        {
            return null;
        }

        if (!string.Equals(FileSha256.ComputeOrNull(Target), SelectionHash, StringComparison.OrdinalIgnoreCase))
        {
            return new ToolProblem("SY-TRUST",
                $"the affected selection {Target} changed after the gate wrote it; the build would not build the selected projects");
        }

        string directory = Path.GetDirectoryName(Target)!;
        string name = Path.GetFileName(Target);
        string[] names = name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ? [name, name[..^1]] : [name];
        foreach (string import in names.SelectMany(n => new[] { $"before.{n}.targets", $"after.{n}.targets" }))
        {
            string path = Path.Combine(directory, import);
            if (File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
                return new ToolProblem("SY-TRUST",
                    $"{path} stands next to the affected selection; MSBuild would import it and the gate never writes it");
            }
        }

        return null;
    }

    // #601: the report of a build whose selection changed or gained an
    // imported targets file is not hidden behind the build's own outcome: the
    // SY-TRUST problem joins the reported problems (once), and the run is an
    // exit-2 error. BuildRetry applies it to every report it returns, the first
    // attempt's or the retry's; it lives here because CheckPipeline sits at its
    // SYA0103 coupling ceiling.
    internal CheckReport WithSelectionTrust(CheckReport report)
    {
        if (SelectionTrustProblem() is not { } problem
            || report.Problems.Any(p => p.Id == problem.Id && p.Message == problem.Message))
        {
            return report;
        }

        return report with { Status = CheckStatus.Error, ExitCode = 2, Problems = [.. report.Problems, problem] };
    }
}
