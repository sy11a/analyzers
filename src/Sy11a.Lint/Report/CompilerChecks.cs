using System.Text;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Plan 0001 M7, T72: compiler, Csc task, and ErrorLog checks at the project level.
// Every check produces a SY-BUILDPROP finding (per M4 review 3 stop-gap style: the
// message names what was expected and what the build used), so a project that
// decides to ship its own Csc, its own compiler or move the SARIF file gets the
// same finding id the SY-BUILDPROP stop-gaps already emit.
//
// The audited SDK is taken from the lint-side TrustRoots (NetCoreRoot + SdkVersion),
// the same trust decision the existing SY-BUILDPROP scans make. A TrustRoots that
// has not been resolved (Valid=false) is not a check-time failure here: the caller
// has already turned that into a SY-TRUST report, and this layer just reports the
// Csc task's bytes as they are.
//
// 0006 step 2 round msbuild (R-002, ruling 2026-10-18): with CompilerAuditSource =
// MsBuild, the audited-SDK pin does NOT apply (an msbuild.exe ships its
// own Csc, separate from the .NET SDK the gate's TrustRoots records). The
// Csc / Csc task assembly must instead equal the exact audited paths under
// the resolved MSBuild root (the parent of MSBuild.exe's `Bin\` folder):
// <root>\Bin\Roslyn\csc.exe and
// <root>\Bin\Roslyn\Microsoft.Build.Tasks.CodeAnalysis.dll. The check
// compares the recorded path as written (lexical normalisation only;
// links on the recorded side are never resolved, see NormalizeForCompare),
// refuses any '..' segment, and uses TrustRoots.PathComparison so Linux
// case-sensitivity and Windows case-insensitivity are honoured. The Roslyn
// floor (SY-ROSLYN) is unchanged: the SARIF's tool.driver.version is checked
// regardless of compiler source (the Roslyn floor is gated by an explicit
// report step, not here).
//
// The dotnet branch keeps the 0001 contract byte-for-byte: it compares
// its paths with StringComparison.Ordinal (c31cc26). The msbuild branch
// uses TrustRoots.PathComparison (case-insensitive on Windows, sensitive
// on Linux) so the pinned msbuild paths match regardless of
// how MSBuild reported its own path's casing.
internal static class CompilerChecks
{
    private const string BuildPropRuleId = "SY-BUILDPROP";
    private const string CscTaskName = "Csc";

    // The msbuild pin's file names under the resolved root's Bin\Roslyn
    // directory: the Roslyn deploy MSBuild.exe itself loads the Csc task
    // and the compiler from.
    private const string MsBuildTaskAssemblyFileName = "Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string MsBuildCompilerFileName = "csc.exe";

    // Single empty-string[] shared across the bail-out paths. The
    // collection-expression `[]` here is the IDE0301-preferred form (the
    // IDE0300 / CA1825 family disagrees on every other way to say "empty
    // string array"; the field exists to make one canonical form. RCS1014
    // used to be in this family and is off since #629).
    private static readonly string[] _emptyStringArray = [];

    public static void CheckAll(
        TrustRoots trust,
        BuildEvidence evidence,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        string repositoryRoot,
        string runDir,
        List<ToolProblem> problems,
        CompilerAuditSource auditSource = CompilerAuditSource.Dotnet,
        string? msBuildRoot = null)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(problems);

        if (!trust.Valid)
        {
            return;
        }

        // Fail closed on the msbuild pre-conditions (per-project checks
        // cannot run against a root the resolver could not validate).
        // Per 0006 review: ResolveMsBuildRoot runs exactly once - the
        // second call in the original code was able to silently disagree
        // (a symlink that resolves differently between calls; a null
        // second result would have made the per-project checks fall open
        // because the bail-out had been skipped). The shared value here
        // is the only one the rest of the method ever sees.
        string? resolvedMsBuildRoot = ResolveMsBuildRootForChecks(auditSource, msBuildRoot, problems);
        if (auditSource is CompilerAuditSource.MsBuild && resolvedMsBuildRoot is null)
        {
            return;
        }

        (string? expectedTaskAssembly, string[] expectedCompilerPaths, string? expectedCompilerDll, string? expectedDotnet) =
            ComputeExpectedPaths(trust, auditSource);

