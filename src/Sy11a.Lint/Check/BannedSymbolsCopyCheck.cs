using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Per R-070 (case 0006 step 7 plan, point 12) and issue #478 part 1: the
// workspace BannedSymbols.txt COPY (InjectPolicy.BannedSymbolsCopyPath/Hash)
// is re-verified at scan time and every compiled project must carry it as
// an AdditionalFiles input (the inject targets add it to every C# project).
// In dotnet mode (issue #478 part 2) the live logger's compile-time SHA-256
// of every AdditionalFile the Csc task opened must also match the gate's
// recorded hash, so the compiler read the validated bytes; msbuild mode
// (RequireCompileTimeHashes false) skips part 2 because the binlog replay
// has no compile-time hashes. Residual, say it once: a same-user process
// that swaps the file inside the compile window and restores it before the
// task ends (dotnet mode), or between the compile and the scan (msbuild
// mode), still slips past; only a sandbox closes that. The check lives in
// its own top-level type so CheckPipeline stays under the SYA0103 coupling
// ceiling (case 0003 R-050): the merge of master's house rules and the
// msbuild mode put the orchestrator one type over the cap, and PathHelper
// / TrustRoots / CompiledProject are referenced nowhere else in it.
internal static class BannedSymbolsCopyCheck
{
    // Per R-070 and the case 0006 step 7 plan, point 12: the workspace
    // BannedSymbols.txt COPY (InjectPolicy.BannedSymbolsCopyPath/Hash) is
    // re-verified at scan time. The InjectPolicy's GetObservedHash is the
    // same call the demoted copies use (verified-only-on-resolved-path,
    // SHA-256 lowercase hex); a missing file, a different byte, or an
    // unreadable file all return null and become a SY-TRUST ToolProblem so
    // the run fails closed. A null InjectPolicy or a policy without a copy
    // (no workspace BannedSymbols.txt -> no house rules) returns null and
    // adds no problem. Issue #478 part 1 extends this with a per-project
    // check: every compiled project must carry the copy as an
    // AdditionalFiles input, and in dotnet mode (part 2) the live logger's
    // compile-time hash (Recorded by the live Csc logger; re-checked at
    // task end in BannedSymbolsCopyCheck.ProjectFailure) must also match
    // the gate's hash. The scan-time halves are returned first when they
    // fail; the existing BuildAndReportWithEvidenceAsync's retry logic
    // still fires when the report's exit code is 2, which is fine here -
    // a SY-TRUST build-time swap would not heal on retry, so both attempts
    // report SY-TRUST and the second wins.
    internal static ToolProblem? VerifyBannedSymbolsCopy(InjectPolicy? inject, IReadOnlyList<CompiledProject> projects)
    {
        ToolProblem? scanTimeFailure = ScanTimeCheck(inject);
        if (scanTimeFailure is not null
            || inject is null
            || string.IsNullOrEmpty(inject.BannedSymbolsCopyPath))
        {
            return scanTimeFailure;
        }

        if (PathHelper.ResolveFinal(inject.BannedSymbolsCopyPath) is not { Length: > 0 } resolvedCopy)
        {
            return CopyUnresolvable(inject.BannedSymbolsCopyPath);
        }

        if (!inject.RequireCompileTimeHashes && !OperatingSystem.IsWindows())
        {
            ToolProblem? modeFailure = ModeFailure(inject, resolvedCopy);
            if (modeFailure is not null)
            {
                return modeFailure;
            }
        }

        List<string> failures = [];
        foreach (CompiledProject project in projects)
        {
            if (ProjectFailure(project, resolvedCopy, inject) is { } reason)
            {
                failures.Add($"{project.ProjectPath ?? project.ProjectName} ({project.TargetFramework}): {reason}");
            }
        }

        if (failures.Count is 0)
        {
            return null;
        }

        // #1283 minor 4: the failures quote project paths and target
        // frameworks the build reported, so the whole message is
        // neutralised once here - CheckCommand writes it raw to stderr.
        return new ToolProblem("SY-TRUST",
            UntrustedSpellingNote.Neutralise($"the workspace BannedSymbols.txt copy at '{inject.BannedSymbolsCopyPath}' did not reach the compiler as the gate validated it: {string.Join("; ", failures)}"));
    }

