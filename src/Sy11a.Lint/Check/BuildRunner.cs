using Sy11a.Gate;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Check;

// The child build invocation (#294, R-020, 0006 step 2 round msbuild).
// dotnet and msbuild share the same argument shape (target, -noAutoResponse,
// -nodeReuse:false, -nologo, the -p: lint properties, build.properties, the
// -p:Sy11aInjectFile= inject switch), and BuildProcess wraps whichever
// binary is on the command line. Three differences:
//
//   - dotnet: the command line starts with `build` (the dotnet verb) and
//     loads `Sy11a.Gate.BuildLogger` as an MSBuild logger that emits the
//     build-evidence.json record. `--no-incremental` is a dotnet-build-only
//     option; msbuild has no `--no-incremental` switch.
//   - msbuild: the command line does NOT start with `build` (msbuild has no
//     verb); the logger slot is replaced by a gate-owned binlog
//     (`-bl:<runDir>/msbuild-<guid>.binlog`); and the no-incremental intent is
//     expressed as `-t:Rebuild` plus `-restore` (dotnet build restores
//     implicitly; msbuild `-t:Rebuild` does not). The binlog path is
//     created here as a fresh per-run file under the run directory and
//     stays there: the binlog replay seam (MsbuildEvidence.ReplayAsync, in
//     this file's namespace) reads it before the run directory is wiped
//     by the caller (WorkspaceTempRoot.Delete or
//     CheckCommand.DeleteTempRoot). The binlog is fresh per run (a new
//     GUID is allocated here) and the runner refuses with exit 2 if the
//     path already exists.
//
// Decision 0009 (the build sandbox): for dotnet the restore runs first, as
// its own RestoreAsync invocation (sandboxed on Linux), and the build then
// runs --no-restore - optionally under the bubblewrap sandbox. msbuild keeps
// -restore on the build itself and never runs sandboxed (msbuild.exe is
// Windows-only, so it never meets the Linux sandbox; the full RunAsync
// refuses a sandbox for it).
//
// In both cases the BuildProcess child invocation carries the same
// MSBUILDLOGTASKINPUTS=1 environment variable so MSBuild records task
// inputs into the binlog (and into the logger record on dotnet).
//
// The BUILD invocation carries one more variable, N13 item 6 (decision
// 0009's #1043 follow-up): NUGET_HTTP_CACHE_PATH names the build's own
// per-run NuGet http-cache directory, an EMPTY directory inside the run's
// temp directory that this runner creates before the child starts. The
// build's NuGet writes its http-cache (the vulnerability index it
// refreshes) where the variable names it, so the build reads and writes
// the run's own cache and never the real $HOME's - and the build sandbox
// needs no per-run cover of the warm cache any more (the build plan
// mounts none). The build of a run therefore downloads the cache's
// entries into the run's directory (the run's directory is reset between
// the two build attempts, so the retry downloads them again); the
// directory dies with the run. The RESTORE invocation carries no such
// variable: it keeps its own shape, the warm cache's per-run cover
// (RestoreHomeBinds' decision).
//
// The binlog path is the single handoff the replay project plugs into:
// Sy11a.Gate.MsbuildEvidence.Replayer reads the binlog and produces the same
// `build-evidence.json` record the dotnet logger writes today. The pipeline
// reaches the replay through MsbuildEvidence.ReplayAsync, the thin adapter in
// this namespace, and the binlog is deleted after the replay (success or
// failure) by CheckPipeline.ResolveEvidenceRecordAsync.
internal static class BuildRunner
{
    // The build's per-run NuGet http cache (N13 item 6, decision 0009's
    // #1043 follow-up): the environment variable that names it and the
    // directory's name inside the run's temp directory. The build's NuGet
    // writes its http-cache (the vulnerability index it refreshes) where
    // the variable names it, so the build's cache is the run's own EMPTY
    // directory and never the real $HOME's - and the build sandbox needs
    // no cover of the warm cache any more (the build plan mounts none:
    // BuildSandboxPlan.ReduceHomeForBuild).
    private const string HttpCacheVariable = "NUGET_HTTP_CACHE_PATH";

    private const string HttpCacheDirectoryName = "nuget-http-cache";

