using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1229: the three outcomes of <see cref="ProfileBuild.ToMsBuildPaths"/>: a resolver refusal, a resolve with no path or
/// root, and a resolve that carries both.
/// </summary>
[Collection(LintReportFileTests.ConsoleName)]
public sealed class ProfileBuildMsBuildPathsTests : IDisposable
{
    private readonly TempDirectory _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void ARefusal_ReturnsTheRefusedPaths_AndTheWrittenReportNamesIt()
    {
        MsBuildResolver.Result resolved = new(MsBuildPath: null, MsBuildRoot: null, new ToolProblem("SY-MSBUILD", "no msbuild found"));

        (ProfileBuild.MsBuildPaths paths, string output) = Run(resolved);

        Assert.Equal(2, paths.RefusalExitCode);
        Assert.Null(paths.Path);
        Assert.Null(paths.Root);
        string json = ReadReport();
        Assert.Contains("SY-MSBUILD", json, StringComparison.Ordinal);
        Assert.Contains("no msbuild found", json, StringComparison.Ordinal);
        Assert.Contains("SY-MSBUILD", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "/root")]
    [InlineData("", "/root")]
    [InlineData("/bin/msbuild", null)]
    [InlineData("/bin/msbuild", "")]
    public void AResolveWithoutAPathOrRoot_IsRefused_AndTheReportSaysSo(string? path, string? root)
    {
        MsBuildResolver.Result resolved = new(path, root, Refusal: null);

        (ProfileBuild.MsBuildPaths paths, string output) = Run(resolved);

        Assert.Equal(2, paths.RefusalExitCode);
        Assert.Null(paths.Path);
        Assert.Null(paths.Root);
        string json = ReadReport();
        Assert.Contains("SY-WORKSPACE", json, StringComparison.Ordinal);
        Assert.Contains("refusing", json, StringComparison.Ordinal);
        Assert.Contains("SY-WORKSPACE", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AResolveWithAPathAndARoot_IsResolved_AndNoReportIsWritten()
    {
        MsBuildResolver.Result resolved = new("/bin/msbuild", "/root", Refusal: null);

        (ProfileBuild.MsBuildPaths paths, string output) = Run(resolved);

        Assert.Equal(ProfileBuild.MsBuildPaths.Resolved("/bin/msbuild", "/root"), paths);
        Assert.Null(paths.RefusalExitCode);
        Assert.Equal(string.Empty, output);
        Assert.False(Directory.Exists(_workspace.Combine("reports")) && Directory.GetFiles(_workspace.Combine("reports")).Length > 0);
    }

    private string ReadReport()
    {
        string file = Assert.Single(Directory.GetFiles(_workspace.Combine("reports"), "*.json"));
        return File.ReadAllText(file);
    }

    private (ProfileBuild.MsBuildPaths Paths, string Output) Run(MsBuildResolver.Result resolved)
    {
        TextWriter originalOut = Console.Out;
        using StringWriter stdout = new();
        Console.SetOut(stdout);
        try
        {
            ProfileBuild.MsBuildPaths paths = ProfileBuild.ToMsBuildPaths(
                resolved, _workspace.Path, ProfileErrorReport.Check, ProfileReportInputs.Change([with(global::System.StringComparer.Ordinal)]), "1.2.3");
            return (paths, stdout.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
