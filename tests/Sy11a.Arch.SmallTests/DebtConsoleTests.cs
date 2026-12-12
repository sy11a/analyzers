using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.SmallTests.DebtHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The parts of <c>debt</c> that write to the console, run in this process with the console captured (one class, because the console is process wide):
/// the target and manifest steps of <see cref="DebtCommand"/>, <see cref="DebtTargetResolver"/> and <see cref="DebtApplier"/>.
/// The load of a solution needs MSBuild, which this process cannot load, so a loaded run goes through the tool (<c>DebtCommandTests</c>).
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class DebtConsoleTests
{
    private const string ValidManifest = "version: 1\nrules: []\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string EntryBlock(string symbol, int cyclomatic)
        => string.Create(CultureInfo.InvariantCulture, $"metric_debt:\n  - project: \"App\"\n    symbol: \"{symbol}\"\n    cyclomatic_complexity: {cyclomatic}\n");

    // ---- DebtTargetResolver

    [Fact]
    public async Task Resolve_AFileTargetIsKeptAsItIsAsync()
    {
        using TempDirectory directory = new();
        string project = directory.WriteFile("App/App.csproj", "<Project />");
        string solution = directory.WriteFile("App.slnx", "<Solution />");

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([project, solution], Token);

        Assert.Equal([project, solution], resolved);
    }

    [Theory]
    [InlineData("App.sln")]
    [InlineData("App.slnx")]
    [InlineData("APP.SLN")]
    public async Task Resolve_ADirectoryWithOneSolutionResolvesToItAsync(string name)
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile(name, "x");
        _ = directory.WriteFile("Other.csproj", "<Project />");

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([directory.Path], Token);

        Assert.Equal([directory.Combine(name)], resolved);
    }

    [Fact]
    public async Task Resolve_ADirectoryWithSeveralSolutionsIsAnErrorThatListsThemAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("B.slnx", "x");
        _ = directory.WriteFile("A.sln", "x");
        using ConsoleCapture console = new();

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([directory.Path], Token);

        Assert.Null(resolved);
        Assert.Contains("contains 2 solution files", console.Error, StringComparison.Ordinal);
        Assert.Contains("A.sln", console.Error, StringComparison.Ordinal);
        Assert.Contains("B.slnx", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_ADirectoryWithoutASolutionListsItsProjectFilesInOrdinalOrderAndGlobsNothingAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("b.fsproj", "x");
        _ = directory.WriteFile("A.csproj", "x");
        _ = directory.WriteFile("c.vbproj", "x");
        _ = directory.WriteFile("notes.txt", "x");
        _ = directory.WriteFile("sub/Deep.csproj", "x");
        _ = directory.WriteFile("sub/Deep.sln", "x");
        using ConsoleCapture console = new();

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([directory.Path], Token);

        Assert.Null(resolved);
        Assert.Contains("contains no .sln or .slnx; found 3 project files: A.csproj, b.fsproj, c.vbproj", console.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Deep", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_AnEmptyDirectoryIsAnErrorSayingNoneWereFoundAsync()
    {
        using TempDirectory directory = new();
        using ConsoleCapture console = new();

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([directory.Path], Token);

        Assert.Null(resolved);
        Assert.Contains("found 0 project files: (none)", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_ATargetThatDoesNotExistIsAnErrorAsync()
    {
        using TempDirectory directory = new();
        using ConsoleCapture console = new();

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([directory.Combine("missing.slnx")], Token);

        Assert.Null(resolved);
        Assert.Contains("target not found", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_TheFirstFailingTargetStopsTheResolutionAsync()
    {
        using TempDirectory directory = new();
        string solution = directory.WriteFile("App.slnx", "x");
        using ConsoleCapture console = new();

        IReadOnlyList<string>? resolved = await DebtTargetResolver.ResolveAsync([solution, directory.Combine("missing.slnx"), directory.Combine("also-missing.slnx")], Token);

        Assert.Null(resolved);
        Assert.Contains("missing.slnx", console.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("also-missing", console.Error, StringComparison.Ordinal);
    }

    // ---- DebtCommand, up to the load

    [Fact]
    public async Task Command_AMissingTargetIsExitCodeTwoAsync()
    {
        using TempDirectory directory = new();
        using ConsoleCapture console = new();

        int exit = await DebtCommand.RunAsync([directory.Combine("missing.slnx")], addNew: false, Token);

        Assert.Equal(2, exit);
        Assert.Contains("target not found", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ADirectoryWithSeveralSolutionsIsExitCodeTwoAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("A.sln", "x");
        _ = directory.WriteFile("B.slnx", "x");
        using ConsoleCapture console = new();

        int exit = await DebtCommand.RunAsync([directory.Path], addNew: true, Token);

        Assert.Equal(2, exit);
        Assert.Contains("solution files", console.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ADirectoryWithoutASolutionIsExitCodeTwoAndListsTheProjectsAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("App.csproj", "x");
        _ = directory.WriteFile("Lib.fsproj", "x");
        _ = directory.WriteFile("architecture.yaml", ValidManifest);
        using ConsoleCapture console = new();

        int exit = await DebtCommand.RunAsync([directory.Path], addNew: false, Token);

        Assert.Equal(2, exit);
        Assert.Contains("App.csproj, Lib.fsproj", console.Error, StringComparison.Ordinal);
        Assert.Equal(ValidManifest, await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), Token));
    }

    [Fact]
    public async Task Command_AMissingManifestIsExitCodeTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = directory.WriteFile("App.slnx", "<Solution />");
        using ConsoleCapture console = new();

        int exit = await DebtCommand.RunAsync([solution], addNew: false, Token);

        Assert.Equal(2, exit);
        Assert.Contains("SY-MANIFEST", console.Error, StringComparison.Ordinal);
        Assert.Contains("not found", console.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.Combine("architecture.yaml")));
    }

    [Fact]
    public async Task Command_AnInvalidManifestIsExitCodeTwoAndStaysUntouchedAsync()
    {
        using TempDirectory directory = new();
        string solution = directory.WriteFile("App.slnx", "<Solution />");
        string manifest = directory.WriteFile("architecture.yaml", "layers: nonsense\n");
        using ConsoleCapture console = new();

        int exit = await DebtCommand.RunAsync([solution], addNew: false, Token);

        Assert.Equal(2, exit);
        Assert.Contains("SY-MANIFEST", console.Error, StringComparison.Ordinal);
        Assert.Equal("layers: nonsense\n", await File.ReadAllTextAsync(manifest, Token));
    }

    // The row for a project that cannot be restored lives in the large tier (Sy11a.Arch.Tests.Check, RestoreSandboxRuleIdTests,
    // #1369): the restore runs in bwrap now, which this tier's own sandbox cannot nest.

    // ---- DebtApplier

    private static async Task<(DebtApplyOutcome Outcome, string Error)> ApplyAsync(string manifestPath, IReadOnlyList<ProjectSpec> specs, IReadOnlyList<MetricDebtEntry> entries, bool addNew)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, Token);
        DebtExecution execution = DebtExecutionBuilder.Build(Merge(solution, entries, Token), addNew);
        (Dictionary<string, LoadedProject> projects, Dictionary<string, LoadedSolution> solutions) = Maps(solution);
        using ConsoleCapture console = new();
        DebtApplyOutcome outcome = await DebtApplier.ApplyAndValidateAsync(manifestPath, projects, solutions, execution, Token);
        return (outcome, console.Error);
    }

    [Fact]
    public async Task Apply_WritesTheMergedBlockAndASecondRunChangesNothingAsync()
    {
        using TempDirectory directory = new();
        string manifest = directory.WriteFile("architecture.yaml", ValidManifest + EntryBlock(Id("Small"), 40) + "\n# the end\n");
        IReadOnlyList<MetricDebtEntry> recorded = [Entry("App", Id("Small"), cyclomatic: 40)];

        (DebtApplyOutcome first, string firstError) = await ApplyAsync(manifest, [Rules()], recorded, addNew: true);
        string written = await File.ReadAllTextAsync(manifest, Token);
        (DebtApplyOutcome second, _) = await ApplyAsync(manifest, [Rules()], [Entry("App", Id("Validate"), cyclomatic: 31), Entry("App", Id("Mid"), cyclomatic: 61), Entry("App", Id("Big"), cyclomatic: 101, maintainability: 11)], addNew: true);

        DebtApplyOutcome.Written ok = Assert.IsType<DebtApplyOutcome.Written>(first);
        Assert.Empty(firstError);
        Assert.Contains(ok.Manifest.MetricDebt, e => e.Symbol == Id("Validate") && e.CyclomaticComplexity is 31);
        Assert.DoesNotContain(ok.Manifest.MetricDebt, e => e.Symbol == Id("Small"));
        Assert.StartsWith(ValidManifest + "metric_debt:\n", written, StringComparison.Ordinal);
        Assert.EndsWith("\n# the end\n", written, StringComparison.Ordinal);
        _ = Assert.IsType<DebtApplyOutcome.NotChanged>(second);
        Assert.Equal(written, await File.ReadAllTextAsync(manifest, Token));
    }

    [Fact]
    public async Task Apply_AMergedBlockEqualToTheFileIsNotChangedAsync()
    {
        using TempDirectory directory = new();
        string text = ValidManifest + EntryBlock(Id("Validate"), 31);
        string manifest = directory.WriteFile("architecture.yaml", text);

        (DebtApplyOutcome outcome, _) = await ApplyAsync(manifest, [Rules()], [Entry("App", Id("Validate"), cyclomatic: 31)], addNew: false);

        _ = Assert.IsType<DebtApplyOutcome.NotChanged>(outcome);
        Assert.Equal(text, await File.ReadAllTextAsync(manifest, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_TheBomOfTheOriginalIsKeptOrLeftOutAsync(bool hasBom)
    {
        using TempDirectory directory = new();
        string manifest = directory.Combine("architecture.yaml");
        byte[] bom = hasBom ? [0xEF, 0xBB, 0xBF] : [];
        await File.WriteAllBytesAsync(manifest, [.. bom, .. System.Text.Encoding.UTF8.GetBytes(ValidManifest + EntryBlock(Id("Small"), 40))], Token);

        (DebtApplyOutcome outcome, _) = await ApplyAsync(manifest, [Rules()], [Entry("App", Id("Small"), cyclomatic: 40)], addNew: false);

        _ = Assert.IsType<DebtApplyOutcome.Written>(outcome);
        byte[] bytes = await File.ReadAllBytesAsync(manifest, Token);
        Assert.Equal(hasBom, bytes.Length >= 3 && bytes[0] is 0xEF && bytes[1] is 0xBB && bytes[2] is 0xBF);
        Assert.Equal(hasBom ? 1 : 0, bytes.Count(b => b is 0xEF));
    }

    [Fact]
    public async Task Apply_AMissingManifestFailsAsync()
    {
        using TempDirectory directory = new();

        (DebtApplyOutcome outcome, string error) = await ApplyAsync(directory.Combine("architecture.yaml"), [Rules()], [], addNew: false);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
        Assert.Contains("disappeared", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_AMissingDirectoryFailsAsync()
    {
        using TempDirectory directory = new();

        (DebtApplyOutcome outcome, string error) = await ApplyAsync(directory.Combine("gone", "architecture.yaml"), [Rules()], [], addNew: false);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
        Assert.Contains("directory not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_APathThatCannotBeReadFailsAsync()
    {
        using TempDirectory directory = new();
        string path = directory.Combine("architecture.yaml");
        _ = Directory.CreateDirectory(path);

        (DebtApplyOutcome outcome, string error) = await ApplyAsync(path, [Rules()], [], addNew: false);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
        Assert.Contains("could not read", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_AFileWhoseSpliceDoesNotParseFailsAndIsNotWrittenAsync()
    {
        using TempDirectory directory = new();
        const string Invalid = "layers: nonsense\n";
        string manifest = directory.WriteFile("architecture.yaml", Invalid);

        (DebtApplyOutcome outcome, string error) = await ApplyAsync(manifest, [Rules()], [], addNew: true);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
        Assert.Contains("does not parse", error, StringComparison.Ordinal);
        Assert.Equal(Invalid, await File.ReadAllTextAsync(manifest, Token));
    }

    [Fact]
    public async Task Apply_ABlockThatLeavesUnreportedFindingsIsRefusedAndNotWrittenAsync()
    {
        using TempDirectory directory = new();
        string text = ValidManifest + EntryBlock(Id("Validate"), 31);
        string manifest = directory.WriteFile("architecture.yaml", text);
        using InMemorySolution solution = await InMemorySolution.CreateAsync([Rules()], Token);
        (Dictionary<string, LoadedProject> projects, Dictionary<string, LoadedSolution> solutions) = Maps(solution);
        DebtExecution forgotten = new([], new DebtReport(added: [], wouldAdd: [], regressed: [], reduced: [], paid: [], paidNotApplicable: [], notMeasured: []));
        using ConsoleCapture console = new();

        DebtApplyOutcome outcome = await DebtApplier.ApplyAndValidateAsync(manifest, projects, solutions, forgotten, Token);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
        Assert.Contains("refusing to write", console.Error, StringComparison.Ordinal);
        Assert.Equal(text, await File.ReadAllTextAsync(manifest, Token));
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Apply_AnUnwritableDirectoryFailsAndKeepsTheFileAsync()
    {
        using TempDirectory directory = new();
        string text = ValidManifest + EntryBlock(Id("Small"), 40);
        string manifest = directory.WriteFile("architecture.yaml", text);
        File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            (DebtApplyOutcome outcome, string error) = await ApplyAsync(manifest, [Rules()], [Entry("App", Id("Small"), cyclomatic: 40)], addNew: false);

            _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
            Assert.Contains("could not write", error, StringComparison.Ordinal);
            Assert.Equal(text, await File.ReadAllTextAsync(manifest, Token));
        }
        finally
        {
            File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---- DebtEntrySplitter

    [Fact]
    public void Split_SeparatesTheEntriesOfLoadedProjectsFromTheOthers()
    {
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(
            ValidManifest + "metric_debt:\n"
            + "  - project: \"App\"\n    symbol: \"T:A.X\"\n    cyclomatic_complexity: 20\n"
            + "  - project: \"Other\"\n    symbol: \"T:O.Y\"\n    cyclomatic_complexity: 20\n"
            + "  - project: \"App\"\n    symbol: \"T:A.Z\"\n    cyclomatic_complexity: 20\n");
        Dictionary<string, LoadedProject> loaded = new(StringComparer.Ordinal) { ["App"] = null! };

        DebtSplitEntries split = DebtEntrySplitter.Split(manifest, loaded);

        Assert.Equal(["T:A.X", "T:A.Z"], split.LoadedByProject["App"].Select(e => e.Symbol), StringComparer.Ordinal);
        Assert.Equal(["T:O.Y"], split.NotLoaded.Select(e => e.Symbol), StringComparer.Ordinal);
    }
}