    // The build logger dll ships next to the tool's own dll (Sy11a.Lint.csproj adds
    // a ProjectReference for Sy11a.Gate.BuildLogger; its CopyToOutputDirectory puts
    // Sy11a.Gate.BuildLogger.dll in the tool's directory). With `-logger:` dotnet
    // build loads it as an MSBuild logger from that location. The Parameters string
    // is `<absolute record path>` followed by optional flags; the parameters after
    // the record path are flags, each a bare word parsed by the logger: `hashInputs`
    // makes the live logger hash the Csc input files (issue #478); the msbuild
    // branch replays a binlog after the build and must never hash.
    private static readonly string _loggerAssemblyPath =
        Path.Combine(AppContext.BaseDirectory, "Sy11a.Gate.BuildLogger.dll");

    // The sandboxed runs' bwrap is the resolved full path the BuildSandbox
    // value carries (#951): the sandbox decision resolved it once, before
    // any repository code runs, and BuildProcess starts exactly that path
    // for the restore and the build — never a lookup of its own. The build
    // itself runs in `buildWorkingDirectory` as before.
    // CancellationToken is last per CA1068.
    public static async Task<BuildResult> RunAsync(
        BuildTool buildTool,
        string target,
        string runDir,
        string targetsPath,
        string buildWorkingDirectory,
        string dotnetPath,
        IReadOnlyDictionary<string, string>? buildProperties,
        string? injectFile,
        string? profileGlobalConfig,
        string? msBuildPath,
        BuildSandbox? sandbox,
        CancellationToken cancellationToken)
    {
        if (buildTool is BuildTool.MsBuild && sandbox is not null)
        {
            throw new BuildSandboxException(
                "build.tool 'msbuild' (msbuild.exe) cannot run in the Linux build sandbox (decision 0009)");
        }

        _ = Directory.CreateDirectory(runDir);

        // The build's per-run NuGet http cache (N13 item 6): the directory
        // the build's NUGET_HTTP_CACHE_PATH names, inside the run's temp
        // directory. It is created here, EMPTY, so the child sees a path
        // that exists (NuGet falls back to the home's cache for some
        // operations when the named path's parent is missing). The run's
        // temp directory is the gate's own fresh tree: the build sandbox
        // binds it writable, so the build writes its http-cache into the
        // run's tree and never into the real $HOME's - and the directory
        // dies with the run. The run's directory is reset between the two
        // build attempts (BuildSandboxStage.ResetRunDirectory), so the retry
        // starts with an empty cache again and downloads the entries once
        // more. The RESTORE keeps its own shape (the warm cache's per-run
        // cover, RestoreHomeBinds' decision): only the build's invocation
        // carries the variable.
        string httpCachePath = CreateHttpCacheDirectory(runDir);

        string? binlogPath = AllocateBinlogPathFor(buildTool, runDir);
        if (binlogPath is not null && File.Exists(binlogPath))
        {
            return new BuildResult(
                CheckExitCodes.ToolFailure,
                $"build.tool 'msbuild' would overwrite an existing binlog at {binlogPath}; refusing");
        }

        string[] arguments = BuildArguments(buildTool, target, targetsPath, runDir, binlogPath, buildProperties, injectFile, profileGlobalConfig, sandbox);

        string childExecutable = ResolveChildExecutable(buildTool, dotnetPath, msBuildPath);

        BuildProcessResult result = await RunProcessAsync(childExecutable, arguments, buildWorkingDirectory, sandbox, httpCachePath, cancellationToken)
            .ConfigureAwait(false);

        // The binlog is gate-owned. The pipeline reads the binlog through
        // MsbuildEvidence.ReplayAsync (which delegates to Sy11a.Gate.MsbuildEvidence.
        // Replayer) and deletes it after the replay, success or failure
        // (CheckPipeline.ResolveEvidenceRecordAsync.TryDeleteBinlog). A
        // future "keep temp" switch would need to skip both the runDir wipe
        // and the replay-path delete so the binlog stays alive across
        // runs; that switch does not exist today.
        return new BuildResult(result.ExitCode, result.Output, BinlogPath: binlogPath);
    }

    // msbuild: the command line carries a gate-owned binlog in the run
    // directory. The binlog is fresh per run (the GUID is new here) and must
    // not pre-exist; msbuild overwrites silently otherwise, but the gate
    // contract is "the binlog is gate-owned, fresh per run", so a collision
    // is a tool problem. The binlog is always removed after use. dotnet:
    // null - the build logger writes the record, not a binlog.
    private static string? AllocateBinlogPathFor(BuildTool buildTool, string runDir)
    {
        return buildTool is BuildTool.MsBuild
            ? Path.Combine(runDir, "msbuild-" + Guid.NewGuid().ToString("D") + ".binlog")
            : null;
    }

