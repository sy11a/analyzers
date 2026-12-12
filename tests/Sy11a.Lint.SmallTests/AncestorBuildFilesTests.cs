using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The walked-up build files the sandbox's closed tmpfs would hide (decision 0009): found by walking up from a start directory,
/// kept only under /tmp or /run (/run/user before #1465). Real directories; Linux only, because the mounts and the casing rules are.
/// </summary>
public sealed class AncestorBuildFilesTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-ancestors-" + Guid.NewGuid().ToString("N"));
    private readonly string _outside = Path.Combine("/dev/shm", "sy11a-ancestors-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        DeleteIfThere(_root);
        DeleteIfThere(_outside);
    }

    private static void DeleteIfThere(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        Directory.Delete(directory, recursive: true);
    }

    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    [InlineData("Directory.Build.rsp")]
    [InlineData("Directory.Solution.props")]
    [InlineData("Directory.Solution.targets")]
    [InlineData("global.json")]
    [InlineData("nuget.config")]
    [InlineData("NuGet.config")]
    [InlineData("NuGet.Config")]
    [InlineData(".editorconfig")]
    [InlineData(".globalconfig")]
    public void FileTwoLevelsUp_IsFound(string name)
    {
        RequireLinux();
        string start = Directory.CreateDirectory(Path.Combine(_root, "a", "b")).FullName;
        string file = Path.Combine(_root, name);
        File.WriteAllText(file, "x");

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([start]));

        Assert.Equal([file], found);
    }

    [Fact]
    public void EveryCasingOfNuGetConfig_IsFoundWhereItSits()
    {
        RequireLinux();
        string start = Directory.CreateDirectory(Path.Combine(_root, "a", "b", "c")).FullName;
        string lower = Path.Combine(_root, "nuget.config");
        string mixed = Path.Combine(_root, "a", "NuGet.config");
        string camel = Path.Combine(_root, "a", "b", "NuGet.Config");
        foreach (string file in new[] { lower, mixed, camel })
        {
            File.WriteAllText(file, "x");
        }

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([start]));

        Assert.Equal([camel, mixed, lower], found);
    }

    [Fact]
    public void AnUnknownCasingOrName_IsNotFound()
    {
        RequireLinux();
        string start = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        File.WriteAllText(Path.Combine(_root, "directory.build.props"), "x");
        File.WriteAllText(Path.Combine(_root, "NUGET.CONFIG"), "x");
        File.WriteAllText(Path.Combine(_root, "Directory.Other.props"), "x");

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([start]));

        Assert.Empty(found);
    }

    [Fact]
    public void FileInTheStartDirectory_IsFoundBeforeTheOnesAbove()
    {
        RequireLinux();
        string start = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        string near = Path.Combine(start, "Directory.Build.props");
        string far = Path.Combine(_root, "Directory.Build.props");
        File.WriteAllText(near, "x");
        File.WriteAllText(far, "x");

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([start]));

        Assert.Equal([near, far], found);
    }

    [Fact]
    public void FilesOutsideTheMounts_AreNotReturned()
    {
        RequireLinux();
        Assert.SkipUnless(Directory.Exists("/dev/shm"), "/dev/shm is the directory outside the mounts this test writes to.");
        string start = Directory.CreateDirectory(Path.Combine(_outside, "a", "b")).FullName;
        File.WriteAllText(Path.Combine(_outside, "Directory.Build.props"), "x");
        File.WriteAllText(Path.Combine(_outside, "a", "global.json"), "x");

        IReadOnlyList<string> found = AncestorBuildFiles.Collect([start]);

        Assert.DoesNotContain(found, path => path.StartsWith(_outside, StringComparison.Ordinal));
    }

    [Fact]
    public void SeveralStartDirectories_ReturnEachFileOnce()
    {
        RequireLinux();
        string a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        string ab = Directory.CreateDirectory(Path.Combine(a, "b")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        string props = Path.Combine(_root, "Directory.Build.props");
        string global = Path.Combine(a, "global.json");
        File.WriteAllText(props, "x");
        File.WriteAllText(global, "x");

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([ab, a, other, ab]));

        Assert.Equal([global, props], found);
    }

    [Fact]
    public void StartDirectoryWithNoFilesAbove_ReturnsNothingUnderTheRoot()
    {
        RequireLinux();
        string start = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;

        IReadOnlyList<string> found = Under(AncestorBuildFiles.Collect([start]));

        Assert.Empty(found);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts and case-sensitive file names are Linux only.");

    // The walk goes on up to /tmp and /, where an unrelated machine file could sit; only this test's own tree counts.
    private List<string> Under(IReadOnlyList<string> found) =>
        [.. found.Where(path => path.StartsWith(_root + "/", StringComparison.Ordinal))];
}
