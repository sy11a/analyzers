namespace Sy11a.Lint.Report;

// One package on the inject's closure list: its id and exact version. The
// package directory, the list of analyzer DLLs and the buildTransitive
// directory are filled at resolution time (InjectPackages) - the build-time
// embed only carries the id/version pairs.
internal sealed record PolicyPackage(string Id, string Version);