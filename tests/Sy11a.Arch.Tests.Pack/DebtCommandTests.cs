using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch debt</c> against real MSBuild (0004 R-066 to R-069): the tool runs as a child process on a small solution in a temp directory,
/// the way <c>ArchCliTests</c> runs <c>init</c> and <c>check</c>.
/// </summary>
public sealed class DebtCommandTests
{
    private const string Sum = "M:App.Domain.Order.Sum(System.Collections.Generic.IEnumerable{System.Int32})";

    private const string Validate = "M:App.Domain.Order.Validate(System.Int32)";

    private const string Slow = "M:App.Tests.OrderTests.Slow(System.Int32)";

    private const string Trailer = "\n# kept as it is\n";

    // Everything of the draft manifest before its metric_debt block.
    private static readonly string _beforeDebt = FixtureSolutions.LayeredDraftYaml[..FixtureSolutions.LayeredDraftYaml.IndexOf("metric_debt:", StringComparison.Ordinal)];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Entry(string project, string symbol, int cyclomatic)
        => string.Create(CultureInfo.InvariantCulture, $"  - project: \"{project}\"\n    symbol: \"{symbol}\"\n    cyclomatic_complexity: {cyclomatic}\n");

    // Sum is within the threshold (paid), Validate is recorded as it is, and Slow in App.Tests has no entry.
    private static string StaleManifest(string debt) => _beforeDebt + "metric_debt:\n" + debt + Trailer;

    private static string StaleDebt() => Entry("App", Sum, 40) + Entry("App", Validate, 31);

    [Fact]
    public async Task Debt_WithoutAddNewRemovesPaidDebtLeavesNewDebtOutAndExitsWithOneAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);
        _ = directory.WriteFile("architecture.yaml", StaleManifest(StaleDebt()));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(StaleManifest(Entry("App", Validate, 31)), await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), Token));
        Assert.Contains($"paid: App {Sum} cyclomatic_complexity", run.Output, StringComparison.Ordinal);
        Assert.Contains($"would add: App.Tests {Slow} cyclomatic_complexity value=31 threshold=15", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("ADDED DEBT", run.Output, StringComparison.Ordinal);
        Assert.Contains("counts: added=0 would_add=1 regressed=0 reduced=0 paid=1", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Debt_AddNewWritesTheNewEntryExitsWithZeroAndCheckIsCleanAfterwardsAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);
        _ = directory.WriteFile("architecture.yaml", StaleManifest(StaleDebt()));

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "debt", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "debt", "--add-new", solution);

        Assert.True(first.ExitCode is 1, first.Describe());
        Assert.True(second.ExitCode is 0, second.Describe());
        Assert.Equal(StaleManifest(Entry("App", Validate, 31) + Entry("App.Tests", Slow, 31)), await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), Token));
        Assert.Contains("ADDED DEBT (review each entry):", second.Output, StringComparison.Ordinal);
        Assert.Contains($"added: App.Tests {Slow} cyclomatic_complexity value=31 threshold=15", second.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("would add:", second.Output, StringComparison.Ordinal);
        CommandRun check = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);
        Assert.True(check.ExitCode is 0, check.Describe());
    }

    [Fact]
    public async Task Debt_AddNewInOneRunWritesTheNewEntryAndRemovesThePaidOneAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);
        _ = directory.WriteFile("architecture.yaml", StaleManifest(StaleDebt()));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", "--add-new", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(StaleManifest(Entry("App", Validate, 31) + Entry("App.Tests", Slow, 31)), await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), Token));
    }

    [Fact]
    public async Task Debt_ADebtThatIsAlreadyCurrentLeavesTheManifestByteIdenticalAndExitsWithZeroAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        byte[] before = await File.ReadAllBytesAsync(directory.Combine("architecture.yaml"), Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(before, await File.ReadAllBytesAsync(directory.Combine("architecture.yaml"), Token));
    }

    [Fact]
    public async Task Debt_ADirectoryWithoutASolutionIsExitCodeTwoListsTheProjectsAndWritesNothingAsync()
    {
        using TempDirectory directory = new();
        _ = FixtureSolutions.Layered(directory);
        string original = StaleManifest(StaleDebt());
        _ = directory.WriteFile("architecture.yaml", original);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", directory.Combine("App"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("contains no .sln or .slnx", run.Error, StringComparison.Ordinal);
        Assert.Contains("App.csproj", run.Error, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), Token));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task Debt_AMissingManifestIsExitCodeTwoAndWritesNothingAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.Combine("architecture.yaml")), run.Describe());
    }

    [Fact]
    public async Task Debt_ATargetThatDoesNotExistIsExitCodeTwoAsync()
    {
        using TempDirectory directory = new();

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", directory.Combine("missing.slnx"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("target not found", run.Error, StringComparison.Ordinal);
    }

    // #880 + #1220: the manifest is read through the shared link-safe read
    // before any write, so a link at the manifest itself is refused at the
    // read with the link-safe wording; the file the link points at keeps
    // its bytes.
    [Fact]
    public async Task Debt_AManifestThatIsASymlink_IsRefusedWithTheSharedWordingAndTheVictimIsUntouchedAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");
        using TempDirectory directory = new("bin");
        string solution = FixtureSolutions.Layered(directory);
        string manifest = directory.Combine("architecture.yaml");
        string victim = Path.Combine(Path.GetDirectoryName(directory.Path)!, "victim.yaml");
        await File.WriteAllTextAsync(victim, StaleManifest(StaleDebt()), Token);
        _ = File.CreateSymbolicLink(manifest, victim);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains($"could not read {manifest}: ", run.Error, StringComparison.Ordinal);
        Assert.Contains(" is a symbolic link, and the read does not follow it", run.Error, StringComparison.Ordinal);
        Assert.Equal(StaleManifest(StaleDebt()), await File.ReadAllTextAsync(victim, Token));
    }
}
