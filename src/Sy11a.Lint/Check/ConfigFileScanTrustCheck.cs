using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Per issue #549: every AnalyzerConfigFile the compiler received is re-hashed at
// scan time. In dotnet mode the scan hash must match the compile-time SHA-256
// the live logger recorded; msbuild mode skips the compile-time half because
// the binlog replay has no compile-time hashes. Fails closed with SY-TRUST.
// Per #572 the hashed bytes are also the parsed bytes: Verify fills the
// ConfigFileSnapshot the config-file scan and the generated-editorconfig checks
// read from, so those checks decide with exactly the bytes this gate accepted.
// Per #591 the snapshot also carries that hash, so the later trust decisions
// compare the compiler's bytes instead of reading the disk a second time.
// The READ follows the run's effective packages root (M-3, #962): a config
// file inside the packages folder - the policy package's buildTransitive
// globalconfig - is recorded at the $HOME spelling the sandbox mounted, and
// when the restore wrote the packages into the .nuget throwaway, the bytes on
// the host live at the throwaway's spelling; the RECORDED path (snapshot key,
// compile-time hash lookup, failure message) stays the compiler's own
// spelling. Own type so CheckPipeline stays under the coupling cap. Residual:
// a same-user process that swaps the file inside the compile window and
// restores it before TaskFinished still slips past; only a sandbox closes that.
internal static class ConfigFileScanTrustCheck
{
    // Hashes each entry of `project.ConfigFiles` once per scan (the per-path cache
    // de-duplicates the shared files every project sees) and refuses a file that
    // is gone, unreadable, or no longer matches the compile-time hash. In dotnet
    // mode the `unstable` marker never equals a real hash. An empty file passes
    // only when its hash matches the recorded one. The bytes it hashes are the
    // ones it adds to `snapshot`, so the scan parses exactly what was checked
    // (#572); a file that could not be read lands in neither. `trust` (null for
    // the pre-M-3 callers and the small tests) maps each recorded path under the
    // host's packages root to its effective-root spelling before the read.
    internal static ToolProblem? Verify(IReadOnlyList<CompiledProject> projects, bool requireCompileTimeHashes, ConfigFileSnapshot snapshot, TrustRoots? trust = null)
    {
        Dictionary<string, string?> nowHashes = [with(StringComparer.Ordinal)];
        List<string> failures = [];

        foreach (CompiledProject project in projects)
        {
            string projectLabel = project.ProjectPath ?? project.ProjectName;
            foreach (string path in project.ConfigFiles)
            {
                string? reason = FailureReason(NowHash(nowHashes, snapshot, path, trust), requireCompileTimeHashes, project.InputFileHashes, path);
                if (reason is null)
                {
                    continue;
                }

                failures.Add(FailureRow(path, projectLabel, project.TargetFramework, reason));
            }
        }

        return ToTrustProblem("config files the compiler received could not be checked: ", failures);
    }

    // The failure row and the SY-TRUST problem this check and
    // PackageConfigSnapshotCheck build (#1283 fold of the SYA1201 clone
    // the mirrored shape had become): one formatter both checks call,
    // so the two problems stay greppable the same way and the
    // neutraliser sits in one place.
    internal static string FailureRow(string path, string projectLabel, string targetFramework, string reason)
        => $"'{path}' for {projectLabel} ({targetFramework}): {reason}";

    // #1283 minor 4: the rows quote config paths, project labels and
    // target frameworks the build reported, so the whole message is
    // neutralised once here - CheckCommand writes it raw to stderr.
    internal static ToolProblem? ToTrustProblem(string prefix, List<string> failures)
    {
        if (failures.Count is 0)
        {
            return null;
        }

        return new ToolProblem("SY-TRUST",
            UntrustedSpellingNote.Neutralise(prefix + string.Join("; ", failures)));
    }

    // Decides whether one config file passes the scan-time trust gate: null when it does,
    // otherwise the reason text ("is missing or unreadable at scan time", "has no
    // compile-time hash", or the changed-after-compile detail) with no file-system access.
    internal static string? FailureReason(string? nowHash, bool requireCompileTimeHashes, IReadOnlyDictionary<string, string> inputFileHashes, string path)
    {
        if (nowHash is null)
        {
            return "is missing or unreadable at scan time";
        }

        if (!requireCompileTimeHashes)
        {
            return null;
        }

        if (!inputFileHashes.TryGetValue(path, out string? compileTimeHash))
        {
            return "has no compile-time hash";
        }

        if (string.Equals(compileTimeHash, nowHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"changed after the compile (compile-time SHA-256 {compileTimeHash}, now {nowHash})";
    }

    // Hashes `path` once per scan and caches the result under the same path key.
    // On a cache miss it reads the file once and both snapshots and hashes that
    // same array (#572, #591: the snapshot carries the hash, so the bytes are
    // hashed once), so the report parses and trusts exactly the bytes the trust
    // gate accepted; bytes that could not be read produce a null hash and no
    // entry. The bytes are read at the path's EFFECTIVE packages-root spelling
    // (M-3, #962: a recorded path under the host's packages root maps to the
    // throwaway's spelling of it - a null `trust` reads the recorded path
    // itself), while every key - the cache, the snapshot, the compile-time hash
    // lookup in FailureReason - stays the recorded, compiler-spelled path.
    private static string? NowHash(Dictionary<string, string?> cache, ConfigFileSnapshot snapshot, string path, TrustRoots? trust)
    {
        if (!cache.TryGetValue(path, out string? nowHash))
        {
            byte[]? content = TryRead(trust is null ? path : trust.ToEffectivePackagesRootSpelling(path));
            if (content is null)
            {
                nowHash = null;
            }
            else
            {
                snapshot.Add(path, content);
                nowHash = snapshot.TryGetHash(path, out string? hash) ? hash : null;
            }

            cache[path] = nowHash;
        }

        return nowHash;
    }

    // The one read of the file's bytes per scan; null when the file is gone or
    // unreadable, with the four-catch shape of CompileInputHashes.TryHash so the
    // same set of failures maps to the same null. The caller hashes these exact
    // bytes and hands them to the report (#572).
    private static byte[]? TryRead(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}