    // #541/#590: the bwrap-setup-failure label, shared with the lint's graph
    // read (#1369) - the classifier and its known limit live in
    // BuildProcess.ThrowIfSandboxDidNotStart.
    internal static void ThrowIfSandboxDidNotStart(BuildSandbox? sandbox, BuildProcessResult result)
        => BuildProcess.ThrowIfSandboxDidNotStart(sandbox, result);

    // The msbuild run is a direct msbuild.exe invocation: the
    // `dotnetPath` parameter is unused. BuildProcess still runs the
    // child via BuildProcess.RunAsync (the shared env allowlist, the
    // shared output capture), but the executable is msbuild.exe, not
    // dotnet. The binlog the run produces is read by CheckPipeline through
    // MsbuildEvidence.ReplayAsync, which delegates to Sy11a.Gate.MsbuildEvidence.
    // Replayer - the produced build-evidence.json equals the one a dotnet
    // build with the same logger writes, with paths normalised.
    private static string ResolveChildExecutable(BuildTool buildTool, string dotnetPath, string? msBuildPath)
    {
        if (buildTool is not BuildTool.MsBuild)
        {
            return dotnetPath;
        }

        if (msBuildPath is null)
        {
            throw new ArgumentException(
                "build.tool 'msbuild' requires msBuildPath (the msbuild.exe location); reject the build before invoking BuildRunner",
                nameof(msBuildPath));
        }

        return msBuildPath;
    }

    // Decision 0009 ("The sandbox"): restore runs BEFORE the sandboxed build,
    // with write access to the packages folder, so the sandboxed build only
    // needs that folder read-only. Restore evaluates the projects exactly like
    // the build — the same absolute target and the same -p: switches, so
    // imports and global properties resolve identically — but records nothing:
    // no `-logger:` and no `--no-incremental` (restore has no logger record;
    // the build's `--no-restore` keeps its evaluation the one that counts).
    // The restore itself runs in the restore sandbox on Linux (the caller
    // passes BuildSandboxPlan.ForRestore: repository code executes there, so
    // its background processes must not outlive it); null keeps the restore
    // unsandboxed, as on the platforms without sandbox support. The
    // sandboxed restore's bwrap is the resolved full path the BuildSandbox
    // value carries (#951) — the same path the build's own invocation
    // starts, resolved once by the sandbox decision before any repository
    // code runs. Since #1438 part b the restore plan also carries the
    // restore's own network (BuildSandbox.OwnNetwork): BuildProcess starts
    // the decision's setpriv, unshare and pasta in front of that bwrap, so the
    // restore reaches NuGet through pasta's namespace, never the host's.
    public static async Task<BuildResult> RestoreAsync(
        string target,
        string targetsPath,
        string runDir,
        string buildWorkingDirectory,
        string dotnetPath,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? buildProperties = null,
        string? injectFile = null,
        BuildSandbox? sandbox = null,
        string? profileGlobalConfig = null)
    {
        _ = Directory.CreateDirectory(runDir);

        string[] toolSwitches =
        [
            "restore",
            GetAbsoluteTarget(target),
            "-nologo",
            "-noAutoResponse",
            "-nodeReuse:false",
        ];
        string[] arguments = [.. toolSwitches, .. BuildPropertySwitches(targetsPath, runDir, buildProperties, injectFile, profileGlobalConfig)];

        // No http-cache variable here: the restore keeps its own shape (the
        // warm cache's per-run cover, mounted by the restore sandbox), so
        // its NuGet writes the cache through that cover and not into the
        // build's per-run directory (N13 item 6).
        BuildProcessResult result = await RunProcessAsync(dotnetPath, arguments, buildWorkingDirectory, sandbox, httpCachePath: null, cancellationToken)
            .ConfigureAwait(false);

        return new BuildResult(result.ExitCode, result.Output);
    }

