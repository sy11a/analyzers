using System.CommandLine;

namespace Sy11a.Cli;

/// <summary>
/// The command line of one CLI tool, as the shared entry point runs it: the
/// root command the tool builds, and the report of a command line the parser
/// refused. The tool owns its commands and its usage-error report; the shared
/// entry point (<see cref="ToolEntry"/>) owns the run around them.
/// </summary>
public interface IToolEntry
{
    /// <summary>
    /// Builds the tool's root command: its description and its commands.
    /// </summary>
    /// <returns>The root command the shared entry point parses and invokes.</returns>
    RootCommand Build();

    /// <summary>
    /// Reports a command line the parser refused: the tool writes its own
    /// usage-error report and answers the exit code of it. A refused
    /// command line has no run behind it - the failure it carries is the
    /// whole outcome - so the report needs no cancellation token: the run
    /// it describes never started.
    /// </summary>
    /// <param name="root">The root command the refused command line was parsed against.</param>
    /// <param name="parseResult">The parse the parser refused.</param>
    /// <param name="args">The command line as the process received it.</param>
    /// <returns>The exit code of the usage-error report.</returns>
    Task<int> ReportUsageErrorAsync(RootCommand root, ParseResult parseResult, IReadOnlyList<string> args);

    /// <summary>
    /// The mask of the detail the tool's internal-error report quotes (m4
    /// of the review over #1300 + #1305): the shared entry point reports a
    /// failure nobody planned for with the failure's own words - its type,
    /// its message, its whole text - and a tool whose failures can carry
    /// its own secrets (a path of the repository, a name of the operator)
    /// binds a mask here, so the words are masked before they are written.
    /// The default is the text itself: a tool that binds no mask reports
    /// exactly what it did before.
    /// </summary>
    /// <param name="text">The text of the failure the report quotes.</param>
    /// <returns>The text as the report may show it.</returns>
    string MaskDetail(string text) => text;
}
