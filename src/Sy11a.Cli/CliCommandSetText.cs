namespace Sy11a.Cli;

/// <summary>
/// The texts one tool gives the shared command set (case 0012, R-003): the
/// root command's description, the check command's description, the
/// descriptions of the options and the name and the description of the
/// positional argument. The tool owns the words; the shared construction
/// shows them.
/// </summary>
public sealed record CliCommandSetText
{
    /// <summary>
    /// The root command's description: the tool's own name and what it gates.
    /// </summary>
    public required string RootDescription { get; init; }

    /// <summary>
    /// The tool's own name: the words of <see cref="RootDescription"/>
    /// before the first colon (the root description starts with
    /// "tool: what it gates"). The tool's usage refusals prefix their
    /// error lines with it, so the name lives in this one string and
    /// nowhere else.
    /// </summary>
    public string ToolName => RootDescription[..RootDescription.IndexOf(':', StringComparison.Ordinal)];

    /// <summary>
    /// The check command's description.
    /// </summary>
    public required string CheckDescription { get; init; }

    /// <summary>
    /// The --full option's description.
    /// </summary>
    public required string FullDescription { get; init; }

    /// <summary>
    /// The --affected option's description.
    /// </summary>
    public required string AffectedDescription { get; init; }

    /// <summary>
    /// The --base option's description.
    /// </summary>
    public required string BaseDescription { get; init; }

    /// <summary>
    /// The name of the check command's positional argument.
    /// </summary>
    public required string TargetName { get; init; }

    /// <summary>
    /// The positional argument's description.
    /// </summary>
    public required string TargetDescription { get; init; }

    /// <summary>
    /// The --output option's description. The tools that write a SARIF
    /// report share the default; a tool with another report names its own.
    /// </summary>
    public string OutputDescription { get; init; } = "Path of the SARIF report";
}
