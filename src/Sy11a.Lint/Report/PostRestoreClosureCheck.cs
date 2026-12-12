using System.Security.Cryptography;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Decision 0009: the hash gate between the restore and the sandboxed build.
// The scan-time trust checks (PackageLocation, PackageSignatureTrust) hash the
// analyzer files only after the build ran, so a file swapped while the restore
// was running would already be loaded by then. This check runs right after the
// restore succeeded and hashes every trusted analyzer file the embedded policy
// closure (PolicyClosure) recorded for the policy's packages and for the
// scope-2 trusted pairs against the copy the restore wrote into the global
// packages folder, so a swap made during the restore - which would otherwise
// persist into the build and the run - is caught before any code from the
// packages is loaded.
//
// Only package directories that exist are checked: a package the restore did
// not write cannot be loaded by the build from the packages folder, so there
// is nothing to close for it here (the build-time swap residual stays with
// PackageSignatureTrust, which re-reads the bytes at scan time).
//
// Like InjectPackages's VerifyCopiedTree / CopyAndHashSubtree in profile
// mode, the check also rejects what the closure does not name: every file
// under the package's analyzers/ folder and under every build*/ folder
// (build/, buildTransitive/, buildMultiTargeting/, ...) must be in the
// embedded set, so a DLL planted next to the listed files during the
// restore is refused ("not in the embedded set") instead of silently loaded
// by the build. The package directory itself, every enumerated file, and
// every listed file must also be link-free: the gate trusts analyzer paths
// by location, so a symlink or reparse point on any component below the
// packages root - the <id> directory, an intermediate folder, or the file
// itself - redirects a hash-checked path to other bytes and must fail
// closed rather than pass by pointing at a verified file. The packages
// root itself may be a link (e.g. ~/.nuget/packages -> /data/nuget):
// IsLinkFree walks every component below the root without following
// links (LinkTarget / ReparsePoint), and "."/".." components and any
// I/O error fail closed. A '\\' in a name on a platform where it is not
// a separator fails closed too. That licence is the HOST-configured
// root's only: when the root handed in is the restore's throwaway
// spelling of it (an effective packages root), VerifyEffectiveRootIsReal
// additionally refuses a link on any part of the path from the throwaway
// root down to the effective root (#962 delta, the Opus final round).
//
// Under --self-policy the gate's own package (sy11a.analyzers) is skipped:
// its files come from this repository's tree, not from the packages folder,
// so hashing them there would only report noise.
internal static class PostRestoreClosureCheck
{
    private const int MaxListedMismatches = 5;
    private const string NupkgMetadataFile = ".nupkg.metadata";

