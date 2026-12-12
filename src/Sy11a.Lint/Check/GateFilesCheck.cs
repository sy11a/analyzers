using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// #1369: the gate's own files the sandboxed build loads, hash-checked right
// before the build (BuildSandboxStage.PrepareAsync, after the restore and
// the post-restore closure check). The build loads the evidence logger
// (Sy11a.Gate.BuildLogger.dll and the Sy11a.Gate.dll it depends on, from the
// tool's own directory: R-027, the logger IS the evidence), imports the
// gate's targets and, in profile mode, the inject's policy copies and the
// gate-written config copies. A forged one forges the run: a logger that
// writes the evidence the SARIF is cross-checked against, a targets file
// that drops the ErrorLog, a policy copy that turns the analyzers off. So
// each is compared with what the gate itself recorded before any
// repository code ran - the tool files with the manifest embedded at build
// time (tool-targets.txt, ToolTargetsManifest), the policy copies with the
// embedded policy closure (the same key InjectPackages verified them
// under), the config copies with the hash their writer recorded - and a
// mismatch is a tool problem (SY-TRUST, or SY-MANIFEST for a manifest the
// tool lacks), exit 2, never a pass. The files are bound read-only in the
// graph read's, the restore's and the build's sandboxes; this check is
// what makes a change that reached them anyway (a plant from an earlier,
// unsandboxed step) fail the run instead of being loaded.
internal static class GateFilesCheck
{
    private const string LintTargetsFileName = "sy11a-lint.targets";
    private const string InjectTargetsFileName = "sy11a.inject.targets";

    // The logger and the one assembly it loads from its own directory.
    private static readonly string[] _loggerFiles = ["Sy11a.Gate.BuildLogger.dll", "Sy11a.Gate.dll"];

    internal static ToolProblem? Verify(BuildRequest request)
        => VerifyLogger() ?? VerifyTargets(request.TargetsPath) ?? VerifyRecordedCopies(request) ?? VerifyPolicyCopies(request.Policy);