    // The one place a build/restore child process starts: the shared extra
    // environment (BuildExtraEnvironment), BuildProcess.RunAsync, and the
    // bwrap startup check. Both invocations (build and restore) must not
    // drift on any of the three. `httpCachePath` is the build's per-run
    // NuGet http-cache directory (N13 item 6) and null for the restore,
    // whose own shape (the warm cache's cover) stays.
    private static async Task<BuildProcessResult> RunProcessAsync(
        string executable,
        string[] arguments,
        string buildWorkingDirectory,
        BuildSandbox? sandbox,
        string? httpCachePath,
        CancellationToken cancellationToken)
    {
        List<KeyValuePair<string, string>> extraEnv = BuildExtraEnvironment(sandboxed: sandbox is not null, httpCachePath);

        BuildProcessResult result = await BuildProcess.RunAsync(
            executable, arguments, buildWorkingDirectory, extraEnv, sandbox, cancellationToken)
            .ConfigureAwait(false);

        // #541: bwrap's setup failure is SY-SANDBOX, never retried.
        ThrowIfSandboxDidNotStart(sandbox, result);
        return result;
    }

    // The build's per-run NuGet http cache: the directory the build's
    // NUGET_HTTP_CACHE_PATH names, created EMPTY inside the run's temp
    // directory. It is created here, where the environment that names it
    // is composed, so the child sees a path that exists (NuGet falls back
    // to the home's cache for some operations when the named path's parent
    // is missing - and the home's cache is the one the sandbox closes).
    private static string CreateHttpCacheDirectory(string runDir)
    {
        string path = Path.Combine(runDir, HttpCacheDirectoryName);
        _ = Directory.CreateDirectory(path);
        return path;
    }

    private static string[] BuildArguments(
        BuildTool buildTool,
        string target,
        string targetsPath,
        string runDir,
        string? binlogPath,
        IReadOnlyDictionary<string, string>? buildProperties,
        string? injectFile,
        string? profileGlobalConfig,
        BuildSandbox? sandbox)
    {
        // The target comes from the command line, so it is passed absolute
        // (Path.GetFullPath): an absolute path starts with '/' or a drive letter and
        // can never be parsed as an option the way a leading '-' would.
        string fullTarget = Path.GetFullPath(target);
        string recordPath = Path.Combine(runDir, "build-evidence.json");

        // The lint targets/property rationale lives with BuildPropertySwitches, which assembles the -p: switches.
        string[] toolSwitches = BuildToolSwitches(buildTool, fullTarget, binlogPath, recordPath, sandbox);

        return [.. toolSwitches, .. BuildPropertySwitches(targetsPath, runDir, buildProperties, injectFile, profileGlobalConfig)];
    }

    // The tool-switch array: dotnet vs msbuild, plus the logger vs binlog
    // slot. The shared switches (verb-and-target, --no-incremental /
    // -t:Rebuild, -nologo, -noAutoResponse, -nodeReuse:false) come first,
    // in the same order as 0001; the dotnet list additionally carries
    // --no-restore (decision 0009: the restore already ran in RestoreAsync).
    //
    // dotnet vs msbuild differences:
    //   - the verb: dotnet build starts with `build`, msbuild does not.
    //   - the no-incremental intent: `dotnet build --no-incremental` is
    //     a dotnet-build-only option; the msbuild equivalent is
    //     `-t:Rebuild` plus `-restore` (dotnet build restores implicitly,
    //     msbuild `-t:Rebuild` does not). The intent is "force every
    //     project to rebuild from scratch" so the SARIF / binlog
    //     reflects every project.
    //   - the build logger: dotnet loads Sy11a.Gate.BuildLogger via
    //     `-logger:`, msbuild cannot (the logger targets net11.0, a
    //     .NET Framework msbuild.exe would fail with FileNotFound).
    //     msbuild gets `-bl:<runDir>/msbuild-<guid>.binlog` instead.
    //     The binlog is then read by MsbuildEvidence.ReplayAsync, which
    //     delegates to Sy11a.Gate.MsbuildEvidence.Replayer and writes the
    //     same build-evidence.json record the dotnet build would have.
    private static string[] BuildToolSwitches(BuildTool buildTool, string fullTarget, string? binlogPath, string recordPath, BuildSandbox? sandbox)
    {
        string[] verbAndTarget = buildTool is BuildTool.MsBuild
            ? [fullTarget]
            : ["build", fullTarget];

        string[] noIncremental = buildTool is BuildTool.MsBuild
            ? ["-t:Rebuild", "-restore"]
            :
            [
                "--no-incremental",
                // Decision 0009: the restore already ran in RestoreAsync, in its
                // own sandbox on Linux, before this sandboxed build.
                "--no-restore",
            ];

        string[] sharedSwitches =
        [
            "-nologo",
            // Per M4 review 3 finding 5: do not auto-apply any Directory.Build.rsp
            // (the file is not scanned and its switches would sail past every gate
            // check) and do not reuse an MSBuild server between invocations.
            "-noAutoResponse",
            // The runner sees -nodeReuse:false below and does not add a second one.
            "-nodeReuse:false",
        ];

        // MSBuild's -logger: takes a <type>,<assembly>[;<parameters>] triple; the
        // logger splits Parameters on the first ';' so the record path sits
        // after the ';' and the logger sees it. The skippedImports flag is
        // appended only on sandboxed runs: msbuild mode is never sandboxed
        // (binlog branch, no `-logger:`), and Windows / unsupported-platform
        // builds get a `;hashInputs`-only logger so unknown skip messages
        // cannot turn an unsandboxed run into a false exit-2 (#482). After it,
        // on sandboxed runs, the sandbox's closed mounts beyond /tmp and /run
        // (#1473, BuildLoggerClosedMounts): inside the sandbox the logger
        // cannot see a host TMPDIR under $HOME or another closed root.
        string sandboxParameters = sandbox is null ? string.Empty : ";skippedImports" + BuildLoggerClosedMounts.Parameters(sandbox);
        string loggerOrBinlog = buildTool is BuildTool.MsBuild
            ? "-bl:" + binlogPath
            : "-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger," + _loggerAssemblyPath + ";" + recordPath + ";hashInputs" + sandboxParameters;

        return
        [
            .. verbAndTarget,
            .. noIncremental,
            .. sharedSwitches,
            loggerOrBinlog,
        ];
    }