    // Per R-070: re-read the copy's bytes through the same GetObservedHash
    // mechanism the demoted copies and the inject globalconfig use, and
    // refuse a copy whose hash no longer matches what the writer recorded.
    // A mismatch means a build between the snapshot and the scan swapped
    // or removed the file - the build would have read different rules
    // than the gate validated, so the verdict fails closed exactly as
    // InjectPackages.cs and the existing trust inputs do. The check runs
    // once per scan (the cache is reset at the top of FinalizeReportAsync)
    // so the retry sees the current bytes.
    private static ToolProblem? ScanTimeCheck(InjectPolicy? inject)
    {
        if (inject is null
            || string.IsNullOrEmpty(inject.BannedSymbolsCopyPath)
            || string.IsNullOrEmpty(inject.BannedSymbolsCopyHash))
        {
            return null;
        }

        if (PathHelper.ResolveFinal(inject.BannedSymbolsCopyPath) is not { Length: > 0 } resolved)
        {
            return CopyUnresolvable(inject.BannedSymbolsCopyPath);
        }

        string? current = inject.GetObservedHash(resolved);
        if (current is null)
        {
            return new ToolProblem("SY-TRUST",
                $"the workspace BannedSymbols.txt copy at '{inject.BannedSymbolsCopyPath}' is missing or unreadable at scan time; the file the build loaded was not the one the gate validated");
        }

        if (string.Equals(current, inject.BannedSymbolsCopyHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new ToolProblem("SY-TRUST",
            $"the workspace BannedSymbols.txt copy at '{inject.BannedSymbolsCopyPath}' was modified after the gate validated it (expected SHA-256 {inject.BannedSymbolsCopyHash}, found {current}); the file the build loaded was not the one the gate validated");
    }

    // Issue #478 msbuild-mode half: the writer made the copy read-only for
    // everyone on Unix (InjectFileWriter.WriteReadOnlyHouseRulesCopy); in
    // msbuild mode (RequireCompileTimeHashes false) the compile-time hash
    // cannot decide, so the gate also reads the file's mode. The 0444 mode
    // does not stop a replace by rename (MSBuild 18.12 WriteLinesToFile
    // writes a temp file and renames it over the target, #1319). A
    // renamed-in file MSBuild wrote is writable, so this check catches it;
    // one with other bytes fails the scan-time hash above. Any
    // UserWrite / GroupWrite / OtherWrite bit, or a read failure (the file
    // disappeared or was re-sundered), means something changed it during
    // the build - the verdict fails closed. In dotnet mode
    // (RequireCompileTimeHashes true) the compile-time hash decides and
    // the mode is not checked. Self-guarded with OperatingSystem.IsWindows
    // so File.GetUnixFileMode satisfies CA1416 cross-platform.
    private static ToolProblem? ModeFailure(InjectPolicy inject, string resolvedCopy)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(resolvedCopy);
        }
        catch (IOException)
        {
            return ModeUnreadable(inject);
        }
        catch (UnauthorizedAccessException)
        {
            return ModeUnreadable(inject);
        }

        return (mode & (UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) is UnixFileMode.None
            ? null
            : new ToolProblem("SY-TRUST",
                $"the workspace BannedSymbols.txt copy at '{inject.BannedSymbolsCopyPath}' is writable at scan time (mode {mode}); the gate made it read-only, so something changed it during the build");
    }

    // #1339: the mode could not be read, so the gate cannot tell that the copy
    // stayed read-only: the verdict fails closed (SY-TRUST), and the message
    // says the mode was unreadable rather than calling the copy writable.
    private static ToolProblem ModeUnreadable(InjectPolicy inject)
    {
        return new ToolProblem("SY-TRUST",
            $"the workspace BannedSymbols.txt copy at '{inject.BannedSymbolsCopyPath}' has a mode that could not be read at scan time; the file the build loaded was not the one the gate validated");
    }

    // Issue #478 parts 1 and 2 (per-project half): at scan time every
    // compiled project must (1) list the resolved copy as an
    // AdditionalFiles input and (2) in dotnet mode carry the gate's hash
    // under the same path in InputFileHashes. A missing entry fails
    // closed: whatever the reason it is missing, the build evidence must
    // carry it. The logger writes "unstable" for a file that changed
    // during the compile; that simply does not match the recorded hash
    // and needs no special case. Msbuild mode (RequireCompileTimeHashes
    // false) skips step (2) - the binlog replay has no compile-time
    // hashes, so step (1) alone decides.
    private static string? ProjectFailure(CompiledProject project, string resolvedCopy, InjectPolicy inject)
    {
        string? copyInProject = null;
        foreach (string entry in project.AdditionalFiles)
        {
            // ResolveFinal collapses `..` lexically first, so its answer for a
            // kept raw spelling (#867) is the lexical collapse, not the
            // kernel's resolution; refuse the spelling before asking it.
            if (PathHelper.HasUntrustedSpelling(entry))
            {
                continue;
            }

            if (PathHelper.ResolveFinal(entry) is { } resolvedEntry && string.Equals(resolvedEntry, resolvedCopy, TrustRoots.PathComparison))
            {
                copyInProject = entry;
                break;
            }
        }

        if (copyInProject is null)
        {
            return "did not receive the copy as an AdditionalFiles input";
        }

        if (!inject.RequireCompileTimeHashes)
        {
            return null;
        }

        if (!project.InputFileHashes.TryGetValue(copyInProject, out string? hash))
        {
            return "has no compile-time hash of the copy";
        }

        if (string.Equals(hash, inject.BannedSymbolsCopyHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"compiled a different file (compile-time SHA-256 {hash}, expected {inject.BannedSymbolsCopyHash})";
    }

    private static ToolProblem CopyUnresolvable(string copyPath)
    {
        return new ToolProblem("SY-TRUST",
            $"the workspace BannedSymbols.txt copy at '{copyPath}' could not be resolved at scan time; the file the build loaded was not the one the gate validated");
    }
}
