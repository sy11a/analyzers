using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Lint.Check;

// Locates the msbuild.exe gate.json's `build.tool: msbuild` needs (R-002,
// decision 2026-10-16 #294). Pure decision logic with process and file access
// factored into small seams (the process probe delegate, the file-exists
// probe delegate, and the SystemProbe record that bundles is-Windows +
// Program Files (x86) + a PATH lookup) so tests can fake either side.
//
// The locator walks a fixed order:
//
//   1. `vswhere.exe` (Windows-only) at
//      `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe`,
//      asked for the latest Visual Studio installation that ships
//      Microsoft.Component.MSBuild (the documented set is
//      `-latest -requires Microsoft.Component.MSBuild -find
//      MSBuild\**\Bin\MSBuild.exe`; prereleases are excluded by default
//      because vswhere's `-prerelease` is a no-arg boolean whose absence
//      means "released versions only"). Each match's `MSBuild.exe` is
//      version-checked against the MSBuild floor below (>= 17.8, the
//      Visual Studio 2022 17.8 floor, the same Visual Studio release
//      RoslynFloor.Minimum (4.8.0) targets for the compiler). The newest
//      matching instance wins.
//   2. `msbuild.exe` on PATH, with the same version check. The
//      candidate must sit under %ProgramFiles% or %ProgramFiles(x86)%
//      (case-insensitive on Windows): a user-writable PATH entry that
//      happens to ship the MSBuild\Current\Bin chain is refused even
//      when the layout is otherwise valid, so the Bin\Roslyn pinned as
//      the compiler is always under Program Files. When neither
//      variable is set, the PATH branch fails closed.
//   3. A refusal: the operator's machine has neither, and the run must
//      exit 2 with a SY-WORKSPACE message that names what was tried.
//
// On non-Windows, msbuild is refused outright (decision 2026-10-16: a
// non-Windows OS has no Visual Studio and the legacy case never uses
// Linux msbuild - profile mode on Linux must keep using dotnet, and
// the gate's refusal spells that out). The success result carries the
// MSBuild directory (the parent of `Bin\`, i.e. `...\MSBuild\Current\`)
// so CompilerChecks can pin the compiler path under it.
internal static class MsBuildResolver
{
    // The vswhere.exe install location on a Windows machine. Hard-coded
    // (rather than from `%ProgramFiles(x86)%`): the directory name is fixed
    // by the Visual Studio Installer and the env var expansion happens once
    // below, in the resolver. `%ProgramFiles(x86)%` is the standard x86
    // program-files root on 64-bit Windows; on 32-bit Windows the same
    // `%ProgramFiles%` value applies.
    private const string VsWhereRelativePath =
        @"Microsoft Visual Studio\Installer\vswhere.exe";

    // vswhere's documented switches for the MSBuild lookup (the exact
    // combination from the project's "Find MSBuild" wiki). -latest asks
    // for the newest installation; -requires filters to installations
    // that ship Microsoft.Component.MSBuild; -find is the documented way
    // to resolve a relative pattern (a glob is not supported, but the
    // pattern itself contains the wildcard "**"). The pattern covers all
    // MSBuild versions Visual Studio ever installed. vswhere does NOT
    // accept `-prerelease:false`: `-prerelease` is a no-arg boolean whose
    // absence means "released versions only".
    private static readonly string[] _vsWhereArguments =
    [
        "-latest",
        "-requires",
        "Microsoft.Component.MSBuild",
        "-find",
        @"MSBuild\**\Bin\MSBuild.exe",
    ];

    // The minimum MSBuild / Visual Studio version we accept. MSBuild
    // `-version` reports the Visual Studio release as "17.x" (major.minor,
    // no patch), while RoslynFloor.Minimum reports the same Visual Studio
    // release as the compiler's "4.x" (a separate numbering scheme the
    // Roslyn team uses): the two numbers are different scales of the same
    // Visual Studio release. We compare MSBuild's "17.8" to its own floor
    // here; RoslynFloor stays in its compiler-version lane and is not
    // used by this resolver. A build whose MSBuild is older than 17.8
    // would still fail the Roslyn check downstream (Visual Studio 2022
    // 17.8 ships Roslyn 4.8.0), so the two floors agree on which Visual
    // Studio release we accept.
    private static readonly Version _minimumMsBuildVersion = new(17, 8);

