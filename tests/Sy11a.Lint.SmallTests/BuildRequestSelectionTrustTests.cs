using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Cli;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The unsandboxed guard of the affected selection (#499): the selection file the build opens must still hold the bytes the
/// gate wrote, otherwise the run fails with SY-TRUST before the build.
/// </summary>
public sealed class BuildRequestSelectionTrustTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-seltrust-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void WithoutASelectionHash_IsNull_EvenWhenTheTargetIsMissing()
    {
        BuildRequest request = Request(Path.Combine(_root, "missing.slnx"), selectionHash: null);

        Assert.Null(request.SelectionTrustProblem());
    }

    [Fact]
    public void WithAnUnchangedSelection_IsNull()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));

        Assert.Null(request.SelectionTrustProblem());
    }

    [Fact]
    public void WithAnUppercaseRecordedHash_IsNullWhenTheBytesMatch()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection)!.ToUpperInvariant());

        Assert.Null(request.SelectionTrustProblem());
    }

    [Fact]
    public void WithARewrittenSelection_IsASyTrustProblemNamingTheFile()
    {
        string selection = WriteSelection("<Solution><Project Path=\"App/App.csproj\" /></Solution>");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        File.WriteAllText(selection, "<Solution />");

        ToolProblem? problem = request.SelectionTrustProblem();

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(selection, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithADeletedSelection_IsASyTrustProblem()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        File.Delete(selection);

        ToolProblem? problem = request.SelectionTrustProblem();

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
    }

    [Fact]
    public void WithOneByteAppended_IsASyTrustProblem()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        File.AppendAllText(selection, "\n");

        Assert.Equal("SY-TRUST", request.SelectionTrustProblem()?.Id);
    }

    // #601: MSBuild imports before.<name>.targets / after.<name>.targets from the
    // selection's directory; the gate never writes them, so one standing there
    // is the same SY-TRUST outcome as a rewritten selection.
    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    public void WithAnImportedTargetsFileBesideTheSelection_IsASyTrustProblemNamingIt(string kind)
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        string targets = Path.Combine(_root, $"{kind}.selection.slnx.targets");
        File.WriteAllText(targets, "<Project />");

        ToolProblem? problem = request.SelectionTrustProblem();

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(targets, problem.Message, StringComparison.Ordinal);
    }

    // SDK 10's MSBuild drops the trailing "x" of a .slnx name: the imports of
    // selection.slnx are before.selection.sln.targets / after.selection.sln.targets.
    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    public void WithTheSdk10SlnSpellingOfAnImportedTargetsFile_IsASyTrustProblemNamingIt(string kind)
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        string targets = Path.Combine(_root, $"{kind}.selection.sln.targets");
        File.WriteAllText(targets, "<Project />");

        ToolProblem? problem = request.SelectionTrustProblem();

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(targets, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithASymlinkAtAnImportedTargetsName_IsASyTrustProblem()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        _ = File.CreateSymbolicLink(Path.Combine(_root, "before.selection.sln.targets"), Path.Combine(_root, "nowhere.targets"));

        Assert.Equal("SY-TRUST", request.SelectionTrustProblem()?.Id);
    }

    [Fact]
    public void WithSelectionTrust_AddsTheCauseOnceToTheReport_AndLeavesAnUntouchedSelectionAlone()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        CheckReport report = new(CheckStatus.Clean, 0, [], [], [], []);

        Assert.Same(report, request.WithSelectionTrust(report));

        File.AppendAllText(selection, "\n");
        CheckReport once = request.WithSelectionTrust(report);
        CheckReport twice = request.WithSelectionTrust(once);

        Assert.Equal(["SY-TRUST"], once.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal(2, once.ExitCode);
        Assert.Equal(CheckStatus.Error, once.Status);
        _ = Assert.Single(twice.Problems);
    }

    [Fact]
    public void WithADirectoryNamedLikeAnImportedTargetsFile_IsASyTrustProblem()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        _ = Directory.CreateDirectory(Path.Combine(_root, "after.selection.slnx.targets"));

        Assert.Equal("SY-TRUST", request.SelectionTrustProblem()?.Id);
    }

    [Fact]
    public void WithATargetsFileOfAnotherName_IsNull()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        File.WriteAllText(Path.Combine(_root, "before.other.slnx.targets"), "<Project />");

        Assert.Null(request.SelectionTrustProblem());
    }

    // #601: a changed selection is SY-TRUST and the retry would hit the same
    // guard, so it is not retried; a plain exit-2 build failure still is.
    [Fact]
    public void ShouldRetry_IsFalseForAChangedSelection_AndTrueForAnUnchangedOne()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        CheckReport report = new(CheckStatus.Error, 2, [], [], [], []);
        CheckPipeline.BuildOutcome outcome = new(2, [], []);

        Assert.True(BuildRetry.ShouldRetry(request, report, outcome));

        File.WriteAllText(selection, "<Solution><Project Path=\"x\" /></Solution>");

        Assert.False(BuildRetry.ShouldRetry(request, report, outcome));
    }

    // #601: the retry's report is checked like the first one. The first attempt
    // fails and is retried, a targets file appears during the retry, and the
    // retry's clean report must come back as SY-TRUST with exit code 2.
    [Fact]
    public async Task RunAsync_RefusesATargetsFileThatAppearsDuringTheRetryAsync()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        CheckReport failed = new(CheckStatus.Error, 2, [], [], [new ToolProblem("SY-BUILD", "boom")], []);
        CheckReport clean = new(CheckStatus.Clean, 0, [], [], [], []);
        CheckPipeline.BuildOutcome outcome = new(2, [], []);
        int attempts = 0;
        int resets = 0;

        (CheckReport report, _) = await BuildRetry.RunAsync(
            request,
            async () =>
            {
                attempts++;
                if (attempts is 2)
                {
                    await File.WriteAllTextAsync(Path.Combine(_root, "after.selection.sln.targets"), "<Project />", TestContext.Current.CancellationToken);
                }

                return (attempts is 1 ? failed : clean, outcome);
            },
            () => resets++);

        Assert.Equal(2, attempts);
        Assert.Equal(1, resets);
        Assert.Equal(2, report.ExitCode);
        Assert.Contains(report.Problems, p => p.Id is "SY-TRUST");
    }

    // #1374: the reset between the two attempts reports a failure as a BuildSandboxException; the run answers it with the
    // first report turned into an error (exit 2, SY-SANDBOX added beside the first attempt's problems) and never builds a
    // second time on whatever the failed reset left in the run directory.
    [Fact]
    public async Task RunAsync_AResetThatThrows_IsASandboxErrorWithoutASecondAttemptAsync()
    {
        string selection = WriteSelection("<Solution />");
        BuildRequest request = Request(selection, SelectionRunDirectory.Hash(selection));
        CheckReport failed = new(CheckStatus.Error, 2, [], [], [new ToolProblem("SY-BUILD", "boom")], []);
        CheckPipeline.BuildOutcome outcome = new(2, [], []);
        int attempts = 0;
        int resets = 0;

        (CheckReport report, CheckPipeline.BuildOutcome returned) = await BuildRetry.RunAsync(
            request,
            () =>
            {
                attempts++;
                return Task.FromResult((failed, outcome));
            },
            () =>
            {
                resets++;
                throw new BuildSandboxException("the run directory /run/x could not be cleared before the build (#1374)");
            });

        Assert.Equal(1, attempts);
        Assert.Equal(1, resets);
        Assert.Same(outcome, returned);
        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal(["SY-BUILD", "SY-SANDBOX"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal("the run directory /run/x could not be cleared before the build (#1374)", report.Problems[1].Message);
    }

    private string WriteSelection(string content)
    {
        string path = Path.Combine(_root, "selection.slnx");
        File.WriteAllText(path, content);
        return path;
    }

    private BuildRequest Request(string target, string? selectionHash)
    {
        BuildRequest request = BuildRequestBuilder.Full(_root, "/usr/share/dotnet/dotnet", new TrustRoots("/packages", "/usr/share/dotnet", sdkVersion: null, _root), target: target);
        return request with { SelectionHash = selectionHash };
    }
}
