using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The /run/user rule of the sandbox bind check (decision 0009): nothing under /run/user is NuGet input, and a link under /tmp
/// that points there is refused too. Uses the user's real runtime directory (XDG_RUNTIME_DIR), which is process-global state,
/// so this is not a small test; Linux only.
/// </summary>
public sealed class SandboxBindValidatorRunUserTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-bindrun-" + Guid.NewGuid().ToString("N"));
    private string? _runtimeBase;

    public SandboxBindValidatorRunUserTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        DeleteIfThere(_runtimeBase);
    }

    private static void DeleteIfThere(string? directory)
    {
        if (directory is null)
        {
            return;
        }

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void DirectoryUnderRunUser_Throws()
    {
        RequireLinux();
        string directory = Directory.CreateDirectory(Path.Combine(RuntimeBase(), "feed")).FullName;

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory]));

        Assert.Contains("/run/user", ex.Message, StringComparison.Ordinal);
        Assert.Contains("not NuGet input", ex.Message, StringComparison.Ordinal);
    }

    // Resolve-and-refuse: the link itself is a directory under /tmp, which is plausible, but what it points at is not for the build.
    [Fact]
    public void LinkUnderTmpToADirectoryUnderRunUser_Throws()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(RuntimeBase(), "feed")).FullName;
        string link = Path.Combine(_root, "feed-link");
        _ = Directory.CreateSymbolicLink(link, target);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link]));

        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts are Linux only.");

    // A fresh directory under the user's runtime directory (/run/user/<uid>), removed on dispose; the test is skipped where there is none.
    private string RuntimeBase()
    {
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        Assert.SkipUnless(runtime?.StartsWith("/run/user/", StringComparison.Ordinal) is true && Directory.Exists(runtime), "XDG_RUNTIME_DIR is not set to a /run/user directory.");
        _runtimeBase = Path.Combine(runtime, "sy11a-bindrun-" + Guid.NewGuid().ToString("N"));
        try
        {
            return Directory.CreateDirectory(_runtimeBase).FullName;
        }
        catch (UnauthorizedAccessException)
        {
            _runtimeBase = null;
            Assert.Skip("The runtime directory is not writable.");
            throw;
        }
    }
}