    // The outcome of a Locate call.
    internal sealed record Result(
        // The MSBuild.exe path that should be invoked. Null on a refusal.
        string? MsBuildPath,
        // The MSBuild root directory (the parent of MSBuild.exe's
        // `Bin\` folder, on the form `...\MSBuild\Current\Bin\MSBuild.exe`;
        // Visual Studio 2019 and later; older installs had a version number
        // in place of `Current`). The compiler trust rule pins Csc / the
        // Csc task assembly under this directory, on real paths with no '..'
        // segments. Null on a refusal.
        string? MsBuildRoot,
        // The refusal message (R-005 contract: a tool problem, exit 2).
        // Null on success.
        ToolProblem? Refusal);

    // The default process seam. Overridable in tests.
    internal delegate Task<ProcessProbeOutcome> ProcessProbeAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken);

    // The default file-system seam. Overridable in tests.
    internal delegate bool FileExistsProbe(string path);

    // The small probe record the testability seam takes: is-Windows
    // (boolean), the Program Files (x86) folder (string, may be null when
    // no SpecialFolder evaluation returns one), and a PATH lookup function
    // (fileName -> full path or null). The default LocateAsync uses
    // OperatingSystem.IsWindows, Environment.GetFolderPath for the two
    // Program Files roots, and WhichOnPath for the lookup; tests that want
    // to fake the OS or the trust roots pass a hand-built one. The
    // version-floor logic (the private constant above) stays here
    // regardless.
    //
    // ProgramFiles is the second trust root the PATH fallback consults:
    // on a 64-bit Windows install the MSBuild resolver expects the
    // candidate to sit under one of the two Program Files roots, so a
    // user-writable PATH entry that happens to ship the
    // MSBuild\Current\Bin chain cannot pass the folder-name layout check
    // and have its Bin\Roslyn pinned as the compiler. Optional with a
    // null default so the existing positional construction (tests build
    // the record positionally) still compiles unchanged.
    internal sealed record SystemProbe(bool IsWindows, string? ProgramFilesX86, Func<string, string?> PathLookup)
    {
        public string? ProgramFiles { get; init; }
    }

    public static readonly ProcessProbeAsync DefaultProcessProbe = CreateDefaultProcessProbe();

    public static readonly FileExistsProbe DefaultFileExists = static path => File.Exists(path);

    // The probe outcome of one child invocation. Exit code 0 and a non-empty
    // stdout are the success shape; anything else is reported as a refusal
    // (a vswhere that printed nothing, an msbuild that did not respond).
    // TimedOut is true only when the 2-minute hard timeout fired (a real
    // child can exit -1, so the exit code alone does not mean "timed out").
    internal sealed record ProcessProbeOutcome(int ExitCode, string StandardOutput, string StandardError, bool TimedOut = false);

    // The one LocateAsync: the production caller (the profile build) passes
    // the real system (DefaultSystemProbe, the platform + env + PATH
    // lookup), the real process probe and the real file probe; tests pass
    // a SystemProbe built from controlled values (the ones
    // MsBuildResolverTests sets through EnvironmentScope or a direct
    // constructor) and their own probes.
    internal static async Task<Result> LocateAsync(
        SystemProbe systemProbe,
        ProcessProbeAsync processProbe,
        FileExistsProbe fileExistsProbe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(systemProbe);
        ArgumentNullException.ThrowIfNull(processProbe);
        ArgumentNullException.ThrowIfNull(fileExistsProbe);

        // msbuild is refused on every platform other than Windows. The
        // legacy profile runs only on a Windows machine, and dotnet is the
        // supported build there too.
        if (!systemProbe.IsWindows)
        {
            return Refusal(
                "build.tool 'msbuild' is not supported on this platform; use dotnet",
                attempted: "msbuild on this platform");
        }

        (Result? found, bool timedOut) = await TryLocateFromCandidatesAsync(
            systemProbe, processProbe, fileExistsProbe, cancellationToken).ConfigureAwait(false);
        if (found is not null)
        {
            return found;
        }

        // 3. refusal with everything tried. When any candidate timed out
        //    the helper observed; the message calls it out so the
        //    operator can tell "nothing matched" from "everything hung".
        string message = "no usable msbuild found; checked vswhere.exe and msbuild on PATH (both must report MSBuild >= 17.8)";
        if (timedOut)
        {
            message += "; a candidate " + TimeoutMessage();
        }

        return Refusal(
            message,
            attempted: $"vswhere.exe at '{VsWhereRelativePath}' and 'msbuild.exe' on PATH");
    }

    // The vswhere + PATH candidate walk. Returns the first non-null
    // Result it finds and a flag that says whether any candidate timed
    // out (the TimedOut flag WaitChildAsync raises on the 2-minute hard
    // timeout, which the wrapper below observes). A timed-out
    // candidate is "not found" to the resolver and falls through to the
    // next one; the flag is what lets the refusal above mention it.
    // Pulled out of LocateAsync so that method stays under the
    // MA0051 60-line cap.
    private static async Task<(Result? Found, bool TimedOut)> TryLocateFromCandidatesAsync(
        SystemProbe systemProbe,
        ProcessProbeAsync processProbe,
        FileExistsProbe fileExistsProbe,
        CancellationToken cancellationToken)
    {
        bool timedOut = false;

        // The instrumented probe: the probe itself, plus the flag that says
        // whether the candidate timed out. One delegate value, handed to
        // both candidate walks below, so the two walks see the same
        // instrumented probe.
        ProcessProbeAsync instrumented = CreateInstrumentedProbe(processProbe, () => timedOut = true);

        // 1. vswhere.exe at the documented install location. The
        //    env-var expansion is the standard 32-bit-program-files root
        //    on Windows; vswhere.exe is itself a 32-bit binary and lives
        //    there on every install.
        string? vsWherePath = ResolveVsWherePath(systemProbe.ProgramFilesX86, fileExistsProbe);
        if (vsWherePath is not null)
        {
            Result? vsWhereResult = await TryResolveFromVsWhereAsync(
                vsWherePath, instrumented, fileExistsProbe, cancellationToken).ConfigureAwait(false);
            if (vsWhereResult is not null)
            {
                return (vsWhereResult, false);
            }
        }

        // 2. msbuild on PATH. The candidate must sit under %ProgramFiles%
        //    or %ProgramFiles(x86)% (case-insensitive on Windows; the
        //    details are in TryResolveFromPathAsync below and in the
        //    class header comment).
        Result? pathResult = await TryResolveFromPathAsync(
            instrumented, fileExistsProbe, systemProbe.PathLookup,
            systemProbe.ProgramFiles, systemProbe.ProgramFilesX86,
            cancellationToken).ConfigureAwait(false);
        return (pathResult, timedOut);
    }

    // The instrumented probe: the probe itself, plus the flag work that
    // says whether the candidate timed out (the TimedOut flag
    // WaitChildAsync raises on the 2-minute hard timeout). The factory
    // hands the caller one delegate value - never a method group (RCS1207
    // forbids it) and never a one-await forwarding lambda (VSTHRD202): the
    // body awaits the probe mid-way and does the flag work after it.
    private static ProcessProbeAsync CreateInstrumentedProbe(ProcessProbeAsync processProbe, Action markTimedOut)
    {
        return async (fileName, arguments, workingDirectory, cancellationToken) =>
        {
            ProcessProbeOutcome outcome = await processProbe(fileName, arguments, workingDirectory, cancellationToken).ConfigureAwait(false);
            if (outcome.TimedOut)
            {
                markTimedOut();
            }

            return outcome;
        };
    }

    // The default SystemProbe resolves the two Program Files roots from the
    // .NET SpecialFolder API rather than the %ProgramFiles% /
    // %ProgramFiles(x86)% environment variables. Those env vars and the PATH
    // the locator falls back to both come from the same process environment,
    // so an operator who can rewrite PATH can also rewrite the two Program
    // Files env vars and have the trust gate accept an msbuild anywhere on
    // disk as long as it ships a Visual-Studio-shaped layout. The
    // SpecialFolder API is the operating-system-evaluated value
    // (`%SystemDrive%\Program Files`, `%SystemDrive%\Program Files (x86)`
    // on Windows; the empty string on non-Windows), independent of the env
    // vars. The empty string is folded to null so the SystemProbe members
    // stay nullable, the trust check still fails closed on a non-Windows
    // box (`SpecialFolder.ProgramFiles` is `""` there), and the existing
    // positional record construction tests use is unchanged. The
    // SystemProbe record itself stays as the test seam: tests build a
    // hand-set SystemProbe for the Program Files roots they want to fake.
    // The probe itself is internal (not private) so the production caller
    // can build the real one and hand it to the one LocateAsync.
    internal static SystemProbe DefaultSystemProbe()
    {
        string? programFiles = NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        string? programFilesX86 = NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        return new SystemProbe(
            IsWindows: OperatingSystem.IsWindows(),
            ProgramFilesX86: programFilesX86,
            PathLookup: static fileName => WhichOnPath(fileName))
        {
            ProgramFiles = programFiles,
        };
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    private static Result Refusal(string message, string attempted)
        => new(MsBuildPath: null, MsBuildRoot: null, Refusal: new ToolProblem("SY-WORKSPACE", $"{message}; tried {attempted}"));

    // %ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe.
    // The Microsoft.VisualStudio.Setup.Configuration API uses the same path
    // and is what vswhere.exe itself documents. A missing file is not an
    // error: the locator falls through to the PATH probe.
    private static string? ResolveVsWherePath(string? programFilesX86, FileExistsProbe fileExistsProbe)
    {
        if (string.IsNullOrEmpty(programFilesX86))
        {
            return null;
        }

        string candidate = Path.Combine(programFilesX86, VsWhereRelativePath);
        return fileExistsProbe(candidate) ? candidate : null;
    }

    // ProcessProbeAsync is a seam and may throw platform-specific failures:
    // a missing vswhere produces Win32Exception, a partial registry race
    // produces IOException, a process state inconsistency during the spawn
    // race produces InvalidOperationException. Any of those means "vswhere
    // was not usable", and we still fall through to the PATH probe (Refusal
    // is wrong here because the PATH branch has not been tried yet).
    private static async Task<ProcessProbeOutcome?> TryRunVsWhereAsync(
        string vsWherePath,
        ProcessProbeAsync processProbe,
        CancellationToken cancellationToken)
    {
        try
        {
            return await processProbe(vsWherePath, _vsWhereArguments, workingDirectory: string.Empty, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Walk vswhere's stdout (one candidate MSBuild path per line) and pick
    // the newest whose MSBuild version satisfies the floor. Returns null
    // when no candidate passes.
    private static async Task<string?> PickNewestCandidateAsync(
        string vsWhereOutput,
        ProcessProbeAsync processProbe,
        FileExistsProbe fileExistsProbe,
        CancellationToken cancellationToken)
    {
        Version? newest = null;
        string? newestCandidate = null;
        foreach (string raw in vsWhereOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = raw.Trim();
            if (candidate.Length is 0 || !fileExistsProbe(candidate))
            {
                continue;
            }

            Version? version = await TryReadMsBuildVersionAsync(candidate, processProbe, cancellationToken).ConfigureAwait(false);
            if (version is null || version < _minimumMsBuildVersion)
            {
                continue;
            }

            if (newest is null || version > newest)
            {
                newest = version;
                newestCandidate = candidate;
            }
        }

        return newestCandidate;
    }

    private static async Task<Result?> TryResolveFromPathAsync(
        ProcessProbeAsync processProbe,
        FileExistsProbe fileExistsProbe,
        Func<string, string?> pathLookup,
        string? programFiles,
        string? programFilesX86,
        CancellationToken cancellationToken)
    {
        // PATH here is the host's PATH (the gate process's PATH), NOT
        // the allowlisted child PATH BuildProcess / GateEnvironment set
        // on the build. PATH under BuildProcess is the trusted (.NET
        // root + system folders) set; the host's PATH is broader. The
        // resolver runs inside the gate's own process so it has to
        // consult the host PATH; the version-floor and the layout
        // check below are what stop an msbuild elsewhere from
        // satisfying the check. A miss means PATH does not have it.
        string? onPath = pathLookup("msbuild.exe");
        if (onPath is null || !fileExistsProbe(onPath))
        {
            return null;
        }

        // Per 0006 review: a stray `C:\tools\msbuild.exe` (or any
        // msbuild.exe whose layout the resolver cannot recognise) is
        // refused by ComputeResultOrRefusal on its visual-studio layout
        // before the resolver ever asks MSBuild for its version. The old
        // shape ran the version probe first and then the layout check;
        // any binary in a wrong layout still ran `msbuild.exe -version`
        // and printed its banner, which the PATH branch on this round
        // is no longer willing to do. The version probe still covers the
        // legitimate case (a Visual Studio 2022 install whose MSBuild is
        // older than 17.8).
        Result layoutResult = ComputeResultOrRefusal(onPath);
        if (layoutResult.Refusal is not null)
        {
            return layoutResult;
        }

        // A layout result without a refusal always carries the root
        // (ComputeResultOrRefusalCore), so there is no third case to refuse.
        string originalRoot = layoutResult.MsBuildRoot!;
        ProgramFilesGate gate = ApplyProgramFilesGate(originalRoot, onPath, programFiles, programFilesX86);
        if (gate.Refusal is not null)
        {
            return gate.Refusal;
        }

        Version? version = await TryReadMsBuildVersionAsync(gate.ResolvedExe, processProbe, cancellationToken).ConfigureAwait(false);
        if (version is null || version < _minimumMsBuildVersion)
        {
            return null;
        }

        return new Result(MsBuildPath: gate.ResolvedExe, MsBuildRoot: gate.ResolvedRoot, Refusal: null);
    }

    // 0006 hardening (item 2): the PATH fallback's Program Files gate.
    // The msbuild candidate's resolved MSBuild root must sit under one of
    // the configured Program Files roots; a missing pair fails closed.
    // PathHelper.ResolveFinal strips symlinks (so a candidate placed under
    // a reparse point that points outside Program Files is refused too);
    // PathHelper.IsUnder normalises both sides (a `\` folded into `/`
    // only on Windows; on Unix a backslash is an ordinary name character
    // and stays, #841) and uses the OS path-casing rule, so the
    // comparison is the same on Windows and on Linux. Both roots are
    // consulted independently: on 64-bit Windows they are distinct
    // paths, and a Visual Studio install in either is acceptable.
    private static bool IsUnderProgramFiles(string path, string? programFiles, string? programFilesX86)
    {
        if (string.IsNullOrEmpty(programFiles) && string.IsNullOrEmpty(programFilesX86))
        {
            return false;
        }

        if (PathHelper.ResolveFinal(path) is not { } resolved)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(programFiles) && PathHelper.IsUnder(resolved, programFiles))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(programFilesX86) && PathHelper.IsUnder(resolved, programFilesX86))
        {
            return true;
        }

        return false;
    }

    private static Result ProgramFilesRefusal(string msBuildPath)
    {
        return new Result(
            MsBuildPath: null,
            MsBuildRoot: null,
            Refusal: new ToolProblem(
                "SY-WORKSPACE",
                $"msbuild at '{msBuildPath}' must be under Program Files; PATH candidates outside %ProgramFiles% / %ProgramFiles(x86)% are not accepted"));
    }

    // 0006 hardening (item 2): the PATH fallback's resolved-candidate shape.
    // The Program Files check runs on the symlink-stripped root but the
    // Result we return also has to ship the same resolved root to the
    // build. A link swapped between this resolver and the actual msbuild
    // call (a reparse point retargeted, a junction repointed) would
    // otherwise land the build in an unvetted location: the gate here
    // vetoes what *was* under Program Files, the build invokes what *is*
    // under that name now. The MsBuild path is rebuilt from the resolved
    // root with the same relative tail the layout parsed (the
    // `Bin[...]\MSBuild.exe` portion: `Bin\MSBuild.exe`,
    // `Bin\amd64\MSBuild.exe`, or `Bin\arm64\MSBuild.exe`), so the
    // resolved exe points to the exact file the trust gate vetted, not a
    // path that re-traverses any of the links we just stripped. Refusal
    // is non-null when the resolved root sits outside both Program Files
    // roots; ResolvedRoot / ResolvedExe are still the symlink-stripped
    // pair so the caller can log them.
    private sealed record ProgramFilesGate(string ResolvedRoot, string ResolvedExe, Result? Refusal);

    private static ProgramFilesGate ApplyProgramFilesGate(
        string originalRoot,
        string onPath,
        string? programFiles,
        string? programFilesX86)
    {
        if (PathHelper.ResolveFinal(originalRoot) is not { } resolvedRoot)
        {
            return new ProgramFilesGate(string.Empty, string.Empty, ProgramFilesRefusal(onPath));
        }
        string tail = Path.GetRelativePath(originalRoot, onPath);
        string resolvedExe = Path.Combine(resolvedRoot, tail);
        Result? refusal = IsUnderProgramFiles(resolvedRoot, programFiles, programFilesX86)
            ? null
            : ProgramFilesRefusal(onPath);
        return new ProgramFilesGate(resolvedRoot, resolvedExe, refusal);
    }

    private static async Task<Result?> TryResolveFromVsWhereAsync(
        string vsWherePath,
        ProcessProbeAsync processProbe,
        FileExistsProbe fileExistsProbe,
        CancellationToken cancellationToken)
    {
        // vswhere prints one candidate per line. We pick the newest whose
        // MSBuild version satisfies the MSBuild floor (>= 17.8); everything
        // else falls through to the PATH probe.
        ProcessProbeOutcome? outcome = await TryRunVsWhereAsync(vsWherePath, processProbe, cancellationToken).ConfigureAwait(false);
        if (outcome is null || outcome.ExitCode is not 0)
        {
            return null;
        }

        string? newestCandidate = await PickNewestCandidateAsync(outcome.StandardOutput, processProbe, fileExistsProbe, cancellationToken).ConfigureAwait(false);
        if (newestCandidate is null)
        {
            return null;
        }

        return ComputeResultOrRefusal(newestCandidate);
    }

    // The result for a successful layout-valid candidate. The MSBuild
    // root is the parent of the `Bin` folder that holds MSBuild.exe.
    // Visual Studio 2022 17.8+ ships MSBuild at one of three layouts:
    //   ...\MSBuild\Current\Bin\MSBuild.exe
    //   ...\MSBuild\Current\Bin\amd64\MSBuild.exe
    //   ...\MSBuild\Current\Bin\arm64\MSBuild.exe
    // In all three cases the root returned is `...\MSBuild\Current\`
    // (the parent of `Bin`, the `Current` directory), and the compiler's
    // own DLLs sit under `...\MSBuild\Current\Bin\Roslyn\csc.dll`.
    // Returning the `Current` directory gives CompilerChecks a single
    // root to pin paths against. The grandparent of `Bin` is `MSBuild`
    // (the directory the Visual Studio installer creates); that hop is
    // what stops an arbitrary `C:\tools\msbuild.exe` from passing the
    // layout check. Directory names are compared case-insensitively
    // (Windows case rules). Anything else (a stray `C:\tools\msbuild.exe`,
    // an unusual layout the locator cannot recognise) is refused with
    // SY-WORKSPACE: an unchecked root would let any csc on C: pass the pin.
    internal static Result ComputeResultOrRefusal(string msBuildPath)
    {
        try
        {
            return ComputeResultOrRefusalCore(msBuildPath);
        }
        catch (ArgumentException) { return LayoutRefusal(msBuildPath); }
        catch (PathTooLongException) { return LayoutRefusal(msBuildPath); }
        catch (NotSupportedException) { return LayoutRefusal(msBuildPath); }
    }

    private static Result ComputeResultOrRefusalCore(string msBuildPath)
    {
        string? immediate = Path.GetDirectoryName(msBuildPath);
        if (string.IsNullOrEmpty(immediate))
        {
            return LayoutRefusal(msBuildPath);
        }

        string? immediateName = Path.GetFileName(immediate);
        // `immediate` is either the `Bin` folder (no platform suffix)
        // or the platform folder (amd64 / arm64). The parent of
        // `immediate` is always the `Bin` folder for the platform
        // cases; for the no-platform case, `immediate` is itself
        // `Bin` and its parent is `Current`.
        string? binFolder;
        if (string.Equals(immediateName, "Bin", StringComparison.OrdinalIgnoreCase))
        {
            binFolder = immediate;
        }
        else if (string.Equals(immediateName, "amd64", StringComparison.OrdinalIgnoreCase)
            || string.Equals(immediateName, "arm64", StringComparison.OrdinalIgnoreCase))
        {
            binFolder = Path.GetDirectoryName(immediate);
        }
        else
        {
            return LayoutRefusal(msBuildPath);
        }

        if (binFolder is null
            || !string.Equals(Path.GetFileName(binFolder), "Bin", StringComparison.OrdinalIgnoreCase))
        {
            return LayoutRefusal(msBuildPath);
        }

        string? current = Path.GetDirectoryName(binFolder);
        if (current is null
            || !string.Equals(Path.GetFileName(current), "Current", StringComparison.OrdinalIgnoreCase))
        {
            return LayoutRefusal(msBuildPath);
        }

        string? msBuild = Path.GetDirectoryName(current);
        if (msBuild is null
            || !string.Equals(Path.GetFileName(msBuild), "MSBuild", StringComparison.OrdinalIgnoreCase))
        {
            return LayoutRefusal(msBuildPath);
        }

        // The root CompilerChecks pins against is `...\MSBuild\Current\`.
        return new Result(MsBuildPath: msBuildPath, MsBuildRoot: current, Refusal: null);
    }

    private static Result LayoutRefusal(string msBuildPath)
    {
        return new Result(
            MsBuildPath: null,
            MsBuildRoot: null,
            Refusal: new ToolProblem(
                "SY-WORKSPACE",
                $"msbuild at '{msBuildPath}' is not in a layout the resolver recognises; expected '...\\MSBuild\\Current\\Bin\\msbuild.exe' (or '...\\MSBuild\\Current\\Bin\\amd64\\msbuild.exe' / 'arm64\\msbuild.exe')"));
    }

    // `msbuild.exe -version` prints one line that starts with the major
    // version, e.g. "17.8.3+5e36c52e5". MSBuild lower than 17.8 is
    // refused, MSBuild 17.8+ is accepted; the patch part is ignored.
    private static async Task<Version?> TryReadMsBuildVersionAsync(
        string msBuildPath,
        ProcessProbeAsync processProbe,
        CancellationToken cancellationToken)
    {
        ProcessProbeOutcome outcome;
        try
        {
            outcome = await processProbe(msBuildPath, ["-version", "-nologo", "-noAutoResponse"], workingDirectory: string.Empty, cancellationToken).ConfigureAwait(false);
        }
        // Same shape as TryResolveFromVsWhereAsync: a missing msbuild.exe
        // produces Win32Exception, a locked binary produces IOException, an
        // inconsistent process state produces InvalidOperationException;
        // any of those means "could not read the version", which the
        // caller treats as a candidate miss and falls through to PATH.
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (outcome.ExitCode is not 0 || string.IsNullOrWhiteSpace(outcome.StandardOutput))
        {
            return null;
        }

        // The first line of `-version` output begins with the version string.
        string first = outcome.StandardOutput.Split('\n', 2)[0].Trim();
        int end = 0;
        while (end < first.Length && (char.IsDigit(first[end]) || first[end] == '.'))
        {
            end++;
        }

        if (end is 0)
        {
            return null;
        }

        string leading = first[..end].TrimEnd('.');
        int dots = 0;
        foreach (char c in leading)
        {
            if (c == '.')
            {
                dots++;
            }
        }

        while (dots < 2)
        {
            leading += ".0";
            dots++;
        }

        return Version.TryParse(leading, out Version? parsed) ? parsed : null;
    }

    private static string? WhichOnPath(string fileName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
        {
            return null;
        }

        foreach (string directory in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    // The hard timeout of one probe child (see CreateDefaultProcessProbe).
    private static readonly TimeSpan _processChildTimeout = TimeSpan.FromMinutes(2);

    // The default ProcessProbeAsync: a one-shot child process with
    // redirected stdout / stderr and the same allowlist as BuildProcess.
    // A 2-minute hard timeout (_processChildTimeout, above) is linked to the caller's
    // CancellationToken: on timeout the process tree is killed and the
    // caller treats the outcome as "not found". The seam is here for
    // tests; the production path goes through this delegate.
    //
    // The factory returns the probe as a delegate value (never a method
    // group: RCS1207 forbids it) whose body is the one-shot child process
    // itself: the start, the allowlist, the linked timeouts and the wait.
    private static ProcessProbeAsync CreateDefaultProcessProbe()
    {
        return static async (fileName, arguments, workingDirectory, cancellationToken) =>
        {
            ProcessStartInfo startInfo = new(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory.Length is 0 ? Directory.GetCurrentDirectory() : workingDirectory,
            };
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            // The same environment allowlist the gate uses for `dotnet build`
            // and the project-graph reader (GateEnvironment.ApplyAllowlist).
            // For vswhere / msbuild, the dotnet path is informational only;
            // PATH is rebuilt to the trusted .NET folder plus the system
            // folders, exactly as BuildProcess does.
            GateEnvironment.ApplyAllowlist(startInfo, fileName);

            // The start goes through the shared busy-file retry (#1222): a probe
            // program a forked child still holds open for writing (ETXTBSY) is
            // started again a bounded number of times, each attempt a fresh
            // Process; any other start failure is thrown as before.
            Process? started = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            if (started is null)
            {
                return new ProcessProbeOutcome(ExitCode: 2, StandardOutput: string.Empty, StandardError: $"could not start {fileName}");
            }

            using Process process = started;

            // Link the caller's token with the 2-minute hard timeout. A
            // timeout fires CancellationToken, the wait throws
            // OperationCanceledException, the catch below kills the
            // process tree, and the caller maps the empty stdout to "not
            // found". Linking (rather than Replace) preserves the caller's
            // cancellation: a Ctrl-C still cancels immediately.
            using CancellationTokenSource timeoutCts = new(_processChildTimeout);
            using CancellationTokenSource linkedCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            return await WaitChildAsync(process, timeoutCts, linkedCts.Token, cancellationToken).ConfigureAwait(false);
        };
    }

    // The wait + capture for the default probe. Split out so
    // CreateDefaultProcessProbe stays under the MA0051 60-line cap. The
    // OperationCanceledException
    // branch is the timeout / caller-cancel case: kill the process
    // tree, return "not found" on a timeout (so the caller falls
    // through to the next candidate), rethrow on caller cancellation
    // so the rest of the run stops. Both the WaitForExitAsync and the
    // two ReadToEndAsync calls sit inside the same try so a timeout
    // fired during the stdout/stderr drain is caught here instead of
    // escaping to the caller. The CancellationToken pair lives at the
    // end of the parameter list per CA1068.
    private static async Task<ProcessProbeOutcome> WaitChildAsync(
        Process process,
        CancellationTokenSource timeoutCts,
        CancellationToken linkedToken,
        CancellationToken callerToken)
    {
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linkedToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linkedToken);

        try
        {
            await process.WaitForExitAsync(linkedToken).ConfigureAwait(false);
            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            return new ProcessProbeOutcome(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            if (!callerToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                return new ProcessProbeOutcome(ExitCode: -1, StandardOutput: string.Empty, StandardError: TimeoutMessage(), TimedOut: true);
            }

            throw;
        }
    }

    private static string TimeoutMessage()
        => $"timed out after {_processChildTimeout.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} minutes";
}
