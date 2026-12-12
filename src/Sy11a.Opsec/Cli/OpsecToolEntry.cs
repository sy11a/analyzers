using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate.GitProcess;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// The tool's command line behind the shared entry point (Sy11a.Cli): the root the gate
// runs and the report of a refused command line, both already in CliRoot. This holder
// is the interface seam that hands them to ToolEntry - a seam, not a delegate, and not
// a method group (RCS1207 names that shape an error). The seam carries the tool's
// detail mask too (m4 of the review over #1300 + #1305): the internal-error report of
// the shared entry point quotes a failure's own words, and this gate's failures quote
// paths - so every piece goes through the one masked, neutralised detail.
internal sealed class OpsecToolEntry : IToolEntry
{
    // The run's own masks, bound the moment the entry exists - before any word of the
    // tool is shown: the bounded runner's sanitiser quotes git's failures masked whole
    // (m3 of the review over #1300 + #1305 - the mask sees the text before the cap
    // cuts it), on the door the gate's InternalsVisibleTo grant of the gate assembly
    // already holds.
    public OpsecToolEntry()
        => BoundedGit.SanitizedMask = static text => ProtectedText.Mask(text);

    public RootCommand Build()
        => CliRoot.Build();

    // The refused command line's report hands back the exit of the usage-error flow
    // (CliRoot.ReportUsageErrorAsync), which loads the list for the mask before the
    // report's paths are shown (M4): the task is the flow's own.
    public async Task<int> ReportUsageErrorAsync(RootCommand root, ParseResult parseResult, IReadOnlyList<string> args)
        => await CliRoot.ReportUsageErrorAsync(root, parseResult, args).ConfigureAwait(false);

    // The detail mask of the tool's internal-error report (m4): the failure's own
    // words, masked of every fragment and neutralised behind it, so an unplanned
    // failure can neither leak a name nor forge a line.
    public string MaskDetail(string text)
        => ProtectedText.Detail(text);
}
