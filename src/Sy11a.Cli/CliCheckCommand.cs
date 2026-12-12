using System.CommandLine;

namespace Sy11a.Cli;

/// <summary>
/// The check command the CLI tools share (case 0012, R-003): the options
/// --full, --affected, --base and --output, and the positional argument that
/// names the target the tool checks. The names, the descriptions, the
/// defaults and the arities are the ones the tools had before the fold; a
/// tool adds the options it has on its own and wires its own handler into
/// <see cref="Command"/>.
/// </summary>
public sealed class CliCheckCommand
{
    internal CliCheckCommand(
        Command command,
        string toolName,
        Option<bool> full,
        Option<bool> affected,
        Option<string?> baseRef,
        Option<string?> output,
        Argument<string?> target)
    {
        Command = command;
        ToolName = toolName;
        Full = full;
        Affected = affected;
        BaseRef = baseRef;
        Output = output;
        Target = target;
    }

    /// <summary>
    /// The check command itself: the tool adds its own options to it and
    /// wires its own handler into it.
    /// </summary>
    public Command Command { get; }

    /// <summary>
    /// The tool's own name, from the set's text: the prefix the tool's
    /// check action puts on its usage refusals.
    /// </summary>
    public string ToolName { get; }

    /// <summary>
    /// The --full option: the whole check, the default arm.
    /// </summary>
    public Option<bool> Full { get; }

    /// <summary>
    /// The --affected option: the check of what the change touches.
    /// </summary>
    public Option<bool> Affected { get; }

    /// <summary>
    /// The --base option: the git ref the change is compared against.
    /// </summary>
    public Option<string?> BaseRef { get; }

    /// <summary>
    /// The --output option: the path of the SARIF report.
    /// </summary>
    public Option<string?> Output { get; }

    /// <summary>
    /// The positional argument: the target the tool checks. It is optional,
    /// and the tool reads null when the command line does not name one.
    /// </summary>
    public Argument<string?> Target { get; }

    /// <summary>
    /// Reads the values of the shared options and the positional argument
    /// from one parse: the reads every check action starts with, made
    /// once, here, so the tools do not repeat them.
    /// </summary>
    /// <param name="parseResult">The parse the tool's check action received.</param>
    /// <returns>The shared values, for the shared refusal and the tool's own work.</returns>
    public CliCheckValues Read(ParseResult parseResult)
    {
        return new CliCheckValues(
            parseResult.GetValue(Full),
            parseResult.GetValue(Affected),
            parseResult.GetValue(BaseRef),
            parseResult.GetValue(Output),
            parseResult.GetValue(Target));
    }

    internal static CliCheckCommand Build(CliCommandSetText text)
    {
        Option<bool> full = new("--full")
        {
            Description = text.FullDescription,
        };

        Option<bool> affected = new("--affected")
        {
            Description = text.AffectedDescription,
        };

        Option<string?> baseRef = new("--base")
        {
            Description = text.BaseDescription,
        };

        Option<string?> output = new("--output", "-o")
        {
            Description = text.OutputDescription,
        };

        Argument<string?> target = new(text.TargetName)
        {
            Description = text.TargetDescription,
            Arity = ArgumentArity.ZeroOrOne,
        };

        Command command = new("check", text.CheckDescription)
        {
            full,
            affected,
            baseRef,
            output,
            target,
        };

        return new CliCheckCommand(command, text.ToolName, full, affected, baseRef, output, target);
    }
}
