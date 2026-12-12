namespace Sy11a.Opsec.Inputs;

// One entry of `git ls-files -s -z` (ScanLoad): the mode as git prints it (octal), the full
// object id, the stage (0 for a resolved path, 1 to 3 for an unmerged one) and the
// repository-relative path, '/'-separated, exactly as git printed it.
internal sealed record IndexEntry(string Mode, string Oid, int Stage, string Path)
{
    // A gitlink (a submodule): skipped and counted in the header (R-003).
    public bool IsGitlink => Mode is "160000";

    // A symbolic link: its blob is its target path, not file content - the shared reader
    // refuses it as such (GitObjects.EnsureBlobReadable) - so the scan reads the blob
    // itself, the target text, through its own entry (never following the link on disk)
    // and counts it in the header.
    public bool IsSymbolicLink => Mode is "120000";
}
