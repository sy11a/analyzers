namespace Sy11a.Arch.Cli;

// #1419: profile mode's manifest (<ws>/architecture.yaml), read by the
// parent BEFORE the sandboxed restore and load and judged from these bytes.
// The workspace lies outside the repository, so the repository pin does not
// cover it, but it is not out of the sandboxed code's reach: a workspace
// outside $HOME and /tmp (/srv, /var/lib/ci) stays writable under the
// sandbox's `--dev-bind / /`, and a restore or design-time target could
// add an allow rule to it. Reading it first leaves that code nothing to
// change, and the pin holds the file too (ProfileLoad.PinnedWorkspaceFiles),
// so a change made in this run fails the run that made it. The read is the
// link-safe, bounded one of PinnedManifest under the workspace directory:
// anything but a regular file read in full is SY-MANIFEST. A read that
// failed keeps its SY-MANIFEST message for the place the manifest was
// judged before (ArchLoader, after the load), so a load failure is still
// reported first.
internal sealed record ProfileManifestText(string ManifestPath, string? Text, string? MissingMessage)
{
    public static ProfileManifestText Read(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        PinnedManifest read = PinnedManifest.Read(manifestPath, Path.GetDirectoryName(Path.GetFullPath(manifestPath))!);
        return new ProfileManifestText(manifestPath, read.Text, read.Problem);
    }

    // The manifest parsed from the bytes read before the load: a read that
    // failed throws ManifestMissingException with its own message, an
    // invalid manifest ManifestInvalidException, as ManifestReader.ReadFile.
    public ManifestLoad Parse()
    {
        if (Text is null)
        {
            throw new ManifestMissingException(MissingMessage ?? $"could not read architecture.yaml at {ManifestPath}");
        }

        return ManifestReader.Parse(ManifestPath, Text);
    }
}