    // Profile mode (R-002 build.properties, #293, slice 1b): every entry in
    // gate.json's build.properties becomes one `-p:Name=Value` argument that
    // goes AFTER the fixed tool switches (-noAutoResponse, -nodeReuse:false,
    // -logger:...) and BEFORE the lint's own -p: switches
    // (CustomAfterDirectoryBuildTargets, Sy11aLintRunDir). MSBuild keeps the
    // last value given for a global property and global properties beat the
    // project files, so this ordering makes the lint's values always win: a
    // gate.json that asks for the same name (the allow-list keeps one out,
    // but defence in depth matters) cannot override the inject or the run
    // directory. The names were validated as MSBuild identifiers and against
    // the build.properties allow-list (WorkspaceDefaults.AllowedBuildProperties)
    // when gate.json was read (WorkspaceSettings), so they cannot smuggle
    // another switch onto the command line. The names' need for the ordering
    // and the allow-list is also called out in WorkspaceDefaults. Each value is
    // escaped (via WorkspaceDefaults.EscapeBuildPropertyValue) so a value like
    // "x;NoWarn=CA1822" or "x,y" stays one property. Entries are sorted by name
    // so the invocation is deterministic. The project-graph reads do not get
    // the properties: the graph only enumerates projects and references, and
    // the expected-projects check (SY-NOTBUILT) must not depend on the build's
    // configuration; a caller with no properties passes nothing and is
    // unchanged (--full does; affected mode passes only the two
    // Directory.Solution import switches of a *proj target). Both the build (BuildArguments) and the restore (RestoreAsync)
    // append this one tail after their own fixed tool switches, so the two
    // lists cannot drift.
    private static string[] BuildPropertySwitches(
        string targetsPath,
        string runDir,
        IReadOnlyDictionary<string, string>? buildProperties,
        string? injectFile,
        string? profileGlobalConfig)
    {
        // Per M4 review 2 "outside M4" note: inject the lint's targets through
        // CustomAfterDirectoryBuildTargets, not CustomAfterMicrosoftCommonTargets.
        // Microsoft.Common.targets imports CustomAfterDirectoryBuildTargets at its
        // end, so the lint's targets run after the consumer's
        // Directory.Build.targets and the consumer cannot override the ErrorLog
        // the lint sets. A property assigned with -p: is also non-overridable by
        // the project. Per M4 review 5 finding 2: for multi-targeted projects the
        // inner per-TFM builds invoke CoreCompile; passing the cross-targeting
        // property as well is harmless because the inner builds already see the
        // inner hook and the outer build does not compile. The lint -p: switches
        // go last.
        string[] lintProperties =
        [
            "-p:CustomAfterDirectoryBuildTargets=" + targetsPath,
            "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targetsPath,
            "-p:Sy11aLintRunDir=" + runDir,
        ];

        List<string> result = [];
        if (buildProperties is { Count: > 0 })
        {
            foreach ((string name, string value) in buildProperties.OrderBy(static kvp => kvp.Key, StringComparer.Ordinal))
            {
                result.Add($"-p:{name}={WorkspaceDefaults.EscapeBuildPropertyValue(value)}");
            }
        }

        result.AddRange(lintProperties);

        // 0006 step 2, T3 + R-020: profile mode passes the generated
        // sy11a.inject.props via -p:Sy11aInjectFile=. Goes last so the
        // targets file never sees an empty path and a repository cannot
        // pre-set the value. Null outside profile mode keeps 0001 byte-identical.
        if (!string.IsNullOrEmpty(injectFile))
        {
            result.Add("-p:Sy11aInjectFile=" + injectFile);
        }

        // #516: the profile overlay is loaded by sy11a.inject.targets through this one property, which the gate
        // passes only when gate.json names a profile and the overlay was written (InjectProfileConfigPath). Without
        // it the targets load nothing, so a file planted at the overlay's usual path is never read. Escaped like the
        // other path values: the temp root may carry a character MSBuild treats as syntax.
        // With an inject but no profile the property is passed empty: a global property beats an environment variable,
        // a project file and an import, so nothing can name a file for the targets to load.
        if (!string.IsNullOrEmpty(profileGlobalConfig))
        {
            result.Add("-p:Sy11aInjectProfileGlobalConfig=" + WorkspaceDefaults.EscapeBuildPropertyValue(profileGlobalConfig));
        }
        else if (!string.IsNullOrEmpty(injectFile))
        {
            result.Add("-p:Sy11aInjectProfileGlobalConfig=");
        }

        return [.. result];
    }

