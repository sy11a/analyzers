namespace Sy11a.Lint.Tests;

/// <summary>
/// A link cycle for the tests that spell a path through one (#815): no such path can be resolved.
/// </summary>
internal static class LinkCycle
{
    /// <summary>
    /// Makes <c>parent/a</c> and <c>parent/b</c> link to each other and returns <c>parent/a</c>; a path below it cycles.
    /// Skips the test on Windows, where creating a symbolic link needs privileges.
    /// </summary>
    public static string In(string parent)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = Directory.CreateSymbolicLink(Path.Combine(parent, "a"), Path.Combine(parent, "b"));
        _ = Directory.CreateSymbolicLink(Path.Combine(parent, "b"), Path.Combine(parent, "a"));
        return Path.Combine(parent, "a");
    }
}
