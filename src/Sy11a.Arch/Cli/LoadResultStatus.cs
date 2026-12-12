namespace Sy11a.Arch.Cli;

// The child's answer (#1369 S2b): Ok goes with exit 0, Failed with exit 2.
// Any other pairing is an inconsistent answer, refused as SY-SANDBOX.
internal enum LoadResultStatus
{
    Ok,
    Failed,
}
