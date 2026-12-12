namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The texts the sy11a-test root pins for the shared shape (case 0012,
/// R-002/R-003): what the tool's root file (src/Sy11a.Test/Cli/CliRoot.cs)
/// declares. The facts are the shared ones of <see cref="ToolRootShapeTests"/>;
/// this file supplies only the test root's texts, so the shape asserted
/// here is the shape the tool declares.
/// </summary>
public sealed class TestRootShapeTests : ToolRootShapeTests
{
    /// <summary>
    /// The test tool's project, whose Cli/CliRoot.cs is read.
    /// </summary>
    protected override string Project { get; } = "Sy11a.Test";

    /// <summary>
    /// The texts the root gave the shared set before the fold
    /// (src/Sy11a.Test/Cli/CliRoot.cs at the commit before it).
    /// </summary>
    protected override CliCommandSetText Texts { get; } = new()
    {
        RootDescription = "sy11a-test: test gate for the operator's .NET repositories",
        CheckDescription = "Build the target, run its xUnit v3 test projects, and report findings",
        FullDescription = "Build the whole solution and run every test project (default)",
        AffectedDescription = "Run only test projects affected by the working-tree changes (vs --base or origin/HEAD)",
        BaseDescription = "Git ref to diff against (with --affected); defaults to origin/HEAD",
        OutputDescription = "Path of the merged SARIF report",
        TargetName = "target",
        TargetDescription = "Solution/project file or directory; defaults to the current directory",
    };

    /// <summary>
    /// The options the test tool keeps for itself (the mutate command),
    /// with the descriptions it gives them.
    /// </summary>
    internal override IReadOnlyList<OwnOptionText> OwnOptions { get; } =
    [
        new("--affected", "Mutate only the production lines affected by the working-tree changes (vs --base or origin/HEAD)"),
        new("--full", "Mutate the whole solution: every small/medium test project, every production project it references"),
        new("--base", "Git ref to diff against (with --affected); defaults to origin/HEAD"),
        new("--shard", "With --full: mutate only shard <i>/<n> of the test/production pairs (stable order; the nightly rotates shards)"),
        new("--output", "Path of the JSON report; defaults to artifacts/sy11a-test/mutate.json under the repository root"),
    ];
}
