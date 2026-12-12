namespace Sy11a.Lint.Report;

// One package on the inject's closure list after resolution: the id/version
// pair from the embedded closure, the policy-copy directory (<run>/policy/
// <id>/<version>/) the inject actually loads from, the verified buildTransitive
// file list (sy11a.analyzers only; empty for every other package), and the
// list of analyzer files the inject loads (also from the policy copy). The
// original package directory in the global packages folder is never handed
// over: the global packages folder is writable by the agent under the gate,
// and a DLL swap between hash and load would otherwise let profile mode fail
// open. InjectPackages copies the verified tree into the policy directory
// first, hashes the copies, and only then fills this record. The buildTransitive
// list is the exact file list the verifying step saw, not a re-enumeration of
// the policy copy (review 3 nit): a future change to the copy layout would not
// silently widen the set the inject loads.
internal sealed record ResolvedPackage(
    PolicyPackage Package,
    string PackageDirectory,
    IReadOnlyList<string> BuildTransitiveFiles,
    IReadOnlyList<string> AnalyzerDlls);