    private static ToolProblem? VerifyLogger()
    {
        foreach (string fileName in _loggerFiles)
        {
            if (VerifyToolFile(AppContext.BaseDirectory, fileName) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    // The targets file the build imports (the per-run copy in a 0001 run,
    // the tool directory's inject targets in profile mode), and the other
    // targets file of the pair. The inject targets import sy11a-lint.targets
    // from their own directory with no condition, so next to them it is
    // verified always: a missing one is SY-TRUST (the review's MAJOR 1: a
    // dangling link there, skipped, was imported once the build made its
    // target). The other direction is optional: the sibling is skipped only
    // when its name is not in the directory at all (NotFound, ENOENT); a
    // link there, dangling or not, is refused as any gate file's link is.
    private static ToolProblem? VerifyTargets(string targetsPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(targetsPath))!;
        string fileName = Path.GetFileName(targetsPath);
        if (VerifyToolFile(directory, fileName) is { } problem)
        {
            return problem;
        }

        return string.Equals(fileName, InjectTargetsFileName, StringComparison.Ordinal)
            ? VerifyToolFile(directory, LintTargetsFileName)
            : VerifyToolFile(directory, string.Equals(fileName, LintTargetsFileName, StringComparison.Ordinal) ? InjectTargetsFileName : LintTargetsFileName, optional: true);
    }

    // One tool file against the embedded manifest, from its one read
    // (ReadOnce): a link or a second name is refused first. An optional
    // file whose name is not there (NotFound) is no problem.
    private static ToolProblem? VerifyToolFile(string directory, string fileName, bool optional = false)
    {
        string path = Path.Combine(directory, fileName);
        SingleNameFileHash read = SingleNameFile.Hash(path);
        if (optional && read.Kind is SingleNameFileKind.NotFound)
        {
            return null;
        }

        (ToolProblem? refused, string? hash) = Judge(path, read);
        return refused ?? ToolTargetsManifest.VerifyEmbeddedHash(directory, fileName, hash);
    }

    // #1417: a gate file is read once (SingleNameFile): opened without
    // following a link at its name, its link count read from that same
    // descriptor, and its hash from the same descriptor, so no window
    // between the count and the hash lets another name or a swapped link
    // change what is judged. A link at the name or a second name is the
    // refusal; otherwise the hash (null: missing or unreadable) for the
    // caller's own comparison.
    private static (ToolProblem? Refused, string? Hash) ReadOnce(string path) => Judge(path, SingleNameFile.Hash(path));

    // A read's answer: the link and the second-name refusals, else the hash
    // (null for every other kind, NotFound included: missing).
    private static (ToolProblem? Refused, string? Hash) Judge(string path, SingleNameFileHash read)
    {
        return read.Kind switch
        {
            SingleNameFileKind.SecondName => (SecondNameProblem(path, read.Names), null),
            SingleNameFileKind.Link => (LinkProblem(path), null),
            _ => (null, read.Sha256),
        };
    }

    // #1417, the Opus review's MAJOR: a gate file the build loads with a
    // second name (a hard link) is refused before its hash is judged. The
    // hash reads the genuine bytes, and code that can write through the other
    // name - one a sandbox that reached the file's mount writable left
    // behind - changes what the build loads after this check, under the
    // build's read-only bind of the file: a false green. A gate file has no
    // business having a second name (the gate writes or installs each one
    // as a single file); SY-TRUST, never skipped.
    private static ToolProblem SecondNameProblem(string path, uint names)
    {
        return new ToolProblem("SY-TRUST",
            $"the gate file {path} the build loads has {names.ToString(System.Globalization.CultureInfo.InvariantCulture)} hard links, so another name can change it after this check; "
            + "remove the other names (find -samefile) and rerun, reinstalling sy11a-lint when the file is one of its own (decision 0009, #1417)");
    }

    // #1417: a gate file whose own name is a symbolic link is refused, never
    // followed - the link's target is not the file the gate wrote or
    // installed, and the link can be pointed elsewhere after this check.
    private static ToolProblem LinkProblem(string path)
    {
        return new ToolProblem("SY-TRUST",
            $"the gate file {path} the build loads is a symbolic link, so the check does not follow it; "
            + "replace the link with the file itself and rerun, reinstalling sy11a-lint when the file is one of its own (decision 0009, #1417)");
    }

    // The profile mode's gate-written copies whose writer recorded the hash
    // of the bytes it wrote - the inject props the build imports among them;
    // null outside profile mode (no path). A path without its recorded hash
    // is a copy the gate cannot vouch for: SY-TRUST, never skipped.
    private static ToolProblem? VerifyRecordedCopies(BuildRequest request)
    {
        (string? Path, string? Hash)[] copies =
        [
            (request.InjectFile, request.InjectFileHash),
            (request.InjectGlobalConfigPath, request.InjectGlobalConfigHash),
            (request.InjectDemotedMainConfigPath, request.InjectDemotedMainConfigHash),
            (request.InjectDemotedTestProjectsConfigPath, request.InjectDemotedTestProjectsConfigHash),
            (request.InjectBannedSymbolsCopyPath, request.InjectBannedSymbolsCopyHash),
            (request.InjectProfileConfigPath, request.InjectProfileConfigHash),
        ];
        foreach ((string? path, string? hash) in copies)
        {
            if (path is null)
            {
                continue;
            }

            // An empty path names no file the gate wrote (and cannot be
            // hashed): the same SY-TRUST as a missing or changed copy.
            if (path.Length is 0)
            {
                return new ToolProblem("SY-TRUST", "a gate copy the build loads is recorded with an empty path; the gate cannot vouch for a file it cannot name");
            }

            (ToolProblem? refused, string? actual) = ReadOnce(path);
            if (refused is not null)
            {
                return refused;
            }

            if (string.IsNullOrEmpty(hash) || !string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))
            {
                return new ToolProblem("SY-TRUST", $"the gate's copy {path} changed after the gate wrote it; the build would load a file the gate did not write");
            }
        }

        return null;
    }

    // The policy copies under the run's policy root against the embedded
    // closure, under the key InjectPackages verified each one with
    // ("<tag> <id> <package-relative path>"). Null outside profile mode.
    private static ToolProblem? VerifyPolicyCopies(PolicyResolution? policy)
    {
        if (policy is null)
        {
            return null;
        }

        (PolicyClosure? closure, ToolProblem? manifestProblem) = PostRestoreClosureGate.ReadEmbeddedClosure();
        if (closure is null)
        {
            return manifestProblem;
        }

        foreach (ResolvedPackage package in policy.Packages)
        {
            if (VerifyPackageCopy(package, closure.ExpectedHashes) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static ToolProblem? VerifyPackageCopy(ResolvedPackage package, IReadOnlyDictionary<string, string> expected)
    {
        foreach ((string tag, IReadOnlyList<string> files) in new[] { ("dll", package.AnalyzerDlls), ("file", package.BuildTransitiveFiles) })
        {
            foreach (string file in files)
            {
                (ToolProblem? refused, string? actual) = ReadOnce(file);
                if (refused is not null)
                {
                    return refused;
                }

                string relative = Path.GetRelativePath(package.PackageDirectory, file).Replace('\\', '/');
                string key = $"{tag} {package.Package.Id} {relative}";
                if (!expected.TryGetValue(key, out string? hash)
                    || !string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))
                {
                    return new ToolProblem("SY-TRUST",
                        $"{package.Package.Id} {package.Package.Version}: the policy copy {file} does not match the hash sy11a-lint was built with");
                }
            }
        }

        return null;
    }
}
