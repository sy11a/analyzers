namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The texts the sy11a-lint root pins for the shared shape (case 0012,
/// R-002/R-003): what the tool's root file (src/Sy11a.Lint/Cli/CliRoot.cs)
/// declares. The facts are the shared ones of <see cref="ToolRootShapeTests"/>;
/// this file supplies only the lint root's texts, so the shape asserted
/// here is the shape the tool declares.
/// </summary>
public sealed class LintRootShapeTests : ToolRootShapeTests
{
    /// <summary>
    /// The lint tool's project, whose Cli/CliRoot.cs is read.
    /// </summary>
    protected override string Project { get; } = "Sy11a.Lint";

    /// <summary>
    /// The texts the root gave the shared set before the fold
    /// (src/Sy11a.Lint/Cli/CliRoot.cs at the commit before it).
    /// </summary>
    protected override CliCommandSetText Texts { get; } = new()
    {
        RootDescription = "sy11a-lint: code-quality gate for the operator's .NET repositories",
        CheckDescription = "Build the target, collect SARIF logs, and report findings",
        FullDescription = "Build and check the whole solution (default)",
        AffectedDescription = "Build and check only projects affected by the working-tree changes (vs --base or origin/HEAD)",
        BaseDescription = "Git ref to diff against (with --affected or --changed); --affected defaults to origin/HEAD, --changed to gate.json's targetBranch",
        OutputDescription = "Path of the merged SARIF report",
        TargetName = "target",
        TargetDescription = "Solution/project file or directory; defaults to the current directory",
    };

    /// <summary>
    /// The options the lint tool keeps for itself (the check command's
    /// profile mode), with the descriptions it gives them.
    /// </summary>
    internal override IReadOnlyList<OwnOptionText> OwnOptions { get; } =
    [
        new("--self-policy", "Allow the lint to trust in-tree package files and the repository root's Directory.Build.props as their source. Only this repository's own verification uses this."),
        new("--changed", "Gate only the change from the merge base to the working tree, in the repository gate.json names (profile mode, with --workspace)"),
        new("--workspace", "Profile-mode workspace directory: holds gate.json, reports go to <ws>/reports (needs --changed or --census)"),
    ];
}
