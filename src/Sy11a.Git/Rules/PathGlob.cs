namespace Sy11a.Git.Rules;

// The house glob matcher, on the shared implementation (Sy11a.Gate.PathGlob,
// in the Gate layer): the matcher moved down to the shared library when the
// opsec gate's allowPaths entries (case 0013 R-030) began asking the same
// question of the same globs. This name stays the git gate's own word for it,
// the way a gate binds the shared report writer (GateReportWriter, SYA0103):
// the rules below and the gate's own tests read the matcher through the
// gate's face and stay decoupled from the shared type.
internal static class PathGlob
{
    // Whether the glob names the path.
    public static bool IsMatch(string glob, string path) => Sy11a.Gate.PathGlob.IsMatch(glob, path);

    // Whether one of the globs of the settings names the path. A glob
    // written `./x` or `/x` names the repository-relative `x`.
    public static bool AnyMatch(IReadOnlyList<string> globs, string path) => Sy11a.Gate.PathGlob.AnyMatch(globs, path);

    // A settings path written `./x` or `/x` names the repository-relative `x`.
    internal static string FromRoot(string path) => Sy11a.Gate.PathGlob.FromRoot(path);
}