        if (auditSource is CompilerAuditSource.Dotnet
            && expectedTaskAssembly is null
            && expectedCompilerPaths.Length is 0
            && expectedDotnet is null)
        {
            // The dotnet branch's pre-condition failures (a null NetCoreRoot
            // or SDK version) bail out cleanly: the upstream trust layer
            // already reports them. The MsBuild branch is handled above
            // (fail-closed tool problem, no silent return).
            return;
        }

        CheckProjects(projects, evidence, groups, repositoryRoot, runDir, auditSource, msBuildRoot,
            expectedTaskAssembly, expectedCompilerPaths, expectedCompilerDll, expectedDotnet, resolvedMsBuildRoot);
    }

    // The msbuild pre-condition pass: a null/empty recorded root or one
    // ResolveMsBuildRoot cannot normalise becomes a single SY-WORKSPACE
    // tool problem per run, and the method returns null so the caller can
    // short-circuit without relying on the per-project checks. Extracted so
    // the public CheckAll stays under the MA0051 cap.
    private static string? ResolveMsBuildRootForChecks(CompilerAuditSource auditSource, string? msBuildRoot, List<ToolProblem> problems)
    {
        if (auditSource is not CompilerAuditSource.MsBuild)
        {
            return null;
        }

        if (string.IsNullOrEmpty(msBuildRoot))
        {
            problems.Add(new ToolProblem(
                "SY-WORKSPACE",
                "msbuild build resolved no MSBuild root; the build.tool 'msbuild' path ran but the compiler trust pin has nothing to compare against"));
            return null;
        }

        // Per #841: the untrusted-spelling refusal in ResolveMsBuildRoot
        // would surface as a bare "unresolvable" below; name the actual
        // spelling so the operator sees what was refused. The check runs
        // before the resolve: a refused root never gets a wasted walk.
        if (PathHelper.TryFindUntrustedSpelling(msBuildRoot, out UntrustedSpelling reason))
        {
            problems.Add(new ToolProblem(
                "SY-WORKSPACE",
                $"the MSBuild root '{msBuildRoot}' {PathHelper.DescribeUntrustedSpelling(reason)}; the compiler trust pin has nothing to compare against"));
            return null;
        }

        string? resolved = ResolveMsBuildRoot(msBuildRoot);
        if (resolved is null)
        {
            problems.Add(new ToolProblem(
                "SY-WORKSPACE",
                $"msbuild build resolved an unresolvable MSBuild root '{msBuildRoot}'; the compiler trust pin has nothing to compare against"));
        }

        return resolved;
    }

    // The per-project check loop: each project gets the task-assembly,
    // compiler, and ErrorLog checks; the run-level fail-closed tool problem
    // has already happened in CheckAll above when applicable. Extracted so
    // the public entry point stays under the MA0051 60-line cap.
    private static void CheckProjects(
        IReadOnlyList<CompiledProject> projects,
        BuildEvidence evidence,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        string repositoryRoot,
        string runDir,
        CompilerAuditSource auditSource,
        string? msBuildRoot,
        string? expectedTaskAssembly,
        string[] expectedCompilerPaths,
        string? expectedCompilerDll,
        string? expectedDotnet,
        string? resolvedMsBuildRoot)
    {
        Dictionary<(string Path, string TargetFramework), BuildEvidenceProject> entriesByProject =
            IndexEvidenceProjects(evidence);

        HashSet<string> sarifPaths = [with(StringComparer.Ordinal)];

        foreach (CompiledProject project in projects)
        {
            if (project.ProjectPath is null)
            {
                continue;
            }

            (string Path, string TargetFramework) key = (project.ProjectPath, project.TargetFramework);
            if (!entriesByProject.TryGetValue(key, out BuildEvidenceProject? entry))
            {
                continue;
            }

            BuildEvidenceTask? csc = FindCscTask(entry);
            if (csc is null)
            {
                continue;
            }

            // The dotnet branch keeps the 0001 contract byte-for-byte
            // (StringComparison.Ordinal, c31cc26); the msbuild branch
            // uses TrustRoots.PathComparison so case-insensitive Windows
            // and case-sensitive Linux both match MSBuild's own path
            // reporting: the exact-pin equality for the msbuild pin,
            // the PathsEqual helper for the dotnet branch.
            StringComparison pathComparison = auditSource is CompilerAuditSource.MsBuild
                ? TrustRoots.PathComparison
                : StringComparison.Ordinal;

            CheckTaskAssembly(project, csc, expectedTaskAssembly, groups, repositoryRoot, pathComparison, resolvedMsBuildRoot, auditSource);
            CheckCompiler(project, csc, expectedCompilerPaths, expectedCompilerDll, expectedDotnet, groups, repositoryRoot, msBuildRoot, auditSource, pathComparison, resolvedMsBuildRoot);
            CheckErrorLog(project, sarifPaths, groups, repositoryRoot, runDir);
        }
    }

    private static (string? ExpectedTaskAssembly, string[] ExpectedCompilerPaths, string? ExpectedCompilerDll, string? ExpectedDotnet)
        ComputeExpectedPaths(TrustRoots trust, CompilerAuditSource auditSource)
    {
        if (auditSource is CompilerAuditSource.MsBuild)
        {
            // msbuild ships its own Csc task assembly and compiler; the
            // check is the exact pin <root>/Bin/Roslyn/{csc.exe,
            // Microsoft.Build.Tasks.CodeAnalysis.dll}, computed from the
            // resolved root in the per-project checks
            // (ExpectedMsBuildRoslynPath), not from the SDK paths below.
            return (null, _emptyStringArray, null, null);
        }

        string netCoreRoot = trust.NetCoreRoot;
        string sdkVersion = trust.SdkVersion ?? string.Empty;
        if (string.IsNullOrEmpty(netCoreRoot) || string.IsNullOrEmpty(sdkVersion))
        {
            return (null, _emptyStringArray, null, null);
        }

        string expectedTaskAssembly = Path.GetFullPath(Path.Combine(
            netCoreRoot, "sdk", sdkVersion, "Roslyn", "Microsoft.Build.Tasks.CodeAnalysis.dll"));
        string expectedCompilerPath = Path.GetFullPath(Path.Combine(
            netCoreRoot, "sdk", sdkVersion, "Roslyn", "bincore", "csc"));
        string expectedCompilerDll = expectedCompilerPath + ".dll";
        string expectedDotnet = Path.GetFullPath(Path.Combine(netCoreRoot, "dotnet"));
        return (expectedTaskAssembly, [expectedCompilerPath], expectedCompilerDll, expectedDotnet);
    }

    // The resolved MSBuild root, on its real (symlink-stripped) form,
    // with a trailing separator: the exact-pin paths
    // (ExpectedMsBuildRoslynPath) append `Bin`, `Roslyn` and the file
    // name to this root, and the trailing separator keeps the
    // concatenation unambiguous against a sibling directory (`MSBuild`
    // vs `MSBuild17`).
    private static string? ResolveMsBuildRoot(string? msBuildRoot)
    {
        if (string.IsNullOrEmpty(msBuildRoot))
        {
            return null;
        }

        // #873: the same resolved-path spelling re-check as the other trust checks
        // (ResolvedPlain also refuses the raw spelling the caller already refused with
        // its reason, as a defence).
        if (TrustRoots.ResolvedPlain(msBuildRoot) is not { } resolved)
        {
            return null;
        }

        return resolved.EndsWith('/', StringComparison.Ordinal) ? resolved : resolved + "/";
    }

    // The exact audited path under the resolved MSBuild root:
    // <root>/Bin/Roslyn/<fileName>. The root arrives with forward
    // slashes and one trailing separator on every OS (ResolveMsBuildRoot
    // returns ResolveFinal's result, whose walk joins with '/'; a `\`
    // inside a name stays on Unix, #841). Path.Combine appends the
    // segments with the OS separator, and the fold turns the result back
    // into forward slashes on Windows only (a `\` stays on Unix), so the
    // equality against NormalizeForCompare's recorded form is
    // separator-clean.
    private static string ExpectedMsBuildRoslynPath(string resolvedMsBuildRoot, string fileName)
        => PathHelper.FoldSeparatorsOnWindows(Path.Combine(resolvedMsBuildRoot, "Bin", "Roslyn", fileName));

    private static Dictionary<(string Path, string TargetFramework), BuildEvidenceProject> IndexEvidenceProjects(
        BuildEvidence evidence)
    {
        Dictionary<(string Path, string TargetFramework), BuildEvidenceProject> map = [];
        foreach (BuildEvidenceProject entry in evidence.Projects)
        {
            map[(entry.ProjectPath, entry.TargetFramework)] = entry;
        }

        return map;
    }

    private static BuildEvidenceTask? FindCscTask(BuildEvidenceProject entry)
    {
        foreach (BuildEvidenceTask task in entry.Tasks)
        {
            if (string.Equals(task.TaskName, CscTaskName, StringComparison.OrdinalIgnoreCase))
            {
                return task;
            }
        }

        return null;
    }

    private static void CheckTaskAssembly(CompiledProject project, BuildEvidenceTask csc,
        string? expectedTaskAssembly, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        string repositoryRoot, StringComparison pathComparison,
        string? resolvedMsBuildRoot, CompilerAuditSource auditSource)
    {
        if (auditSource is CompilerAuditSource.MsBuild)
        {
            if (resolvedMsBuildRoot is null)
            {
                return;
            }

            // msbuild: the recorded task assembly must be exactly
            // <root>/Bin/Roslyn/Microsoft.Build.Tasks.CodeAnalysis.dll
            // under the resolved MSBuild root. Any other path (outside
            // the root, a sibling tree, elsewhere under the root) is a
            // SY-BUILDPROP finding. The comparison is an equality on the
            // lexically normalised recorded path (never link-resolved:
            // see NormalizeForCompare) with TrustRoots.PathComparison
            // (case-insensitive on Windows, case-sensitive on Linux) per
            // the 0006 step 2 ruling; the dotnet branch below keeps the
            // 0001 StringComparison.Ordinal contract. A null/empty
            // recorded path, or one with a '..' segment, is treated as a
            // mismatch (NormalizeForCompare returns empty for such a
            // path), so the Emit still fires. The normalisation is
            // purely lexical and never touches the file system: empty
            // input stays empty and fails the equality (an unreadable
            // path is not a case here; only a link-resolving check could
            // have one).
            string normalizedRecorded = NormalizeForCompare(csc.TaskAssemblyLocation);
            if (!string.IsNullOrEmpty(normalizedRecorded)
                && string.Equals(normalizedRecorded,
                    ExpectedMsBuildRoslynPath(resolvedMsBuildRoot, MsBuildTaskAssemblyFileName), pathComparison))
            {
                return;
            }

            // Per #841: the recorded task assembly may have been refused by
            // the comparison above for its spelling (a `..` segment, a `\`
            // on Unix); the note names that reason after the fixed text.
            Emit(project,
                $"Csc task assembly should be under MSBuild root '{resolvedMsBuildRoot.TrimEnd('/')}'; the build loaded '{UntrustedSpellingNote.Neutralise(csc.TaskAssemblyLocation)}'"
                + UntrustedSpellingNote.For([csc.TaskAssemblyLocation], fileName: null),
                groups, repositoryRoot);
            return;
        }

        if (string.IsNullOrEmpty(expectedTaskAssembly))
        {
            return;
        }

        if (PathsEqual(csc.TaskAssemblyLocation, expectedTaskAssembly, pathComparison))
        {
            return;
        }

        // Per #841: same as the msbuild branch above - a refused spelling
        // names its reason after the fixed text.
        Emit(project,
            $"Csc task assembly should be '{expectedTaskAssembly}' (the SDK under the audited NetCoreRoot); the build loaded '{UntrustedSpellingNote.Neutralise(csc.TaskAssemblyLocation)}'"
            + UntrustedSpellingNote.For([csc.TaskAssemblyLocation], fileName: null),
            groups, repositoryRoot);
    }

    private static void CheckCompiler(CompiledProject project, BuildEvidenceTask csc,
        string[] expectedCompilerPaths, string? expectedCompilerDll, string? expectedDotnet,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, string repositoryRoot,
        string? msBuildRoot, CompilerAuditSource auditSource, StringComparison pathComparison,
        string? resolvedMsBuildRoot)
    {
        string? commandLine = csc.CommandLine;
        if (string.IsNullOrEmpty(commandLine))
        {
            Emit(project,
                "Csc has no command line; the lint cannot verify which compiler the build used",
                groups, repositoryRoot);
            return;
        }

        string[] tokens = TokenizeCommandLine(commandLine);
        if (tokens.Length is 0)
        {
            Emit(project,
                "Csc has no command line; the lint cannot verify which compiler the build used",
                groups, repositoryRoot);
            return;
        }

        if (IsAuditedCompilerInvocation(tokens, expectedCompilerPaths, expectedCompilerDll, expectedDotnet, pathComparison, resolvedMsBuildRoot, auditSource))
        {
            return;
        }

        string firstDisplay = string.IsNullOrEmpty(tokens[0]) ? "(empty)" : tokens[0];
        string expectedDisplay = FormatExpectedDisplay(auditSource, expectedCompilerPaths, expectedDotnet, msBuildRoot);
        // Per #841: the first token is the recorded path this finding is
        // about; append its untrusted spelling's reason (if any) after the
        // byte-identical 0001/0006 message text.
        Emit(project, ExpectedCompilerMessage(auditSource, UntrustedSpellingNote.Neutralise(firstDisplay), expectedDisplay)
            + UntrustedSpellingNote.For([firstDisplay], fileName: null), groups, repositoryRoot);
    }

    private static string FormatExpectedDisplay(CompilerAuditSource auditSource, string[] expectedCompilerPaths, string? expectedDotnet, string? msBuildRoot)
    {
        return auditSource is CompilerAuditSource.MsBuild
            ? $"a path under MSBuild root '{msBuildRoot}'"
            : $"'{expectedCompilerPaths[0]}', '{expectedCompilerPaths[0]}.exe', or '{expectedDotnet} exec <csc.dll>'";
    }

    // The dotnet message MUST be byte-identical to the 0001 master (the
    // compilerChecks tests pin "not invoked from the audited SDK"). The
    // msbuild branch uses its own wording (the msbuild tests pin "Csc was
    // not invoked", a prefix both messages share). MSBuild's audited
    // thing is the resolved MSBuild root, not the SDK's Roslyn, so the
    // wording names that root.
    private static string ExpectedCompilerMessage(CompilerAuditSource auditSource, string firstDisplay, string expectedDisplay)
    {
        return auditSource is CompilerAuditSource.MsBuild
            ? $"Csc was not invoked from the audited compiler; the first token is '{firstDisplay}', expected {expectedDisplay}"
            : $"Csc was not invoked from the audited SDK's Roslyn; the first token is '{firstDisplay}', expected {expectedDisplay}";
    }

    private static bool IsAuditedCompilerInvocation(string[] tokens, string[] expectedCompilerPaths, string? expectedCompilerDll, string? expectedDotnet, StringComparison pathComparison,
        string? resolvedMsBuildRoot, CompilerAuditSource auditSource)
    {
        string first = tokens[0];

        if (auditSource is CompilerAuditSource.MsBuild)
        {
            if (resolvedMsBuildRoot is null)
            {
                return false;
            }

            // msbuild: the first token must be exactly the resolved
            // root's <root>/Bin/Roslyn/csc.exe. Anything else (a sibling
            // tree, another path under the root) is not the audited
            // compiler.
            string normalizedFirst = NormalizeForCompare(first);
            return !string.IsNullOrEmpty(normalizedFirst)
                && string.Equals(normalizedFirst,
                    ExpectedMsBuildRoslynPath(resolvedMsBuildRoot, MsBuildCompilerFileName), pathComparison);
        }

        return IsAuditedDotnetInvocation(first, tokens, expectedCompilerPaths, expectedCompilerDll, expectedDotnet, pathComparison);
    }

    // dotnet: the only allowed invocation is `dotnet exec <csc.dll>` or
    // `csc` / `csc.exe` directly. Other first-token / second-token
    // combinations are a SY-BUILDPROP finding. The compiler path
    // (expectedCompilerPaths, no extension) and the compiler DLL
    // (expectedCompilerDll, with `.dll`) are kept as separate values
    // matched exactly as in c31cc26: `csc.dll` is not accepted as the
    // first token (that path is only what `dotnet exec` runs), and
    // `csc` is not accepted as tokens[2] in `dotnet exec`. Extracted
    // so IsAuditedCompilerInvocation stays under the MA0051 cap and
    // the two branches read independently.
    private static bool IsAuditedDotnetInvocation(string first, string[] tokens, string[] expectedCompilerPaths, string? expectedCompilerDll, string? expectedDotnet, StringComparison pathComparison)
    {
        foreach (string expected in expectedCompilerPaths)
        {
            if (string.IsNullOrEmpty(expected))
            {
                continue;
            }

            if (PathsEqual(first, expected, pathComparison) || PathsEqual(first, expected + ".exe", pathComparison))
            {
                return true;
            }
        }

        if (expectedDotnet is null || expectedCompilerDll is null || tokens.Length < 3)
        {
            return false;
        }

        if (!PathsEqual(first, expectedDotnet, pathComparison) && !PathsEqual(first, expectedDotnet + ".exe", pathComparison))
        {
            return false;
        }

        if (!string.Equals(tokens[1], "exec", StringComparison.Ordinal))
        {
            return false;
        }

        return PathsEqual(tokens[2], expectedCompilerDll, pathComparison);
    }

    // The lexical form of a recorded path for the exact-pin equality.
    // The expected side needs no such care: the pins
    // (ExpectedMsBuildRoslynPath) are built from the MSBuild root as
    // ResolveMsBuildRoot returned it (the trusted side). The recorded
    // path is compared as written: it is only folded lexically (an
    // untrusted-spelling refusal stays - PathHelper.TryFindUntrustedSpelling,
    // which refuses a '.'/'..' segment and, on Unix, a `\` that is not a
    // separator there - then GetFullPath; `\` folded only on Windows);
    // links on it are never resolved. Resolving the recorded path
    // (PathHelper.ResolveFinal) would read the file system at scan time,
    // so a link that pointed at a fake compiler during the build but was
    // re-pointed into <root>\Bin\Roslyn after CoreCompile would pass the
    // exact pin. The normalisation never touches the file system: empty
    // input stays empty and fails the equality; GetFullPath only throws
    // on malformed input, and every throw fails closed to empty.
    //
    // A relative recorded path must fail closed too. GetFullPath resolves
    // a relative path against the lint process's current working
    // directory, and the build's recorded path was absolute at recording
    // time (MSBuild's %(FullPath)). A relative value reaching this method
    // is either consumer-controlled (a string that looks like a path but
    // was never absolute) or a string that has lost its drive / leading
    // slash through some upstream truncation. Letting GetFullPath turn
    // it into a CWD-anchored absolute path would let a non-audited
    // compiler pass the exact pin whenever the lint's CWD happened to
    // sit under the audited root - a result the lint never named itself.
    // The exact-pin equality is only meaningful for paths the build
    // itself reported as absolute, so anything else is an empty result.
    private static string NormalizeForCompare(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                return string.Empty;
            }

            if (PathHelper.HasUntrustedSpelling(path))
            {
                return string.Empty;
            }

            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (ArgumentException) { return string.Empty; }
        catch (PathTooLongException) { return string.Empty; }
        catch (NotSupportedException) { return string.Empty; }
        catch (System.Security.SecurityException) { return string.Empty; }
    }

    // The lint writes the SARIF into the run directory (one new GUID per evaluation,
    // written by the targets file before CoreCompile): any other location is rejected.
    // The Csc input may carry a trailing `,version=2.1` after the path; that is the
    // ErrorLog syntax Csc accepts, and the path portion (before the comma) is what
    // SarifPathOf records.
    private static void CheckErrorLog(CompiledProject project, HashSet<string> sarifPaths,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        string repositoryRoot, string runDir)
    {
        if (string.IsNullOrEmpty(project.SarifPath))
        {
            Emit(project, "Csc ran without an ErrorLog", groups, repositoryRoot);
            return;
        }

        if (!sarifPaths.Add(project.SarifPath))
        {
            Emit(project,
                $"two compiled projects share the same ErrorLog '{project.SarifPath}'; only one SARIF per project is allowed",
                groups, repositoryRoot);
            return;
        }

        if (IsErrorLogInRunDirectory(project.SarifPath, runDir))
        {
            return;
        }

        Emit(project,
            $"Csc's ErrorLog was '{project.SarifPath}', expected a file named '<guid>.sarif' directly in the run directory '{runDir}'",
            groups, repositoryRoot);
    }

    private static bool IsErrorLogInRunDirectory(string sarifPath, string runDir)
    {
        if (string.IsNullOrEmpty(sarifPath) || string.IsNullOrEmpty(runDir))
        {
            return false;
        }

        if (!PathsEqual(Path.GetDirectoryName(sarifPath), runDir, StringComparison.Ordinal))
        {
            return false;
        }

        string fileName = Path.GetFileName(sarifPath);
        if (!fileName.EndsWith(".sarif", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string stem = fileName[..^6];
        if (stem.Length is 0)
        {
            return false;
        }

        return Guid.TryParseExact(stem, "D", out _);
    }

    private static void Emit(CompiledProject project, string message,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, string repositoryRoot)
    {
        string path = project.ProjectPath ?? project.ProjectName;
        BypassScanner.AddFinding(groups, BuildPropRuleId, message, repositoryRoot, path, 1, 1, project);
    }

    // Compares two paths for equality (full path, no suffix match). The
    // checked candidate may be absolute or relative; both sides are
    // normalised to absolute form first (`\` folded into `/` on Windows
    // only). A candidate like
    // `/evil/usr/lib64/dotnet/sdk/<v>/Roslyn/bincore/csc.dll` does not
    // match the audited SDK's
    // `<netCoreRoot>/sdk/<v>/Roslyn/bincore/csc.dll` unless it really is
    // the same full path. The
    // StringComparison is passed in by the caller so the msbuild
    // branch (the Csc / Csc task assembly pin) uses
    // TrustRoots.PathComparison (case-insensitive on Windows and
    // case-sensitive on Linux) per the 0006 step 2 ruling, while the
    // dotnet branch keeps the strict StringComparison.Ordinal
    // comparison the 0001 tests pin and the run-directory check
    // (IsErrorLogInRunDirectory) keeps the same Ordinal rule.
    private static bool PathsEqual(string? candidate, string? expected, StringComparison pathComparison)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(expected))
        {
            return false;
        }

        // Per #841: the candidate is a path the build recorded; a raw
        // spelling with a `.`/`..` segment or - on Unix - a `\` never
        // matches. On Unix a backslash is an ordinary file-name character,
        // never a separator, so `/x/packages\id\X.dll` names a different
        // file than the trusted `/x/packages/id/X.dll`; normalising the one
        // into the other would equate them. The expected side is the
        // gate's own pin and needs no such refusal.
        if (PathHelper.HasUntrustedSpelling(candidate))
        {
            return false;
        }

        string? normalizedCandidate = FullPathForCompare(candidate);
        if (normalizedCandidate is null)
        {
            return false;
        }

        string? normalizedExpected = FullPathForCompare(expected);
        if (normalizedExpected is null)
        {
            return false;
        }

        return string.Equals(normalizedCandidate, normalizedExpected, pathComparison);
    }

    // The full path for the equality above, with the `\` -> `/` fold on
    // Windows only: there both are separators, while on Unix a backslash
    // is part of a file name and the full path compares as it is (#841).
    // Malformed input fails closed to null.
    private static string? FullPathForCompare(string path)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? Path.GetFullPath(path).Replace('\\', '/')
                : Path.GetFullPath(path);
        }
        catch (ArgumentException) { return null; }
        catch (PathTooLongException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (System.Security.SecurityException) { return null; }
    }

    // Tokenize the command line the way MSBuild does for tasks called with
    // TaskCommandLineEventArgs: double-quoted strings stay one token, whitespace
    // separates tokens, empty tokens are dropped. `internal` so the profile
    // verdict pass (case 0006 step 7 T2, ProfileCompilations) can reuse it
    // instead of copying the same quoting rules.
    internal static string[] TokenizeCommandLine(string commandLine)
    {
        List<string> tokens = [];
        StringBuilder current = new();
        bool inQuotes = false;
        bool tokenStarted = false;

        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    inQuotes = false;
                    tokenStarted = true;
                    continue;
                }

                _ = current.Append(c);
                tokenStarted = true;
                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
                tokenStarted = true;
                continue;
            }

            if (c is ' ' or '\t')
            {
                if (tokenStarted)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }

                continue;
            }

            _ = current.Append(c);
            tokenStarted = true;
        }

        if (tokenStarted)
        {
            tokens.Add(current.ToString());
        }

        return [.. tokens];
    }
}
