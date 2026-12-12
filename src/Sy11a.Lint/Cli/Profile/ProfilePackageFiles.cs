namespace Sy11a.Lint.Cli.Profile;

// The checked files of a restored profile package (0006 step 4 plan item 11):
// the on-disk package directory the restore produced, plus the verified
// `profile.globalconfig` text the guard parsed. The overlay is later written
// from this text, never re-read from the package folder (plan item 11: the
// guard is the control, not a hash pin - the bytes the overlay carries must
// be the bytes the guard saw).
internal sealed record ProfilePackageFiles(string PackageDir, string GlobalConfigText);