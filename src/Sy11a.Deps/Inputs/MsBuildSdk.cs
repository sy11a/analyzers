namespace Sy11a.Deps.Inputs;

// One SDK name a project or props file declares (review
// 2026-10-27): the root `Project`'s `Sdk` attribute — several separated
// by `;` — an `Sdk` element's `Name`, or an `Import`'s `Sdk`, with any
// `/version` suffix already stripped, which is the bare name the
// resolver's allowlist carries or refuses. The file and the line are
// where the name is written; MSBuild resolves the SDK's props and
// targets into the evaluation as imports the gate does not open, so an
// SDK off the allowlist is the one problem that names it.
internal sealed record MsBuildSdk(string Name, string Path, int Line);
