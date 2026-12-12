namespace Sy11a.Arch.Cli;

// One row of the jscpd pin table: the asset name, the executable name inside the tarball,
// and the SHA-256 of each. Tarball hashes are taken from the release's `checksums.txt`;
// executable hashes were measured by the orchestrator on 2026-10-13 from the verified
// tarballs.
internal sealed record JscpdPlatform(
    string Id,
    string Asset,
    string Executable,
    string TarballSha256,
    string ExecutableSha256);