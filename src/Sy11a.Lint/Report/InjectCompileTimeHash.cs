using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The Csc task only reads an AnalyzerConfigFiles input once - at compile time -
// and the live build logger records the SHA-256 of every such input on
// `CompiledProject.InputFileHashes` (the same key shape as
// `CompiledProject.ConfigFiles`, issue #478). When the live build runs through
// the dotnet host with `hashInputs` on, `InjectPolicy.RequireCompileTimeHashes`
// is true; the trust methods for the inject's own config files then refuse a
// file the compiler never saw with those exact bytes, closing the residual a
// build that swaps the file inside the compile window could otherwise leave.
// A missing entry fails closed (no exempt path: a build that drops the file
// still produces a hash from the empty file the compiler actually read, so the
// recorded key is still present, and a build that never recorded one never had
// the file to begin with). The compile-time hash proves the compiler read the
// validated bytes; the residual is a swap inside the compile window that is
// restored before the task ends - only a sandbox closes that.
internal static class InjectCompileTimeHash
{
    public static bool Matches(CompiledProject project, string configFile, string recordedHash, InjectPolicy inject)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(inject);

        if (!inject.RequireCompileTimeHashes)
        {
            return true;
        }

        return !string.IsNullOrEmpty(recordedHash)
            && project.InputFileHashes.TryGetValue(configFile, out string? hash)
            && !string.IsNullOrEmpty(hash)
            && string.Equals(hash, recordedHash, StringComparison.OrdinalIgnoreCase);
    }

    // The recorded (writer-side) hash of an inject package file or demoted copy, looked up the same way the trust
    // methods do (by the resolved real path), then Matches.
    public static bool MatchesRecorded(CompiledProject project, string path, InjectPolicy inject)
    {
        if (!inject.RequireCompileTimeHashes)
        {
            return true;
        }

        if (PathHelper.ResolveFinal(path) is not { } resolved)
        {
            return false;
        }

        string recorded = string.Empty;
        if (inject.VerifiedFiles.TryGetValue(resolved, out string? fromFiles))
        {
            recorded = fromFiles;
        }
        else if (inject.VerifiedDemotedConfigPaths.TryGetValue(resolved, out string? fromDemoted))
        {
            recorded = fromDemoted;
        }

        return Matches(project, path, recorded, inject);
    }
}
