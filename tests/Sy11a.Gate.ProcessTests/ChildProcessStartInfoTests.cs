namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="ChildProcessStartInfo.Create"/> (#972), the deepest guard: the factory refuses a file name that is not a fully
/// qualified path by throwing, so a caller that skipped its own pre-check still cannot hand the kernel a bare name to search
/// on this process's unfiltered PATH. Nothing here starts a process or touches the PATH or the current directory.
/// </summary>
public sealed class ChildProcessStartInfoTests
{
    private const string Refusal = "never a bare name the PATH would search";

    public static TheoryData<string> NotFullyQualified => ["gh", "bwrap", "./gh", "../gh", "bin/gh", "gh/"];

    [Theory]
    [MemberData(nameof(NotFullyQualified))]
    public void CreateRefusesAFileNameThatIsNotAFullyQualifiedPath(string fileName)
    {
        ArgumentException refused = Assert.Throws<ArgumentException>(
            () => ChildProcessStartInfo.Create(fileName, [], Path.GetTempPath()));

        Assert.Equal("fileName", refused.ParamName);
        Assert.Contains("must be a fully qualified path", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Refusal, refused.Message, StringComparison.Ordinal);
        Assert.Contains("#972", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateAcceptsAFullyQualifiedPath()
    {
        string fullPath = Path.Combine(Path.GetTempPath(), "sy11a-factory-control-program");

        System.Diagnostics.ProcessStartInfo startInfo = ChildProcessStartInfo.Create(fullPath, ["--version"], Path.GetTempPath());

        Assert.Equal(fullPath, startInfo.FileName);
        Assert.Equal(["--version"], startInfo.ArgumentList);
        Assert.Equal(Path.GetTempPath(), startInfo.WorkingDirectory);
    }

    // #1481: stdin is a pipe of the child's own (the callers close it right after the start), never the caller's terminal.
    [Fact]
    public void CreateRedirectsStandardInput()
    {
        string fullPath = Path.Combine(Path.GetTempPath(), "sy11a-factory-control-program");

        System.Diagnostics.ProcessStartInfo startInfo = ChildProcessStartInfo.Create(fullPath, [], Path.GetTempPath());

        Assert.True(startInfo.RedirectStandardInput, "the child would inherit the caller's stdin");
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
    }
}
