namespace Sy11a.Gate.Tests;

/// <summary>
/// The repository the target-link tests of the gates share (#881, #927): linked into the test projects of the gates, so that the plant and the
/// wording of the refusal are pinned once.
/// </summary>
internal static class TargetLinkRepository
{
    /// <summary>
    /// Plants a repository root (a <c>.git</c> directory), a real folder <c>real/sub</c> and a link <c>link</c> to <c>real</c>, all inside
    /// <paramref name="root"/>; returns the link. Skips where a symbolic link cannot be made without privileges (Windows).
    /// </summary>
    public static string PlantFolderLink(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = Directory.CreateDirectory(Path.Combine(root, ".git"));
        _ = Directory.CreateDirectory(Path.Combine(root, "real", "sub"));
        string link = Path.Combine(root, "link");
        _ = Directory.CreateSymbolicLink(link, Path.Combine(root, "real"));
        return link;
    }

    /// <summary>
    /// The refusal on stderr: the tool's name, then each of the names (the link, the spelled target).
    /// </summary>
    public static void AssertRefusalNames(string tool, string error, params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        Assert.Contains(tool + ":", error, StringComparison.Ordinal);
        foreach (string name in names)
        {
            Assert.Contains(name, error, StringComparison.Ordinal);
        }
    }
}
