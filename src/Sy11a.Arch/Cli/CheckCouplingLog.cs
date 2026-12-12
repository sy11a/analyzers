using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Fetches the git log (per-commit `--numstat` plus the commit hash) that feeds
// the coupling section of the report. A git failure yields empty text instead
// of failing the run: the coupling section is report-only.
internal static class CheckCouplingLog
{
    public static async Task<string> FetchAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> arguments = ["log", "--no-renames", "--numstat", "--format=commit:%H"];
        try
        {
            return await GitChanges.RunGitAsync(repositoryRoot, arguments, hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
