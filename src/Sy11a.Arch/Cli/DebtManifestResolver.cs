namespace Sy11a.Arch.Cli;

// Reads the repository's `architecture.yaml` from the repository root
// the caller resolved (#881, case 0004 R-002): debt checks every
// target's root and requires them all to agree before coming here, so
// the resolver only reads. A missing or invalid manifest is exit 2
// with a `SY-MANIFEST` message; the command does not write anything
// in that case.
internal static class DebtManifestResolver
{
    public static async Task<DebtManifestResolution?> ResolveAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        string manifestPath = Path.Combine(repositoryRoot, "architecture.yaml");
        try
        {
            ManifestLoad manifest = ManifestReader.Read(repositoryRoot);
            return new DebtManifestResolution(manifestPath, repositoryRoot, manifest.Manifest);
        }
        catch (ManifestMissingException missing)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"sy11a-arch: SY-MANIFEST: {missing.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (ManifestInvalidException invalid)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: SY-MANIFEST: {invalid.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }
}