    // The target comes from the command line, so it is passed absolute
    // (Path.GetFullPath): an absolute path starts with '/' or a drive letter and
    // can never be parsed as an option the way a leading '-' would.
    private static string GetAbsoluteTarget(string target) => Path.GetFullPath(target);

    // Per M7 lab finding 1: the build only logs task inputs when
    // MSBUILDLOGTASKINPUTS=1 is set in the build's environment. The runner
    // applies the allowlist first and then the extra environment below, so
    // the lint's MSBUILDLOGTASKINPUTS=1 reaches the build. The restore
    // (RestoreAsync) gets the same environment so the two invocations
    // cannot drift.
    //
    // MSBUILDLOGIMPORTS=1 applies to every build (#1246 ruling 1): the
    // logger records the files each evaluation imported from the structured
    // import events, which MSBuild raises only with that variable, and the
    // lint refuses an entry that compiled with no import recorded.
    //
    // #482 - the English pin applies on sandboxed runs only: the skipped
    // import's path is only in the message text, which the logger parses,
    // and the closed tmpfs is what creates the hidden paths the check is
    // meant to catch. msbuild mode, Windows and unsupported platforms never
    // run sandboxed, so they do not get it. Without the pin those runs see
    // localised MSBuild / compiler messages, which the parser would have to
    // be taught on every locale. Sandboxed runs are Linux, so the language
    // lock there is harmless.
    //
    // The build's per-run NuGet http cache (N13 item 6): `httpCachePath`
    // names the build's own empty cache directory (the one the runner
    // created), and the variable travels to the child through the shared
    // caller-env seam (BuildProcess.ApplyBuildEnvironment's environment
    // parameter) - not through the gate's environment allowlist, which
    // names no http-cache variable and must not: the allowlist is the
    // gate's closed list of what a host may hand a child, and this
    // directory is the gate's own per-run tree, not the host's. The
    // restore passes null and keeps its own shape.
    private static List<KeyValuePair<string, string>> BuildExtraEnvironment(bool sandboxed, string? httpCachePath)
    {
        List<KeyValuePair<string, string>> env =
        [
            new("MSBUILDLOGTASKINPUTS", "1"),
            new("MSBUILDLOGIMPORTS", "1"),
        ];

        if (httpCachePath is not null)
        {
            env.Add(new(HttpCacheVariable, httpCachePath));
        }

        if (sandboxed)
        {
            // The skipped import's path is only in the message text, which the
            // logger parses, so messages are pinned to English on sandboxed runs
            // only.
            env.Add(new("DOTNET_CLI_UI_LANGUAGE", "en-US"));
        }

        return env;
    }
}