    public static ToolProblem? Verify(PolicyClosure closure, string packagesRoot, bool selfPolicy)
    {
        List<string> mismatches = [];
        foreach (PolicyPackage package in closure.Packages)
        {
            if (selfPolicy && string.Equals(package.Id, "sy11a.analyzers", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            VerifyOnePackage(closure.ExpectedHashes, package.Id, package.Id, package.Version, packagesRoot, mismatches);
        }

        foreach (PolicyPackage p in closure.TrustedPackages)
        {
            VerifyOnePackage(closure.ExpectedHashes, $"{p.Id}/{p.Version}", p.Id, p.Version, packagesRoot, mismatches);
        }

        if (mismatches.Count is 0)
        {
            return null;
        }

        mismatches.Sort(StringComparer.Ordinal);
        int extra = mismatches.Count - MaxListedMismatches;
        string more = extra > 0
            ? $" (+{extra.ToString(System.Globalization.CultureInfo.InvariantCulture)} more)"
            : string.Empty;
        return new ToolProblem("SY-TRUST",
            $"{mismatches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} policy-closure file(s) do not match the embedded closure: "
            + string.Join("; ", mismatches.Take(MaxListedMismatches))
            + more
            + " (checked after the restore, before the sandboxed build; decision 0009)");
    }

    // #962 delta (the Opus final round): the link check ABOVE the
    // effective packages root, run BEFORE Verify. IsLinkFree below walks
    // only the parts BELOW the packages root it is handed - by design,
    // because a HOST-configured root may itself be a link
    // (~/.nuget/packages -> /data/nuget). The covering case's root is a
    // different thing: it is made BY THE RESTORE inside its writable
    // throwaway (<ThrowawayRoot>/.nuget/packages), and a repository
    // target can make any part of that path - `packages`, say - a link
    // to a directory writable from both sandboxes (the repository's
    // obj): the good files then pass the closure check, and in the
    // build the identity ro-bind of the throwaway root protects only
    // the LINK, not its target - a target running before Csc swaps the
    // DLL and puts it back, past this gate and past the report-time
    // reads that follow the effective root. So when the run's root came
    // from the restore's throwaway (RestoreHome.EffectivePackagesRoot
    // set), EVERY part of the path from ThrowawayRoot down to the
    // effective root must be a real directory - the throwaway root
    // itself included - checked without following links (LinkTarget /
    // ReparsePoint), and a link on any component fails closed with
    // SY-TRUST naming the component and both of its spellings, the
    // throwaway's and the $HOME's: a link under the throwaway reopens
    // the swap the identity bind closed, only the restore can have made
    // it (Prepare created the tree as real directories and the seed
    // copied regular files only), and the restore runs before this
    // check, so a legit run never carries one. A part that is missing
    // or not a directory fails the walk closed too (the delta-3
    // minors): the plan made every part of that path a real directory,
    // so a part of it that is not one is itself the deviation the run
    // stops on - not a link-free answer, for the hashes are read
    // THROUGH the path and nothing below a broken part can be vouched
    // for. A '\\' in a name on a platform where it is not a separator,
    // a "."/".." or empty component, and any I/O error fail closed. No
    // effective root - home null, or its EffectivePackagesRoot null
    // (the warm case, a packages root outside $HOME) - answers null
    // before any walk: the host-configured root keeps today's
    // behaviour exactly.
    internal static ToolProblem? VerifyEffectiveRootIsReal(RestoreHome? home)
    {
        if (home is not { EffectivePackagesRoot: { } effectiveRoot })
        {
            return null;
        }

        if (home.ThrowawayRoot is not { } throwawayRoot)
        {
            // Only a hand-built RestoreHome can carry the one without
            // the other - the plan refuses that shape, but the gate
            // runs before the plan is built - so the run stops here
            // rather than hash through a path it cannot walk.
            return new ToolProblem("SY-TRUST",
                $"the restore-home plan carries the effective packages root {effectiveRoot} without the throwaway root; the path down to the effective root cannot be walked for links (decision 0009, #962)");
        }

        return UnwalkablePathProblem(throwawayRoot, effectiveRoot)
            ?? WalkPartsForLinks(throwawayRoot, effectiveRoot, home.Home);
    }

    // The fail-closed preconditions of the walk above: a '\\' in a name
    // on a platform where it is not a separator, or an effective root
    // that does not lie under the throwaway root, each mean the path
    // cannot be walked at all - and the run stops rather than hash
    // through a path it cannot read. The last guard is inverted, so the
    // problem ends the method (RCS1208).
    private static ToolProblem? UnwalkablePathProblem(string throwawayRoot, string effectiveRoot)
    {
        if (!OperatingSystem.IsWindows()
            && (throwawayRoot.Contains('\\', StringComparison.Ordinal) || effectiveRoot.Contains('\\', StringComparison.Ordinal)))
        {
            return new ToolProblem("SY-TRUST",
                $"the path from the throwaway root {throwawayRoot} down to the effective packages root {effectiveRoot} has a '\\' in a name and cannot be walked for links (decision 0009, #962)");
        }

        string root = throwawayRoot.Replace('\\', '/').TrimEnd('/');
        string text = effectiveRoot.Replace('\\', '/');
        if (text.StartsWith(root + "/", TrustRoots.PathComparison))
        {
            return null;
        }

        return new ToolProblem("SY-TRUST",
            $"the effective packages root {effectiveRoot} does not lie under the throwaway root {throwawayRoot}; the path down to it cannot be walked for links (decision 0009, #962)");
    }

    // The walk itself, preconditioned by UnwalkablePathProblem: it
    // starts AT the throwaway root (Prepare created it as a real
    // directory, so the root itself is the restore's first swap
    // opportunity) and keeps the $HOME spelling of each part in step -
    // the throwaway tree mirrors $HOME's three paths - so a refusal can
    // name both spellings. A part that is missing or not a directory,
    // a "."/".." or empty component, and any I/O error fail closed
    // (the delta-3 minors: a broken part is the deviation, not a
    // link-free answer).
    private static ToolProblem? WalkPartsForLinks(string throwawayRoot, string effectiveRoot, string home)
    {
        string root = throwawayRoot.Replace('\\', '/').TrimEnd('/');
        string[] components = effectiveRoot.Replace('\\', '/')[(root.Length + 1)..].Split('/');
        try
        {
            string current = throwawayRoot;
            string homeCurrent = home;
            if (LinkedOrMissingPartProblem(current, homeCurrent, throwawayRoot, effectiveRoot) is { } rootProblem)
            {
                return rootProblem;
            }

            foreach (string component in components)
            {
                if (component.Length is 0 || component is "." or "..")
                {
                    return new ToolProblem("SY-TRUST",
                        $"the path from the throwaway root {throwawayRoot} down to the effective packages root {effectiveRoot} has a '{component}' component and cannot be walked for links (decision 0009, #962)");
                }

                current = Path.Combine(current, component);
                homeCurrent = Path.Combine(homeCurrent, component);
                if (LinkedOrMissingPartProblem(current, homeCurrent, throwawayRoot, effectiveRoot) is { } partProblem)
                {
                    return partProblem;
                }
            }

            return null;
        }
        catch (IOException)
        {
            return WalkFailedProblem(throwawayRoot, effectiveRoot);
        }
        catch (UnauthorizedAccessException)
        {
            return WalkFailedProblem(throwawayRoot, effectiveRoot);
        }
    }

    // The per-part refusal both stops of the walk above share - the
    // throwaway root itself and every component below it: a link is
    // LinkedPartProblem's, a part that is missing or not a directory
    // NotDirectoryPartProblem's, each named at both spellings; null
    // when the part is a real directory and the walk goes on. The last
    // guard is inverted, so the problem ends the method (RCS1208).
    private static ToolProblem? LinkedOrMissingPartProblem(string part, string homePart, string throwawayRoot, string effectiveRoot)
    {
        if (!IsComponentLinkFree(part, out _))
        {
            return LinkedPartProblem(part, homePart, throwawayRoot, effectiveRoot);
        }

        if (Directory.Exists(part))
        {
            return null;
        }

        return NotDirectoryPartProblem(part, homePart, throwawayRoot, effectiveRoot);
    }

    // The one message for a linked part on the path down to the
    // effective root: the part named at BOTH spellings - the throwaway's
    // the walk is on and the $HOME path the build sandbox mounts the
    // throwaway at - with the threat in the ruling's words.
    private static ToolProblem LinkedPartProblem(string part, string homePart, string throwawayRoot, string effectiveRoot)
    {
        return new ToolProblem("SY-TRUST",
            $"the effective packages root {effectiveRoot} is reached from the throwaway root {throwawayRoot} through the link {part} (its $HOME spelling {homePart}); a link under the throwaway reopens the swap the build's identity bind closed - the bind protects the link, not its target - and only the restore can have made it (decision 0009, #962)");
    }

    // The fail-closed answer for a part of the path down to the
    // effective root that is missing or not a directory (the delta-3
    // minors): the part named at BOTH spellings, like the linked-part
    // message above. The plan made every part of that path a real
    // directory, so a part that is not one is itself the deviation -
    // the walk cannot vouch for the path at or below it, and the run
    // stops rather than hash through a path it could not read.
    private static ToolProblem NotDirectoryPartProblem(string part, string homePart, string throwawayRoot, string effectiveRoot)
    {
        return new ToolProblem("SY-TRUST",
            $"the effective packages root {effectiveRoot} is reached from the throwaway root {throwawayRoot} through {part} (its $HOME spelling {homePart}), which is missing or not a directory; the path down to the effective root cannot be walked for links past it, and the run stops rather than hash through a path it cannot read (decision 0009, #962)");
    }

    // The fail-closed answer for a walk that could not be done (an I/O
    // error on a part): the run stops rather than hash through a path it
    // could not read - the same law as IsLinkFree's catch arms.
    private static ToolProblem WalkFailedProblem(string throwawayRoot, string effectiveRoot)
    {
        return new ToolProblem("SY-TRUST",
            $"the path from the throwaway root {throwawayRoot} down to the effective packages root {effectiveRoot} cannot be walked for links (decision 0009, #962)");
    }

    // Per-package driver: builds the package directory path, runs the link
    // check, and dispatches to the three Collect* helpers. Used for the
    // five policy packages (keyId = package.Id, so the helpers match the
    // dictionary keys "<tag> <id> <path>") and for the scope-2 trusted
    // pairs (keyId = "<id>/<version>", the trusted-key shape the closure
    // stored them under; decision 0009 #472). A package directory that does
    // not exist (the restore did not write it) returns early: nothing can
    // be loaded from it here, so there is nothing to close. The "package
    // directory is a link" message uses `id` (the NuGet id) rather than
    // keyId so the policy and trusted paths read the same.
    private static void VerifyOnePackage(
        IReadOnlyDictionary<string, string> expectedHashes,
        string keyId,
        string id,
        string version,
        string packagesRoot,
        List<string> mismatches)
    {
        string dir = Path.Combine(packagesRoot, id.ToLowerInvariant(), version.ToLowerInvariant());
        if (!Directory.Exists(dir))
        {
            return;
        }

        if (!IsLinkFree(dir, packagesRoot))
        {
            mismatches.Add($"{id} {version} package directory is a link");
            return;
        }

        // #611: NuGet writes .nupkg.metadata last, so a folder without it is
        // mid-extraction (a concurrent restore) or was stripped of it. Either
        // way the package stays refused (fail closed, SY-TRUST), but as ONE
        // line instead of one "missing" line per file; a tampered folder
        // without the marker therefore cannot pass. A folder WITH the marker
        // keeps the per-file lines below.
        if (!File.Exists(Path.Combine(dir, NupkgMetadataFile)))
        {
            mismatches.Add($"{id} {version} is incomplete in the packages folder (no {NupkgMetadataFile}): it may have changed during the check; rerun, and if it persists, treat it as a trust problem");
            return;
        }

        CollectMismatches(expectedHashes, keyId, version, dir, packagesRoot, mismatches);
        CollectUnlistedMismatches(expectedHashes, keyId, version, dir, "analyzers", "dll", packagesRoot, mismatches);
        CollectUnlistedBuildDirs(expectedHashes, keyId, version, dir, packagesRoot, mismatches);
    }

    // Hashes every closure entry of one package. The dictionary key is
    // "<tag> <id> <path>" (tag "dll" or "file", path package-relative with
    // '/'), so the id match is ordinal on the second field and the path is
    // the third. For a scope-2 trusted pair the second field carries the
    // trusted key "<id>/<version>" the closure stored the entries under.
    // A path that is not link-free is "is a link"; a missing or unreadable
    // file is "missing"; a file whose SHA-256 differs from the embedded
    // (lowercase) hash is "hash differs".
    private static void CollectMismatches(
        IReadOnlyDictionary<string, string> expectedHashes,
        string id,
        string version,
        string dir,
        string packagesRoot,
        List<string> mismatches)
    {
        foreach ((string key, string expected) in expectedHashes)
        {
            string[] parts = key.Split(' ', 3);
            if (parts.Length is not 3 || !string.Equals(parts[1], id, StringComparison.Ordinal))
            {
                continue;
            }

            string path = Path.Combine(dir, parts[2].Replace('/', Path.DirectorySeparatorChar));
            string file = $"{parts[0]} {id} {version} {parts[2]}";
            if (!IsLinkFree(path, packagesRoot))
            {
                mismatches.Add($"{file} is a link");
                continue;
            }

            if (ListedFileMismatch(file, SingleNameFile.HashBelow(path, packagesRoot), expected, dir) is { } mismatch)
            {
                mismatches.Add(mismatch);
            }
        }
    }

    // One listed file's answer from its one read (SingleNameFile, #1417:
    // the link count and the hash come from the same descriptor, reached
    // from the packages root with no link followed below it, so the
    // IsLinkFree check above has no window before the open): a link at the
    // name or on the way is "is a link", a second name the SecondNameMismatch, a missing or unreadable
    // file "missing", a SHA-256 other than the embedded (lowercase) hash
    // "hash differs"; null when it matches.
    private static string? ListedFileMismatch(string file, SingleNameFileHash read, string expected, string packageDirectory)
    {
        return read.Kind switch
        {
            SingleNameFileKind.Link => $"{file} is a link",
            SingleNameFileKind.SecondName => SecondNameMismatch(file, read.Names, packageDirectory),
            SingleNameFileKind.Hashed when string.Equals(read.Sha256, expected, StringComparison.Ordinal) => null,
            SingleNameFileKind.Hashed => $"{file} hash differs",
            _ => $"{file} missing",
        };
    }

    // #1417, the Opus review's MAJOR: a listed file with a second name. The
    // packages root outlives the run, and a sandbox that does not bind it as
    // a mount of its own (another repository's lint run with another
    // packages folder, a run before #1417, an sy11a-arch run before #1425)
    // reaches it writable through --dev-bind / / and can leave a hard link
    // to a gate-verified file elsewhere on the same mount. The hash below
    // reads the genuine bytes, and a later build target writes through the
    // other name under the build's read-only bind of the root: a swapped
    // analyzer, a false green. Inside the build the root is a read-only
    // mount, so no new link can be made there; refusing a count above one
    // here closes that route, the hard link left BEFORE this check, and only
    // that one. A sandbox that reaches the root writable WHILE this run is
    // between this check and its build can still overwrite a listed file
    // in place (one name, the same inode) or rename another into its place
    // (#1425). sy11a-arch's restore and load no longer can: the root's
    // default place (~/.nuget/packages) lies under their read-only $HOME,
    // and they bind a root NUGET_PACKAGES names outside it read-only
    // (Sy11a.Gate.ToolHostPackagesRoot). Still open: another repository's
    // lint run whose restore or build reaches a shared root writable (one
    // outside $HOME, or the one configured writable root under it, #1033),
    // a root taken from a NuGet.Config (globalPackagesFolder) the
    // arch tool does not read, and an arch run whose environment names
    // another root than this run's. The .nuget throwaway (new each run, its
    // own mount in every sandbox) is checked the same way: a legit restore
    // never leaves a second name on what it extracted.
    private static string SecondNameMismatch(string file, uint names, string packageDirectory)
    {
        string count = names.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"{file} has {count} hard links, so a name outside the packages folder can change it after this check (#1417); "
            + $"clear the package from the packages folder (delete {packageDirectory}, or run `dotnet nuget locals global-packages --clear`) so the restore writes a fresh copy";
    }

    // Whether `path` is link-free below the packages root. The packages root
    // itself may be a link, but a link on any component below it - the <id>
    // directory, an intermediate folder, or the file itself - would let the
    // gate trust a hash-checked path pointing at other bytes, so every
    // component below the root is checked without following links
    // (LinkTarget / ReparsePoint); "."/".." components and any I/O error
    // fail closed. A missing component ends the walk as link-free: nothing
    // below it can be a link, and the caller reports the missing file.
    // A '\\' in a name on a platform where it is not a separator fails
    // closed: folding it to '/' would split the name into components that
    // do not exist and end the walk as link-free at the first one.
    private static bool IsLinkFree(string path, string packagesRoot)
    {
        if (!OperatingSystem.IsWindows() && path.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        string root = packagesRoot.Replace('\\', '/').TrimEnd('/');
        string text = path.Replace('\\', '/');
        if (!text.StartsWith(root + "/", TrustRoots.PathComparison))
        {
            return false;
        }

        string[] components = text[(root.Length + 1)..].Split('/');
        string current = packagesRoot;
        try
        {
            foreach (string component in components)
            {
                if (component.Length is 0 || component is "." or "..")
                {
                    return false;
                }

                current = Path.Combine(current, component);
                if (!IsComponentLinkFree(current, out bool missing))
                {
                    return false;
                }

                if (missing)
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return true;
    }

    // The per-component lstat-style test: false when the component is a link
    // or reparse point; true with `missing` set when it does not exist (a
    // dangling link already returned false via LinkTarget above).
    private static bool IsComponentLinkFree(string current, out bool missing)
    {
        FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
        if (info.LinkTarget is not null)
        {
            missing = false;
            return false;
        }

        if (!info.Exists)
        {
            missing = true;
            return true;
        }

        missing = false;
        return !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    // The unlisted-file scan, mirroring InjectPackages.CopyAndHashSubtree:
    // Directory.EnumerateFiles over one package subtree, paired with
    // Directory.EnumerateDirectories over the same subtree so a linked
    // directory below the scan root is reported ("is a link") the same way
    // a linked file is - the gate trusts analyzer paths by location, so a
    // symlink or reparse point on any directory component below the scan
    // root would redirect every file behind it to other bytes. analyzers/
    // (tag "dll") is always scanned; buildTransitive/ (tag "file") only
    // for the package that has entries there in the embedded set. A file
    // the closure does not name is a mismatch ("not in the embedded set")
    // - a DLL planted next to the listed files during the restore must not
    // pass merely because the listed ones hash correctly. A file whose path
    // is not link-free is "is a link"; the closure path is the key from the
    // subtree root, with '/'. Both enumerations use AttributesToSkip = FileAttributes.None
    // so hidden entries are not silently skipped. An enumeration failure
    // is a mismatch so a locked or unreadable subtree fails closed.
    private static void CollectUnlistedMismatches(
        IReadOnlyDictionary<string, string> expectedHashes,
        string id,
        string version,
        string dir,
        string subDir,
        string tag,
        string packagesRoot,
        List<string> mismatches)
    {
        string root = Path.Combine(dir, subDir);
        if (!Directory.Exists(root))
        {
            return;
        }

        string[] files;
        try
        {
            EnumerationOptions options = new()
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.None,
                IgnoreInaccessible = false,
            };
            string[] dirs = [.. Directory.EnumerateDirectories(root, "*", options)];
            CollectLinkedDirectoryMismatches(dirs, id, version, subDir, tag, root, mismatches);
            files = [.. Directory.EnumerateFiles(root, "*", options)];
        }
        catch (IOException)
        {
            mismatches.Add($"{id} {version} could not enumerate {subDir}");
            return;
        }
        catch (UnauthorizedAccessException)
        {
            mismatches.Add($"{id} {version} could not enumerate {subDir}");
            return;
        }

        foreach (string path in files)
        {
            CollectUnlistedOneFile(expectedHashes, id, version, root, subDir, tag, path, packagesRoot, mismatches);
        }
    }

    // Whether every directory below the scan root is link-free below itself.
    // A directory whose new DirectoryInfo(d).LinkTarget is not null or whose
    // attributes carry FileAttributes.ReparsePoint is reported ("is a link")
    // with the subtree-relative path joined with '/', mirroring the
    // per-file "is a link" message above: a link directory redirects the
    // subtree behind it to other bytes, so the gate fails closed regardless
    // of what EnumerateFiles happened to find there.
    private static void CollectLinkedDirectoryMismatches(
        string[] dirs,
        string id,
        string version,
        string subDir,
        string tag,
        string root,
        List<string> mismatches)
    {
        foreach (string d in dirs)
        {
            DirectoryInfo info = new(d);
            if (info.LinkTarget is null && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            string relative = Path.GetRelativePath(root, d).Replace('\\', '/');
            mismatches.Add($"{tag} {id} {version} {subDir}/{relative} is a link");
        }
    }

    // The per-file half of CollectUnlistedMismatches. The key is
    // "<tag> <id> <subDir>/<relative path with '/'>" - the same shape the
    // embedded set uses (InjectPackages.CopyAndHashOneFile builds the same
    // key from the subtree root); the message path keeps the '/' spelling.
    private static void CollectUnlistedOneFile(
        IReadOnlyDictionary<string, string> expectedHashes,
        string id,
        string version,
        string root,
        string subDir,
        string tag,
        string path,
        string packagesRoot,
        List<string> mismatches)
    {
        string relativePath = Path.GetRelativePath(root, path);
        if (!OperatingSystem.IsWindows() && relativePath.Contains('\\', StringComparison.Ordinal))
        {
            mismatches.Add($"{tag} {id} {version} {subDir}/{relativePath} has a backslash in a name");
            return;
        }

        string relative = relativePath.Replace('\\', '/');
        string closurePath = $"{subDir}/{relative}";
        if (!IsLinkFree(path, packagesRoot))
        {
            mismatches.Add($"{tag} {id} {version} {closurePath} is a link");
            return;
        }

        if (expectedHashes.ContainsKey($"{tag} {id} {closurePath}"))
        {
            return;
        }

        mismatches.Add($"{tag} {id} {version} {closurePath} not in the embedded set");
    }

    // Lists the package's top-level build*/ directories (build/,
    // buildTransitive/, buildMultiTargeting/, ...) and rejects unlisted
    // files in each one. Mirrors CollectUnlistedMismatches for analyzers/
    // but walks every build*/ folder: a DLL or props file planted in any
    // build folder during the restore must not pass merely because the
    // listed ones hash correctly. The tag depends on the folder (TagFor):
    // buildTransitive/ of sy11a.analyzers keeps the "file" tag used by the
    // legacy closure shape, every other folder uses the generic "msbuild"
    // tag. An enumeration failure is a mismatch so a locked or unreadable
    // directory tree fails closed.
    private static void CollectUnlistedBuildDirs(
        IReadOnlyDictionary<string, string> expectedHashes,
        string id,
        string version,
        string dir,
        string packagesRoot,
        List<string> mismatches)
    {
        string[] directories;
        try
        {
            directories = [.. Directory.GetDirectories(dir)];
        }
        catch (IOException ex)
        {
            mismatches.Add($"{id} {version} build folders cannot be listed: {ex.Message}");
            return;
        }
        catch (UnauthorizedAccessException ex)
        {
            mismatches.Add($"{id} {version} build folders cannot be listed: {ex.Message}");
            return;
        }

        Array.Sort(directories, StringComparer.Ordinal);
        foreach (string buildDir in directories)
        {
            string buildDirName = Path.GetFileName(buildDir);
            if (!buildDirName.StartsWith("build", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CollectUnlistedMismatches(expectedHashes, id, version, dir, buildDirName, TagFor(id, buildDirName), packagesRoot, mismatches);
        }
    }

    // The tag for an unlisted file in a build*/ folder: "file" for the
    // sy11a.analyzers buildTransitive/ entries the legacy closure shape
    // lists, "msbuild" for every other folder (build/, buildMultiTargeting/,
    // ...). The id match is ordinal-ignore-case; the folder match is
    // ordinal.
    private static string TagFor(string id, string buildDirName)
    {
        if (string.Equals(id, "sy11a.analyzers", StringComparison.OrdinalIgnoreCase)
            && string.Equals(buildDirName, "buildTransitive", StringComparison.Ordinal))
        {
            return "file";
        }

        return "msbuild";
    }

    // Same read shape InjectPolicy.ComputeSha256OrNull uses: open the file,
    // hash the stream, lowercase hex; any read failure (missing, locked,
    // unreadable) is null and the caller reports the file as missing.
    // Internal so ToolTargetsManifest.Verify can read the runtime SHA-256 of
    // a targets file at the same directory the build will import.
    internal static string? HashFileOrNull(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
