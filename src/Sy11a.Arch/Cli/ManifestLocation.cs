namespace Sy11a.Arch.Cli;

// The manifest's home (case 0006 R-050): `<repositoryRoot>/architecture.yaml`
// outside profile mode, `<ws>/architecture.yaml` in profile mode. The two
// reads share one definition through `ManifestReader.ReadFile`, so the
// file-system exceptions and the parse-error messages are the same shape.
internal static class ManifestLocation
{
    public static string PathFor(string repositoryRoot, string? workspaceFullPath)
    {
        string home = workspaceFullPath ?? repositoryRoot;
        return Path.Combine(home, "architecture.yaml");
    }
}