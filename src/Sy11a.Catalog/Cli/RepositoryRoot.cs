using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

// The repository root the catalog's commands read: the gate's own git
// probe, asked of the current directory (#1219 item 5). The probe
// answers in the three shapes of `GitProbeResult`: the root it named,
// "there is no repository here", and the refusal that says why the
// answer could not be had (no trusted git, a start failure, a timeout,
// a .git git refused). "There is no repository here" keeps the fallback
// of today (the current directory is the root); a REFUSED probe is not
// that answer, and the catalog refuses instead of reading its rules and
// its corpus from a root git never confirmed. A probe that answers
// nothing at all is a refusal too: "no answer" is not "no repository".
// The probe arrives as a delegate so a test can answer it (the shape
// the gate's own resolver uses); production passes
// `GitRepositoryRoot.ShowToplevel`.
internal static class RepositoryRoot
{
    public static async Task<string?> ResolveAsync(Func<string, GitProbeResult> showToplevel)
    {
        // The answer is read defensively: a probe that answers nothing at
        // all is a refusal (#1219 item 5), not a crash and not "there is
        // no repository here".
        GitProbeResult? probe = showToplevel(Environment.CurrentDirectory);
        if (probe is null)
        {
            await Console.Error.WriteLineAsync(
                $"Sy11a.Catalog: the repository root cannot be verified: {NoAnswer}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        if (probe.Refusal is { } refusal)
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: the repository root cannot be verified: {refusal}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        // No repository here (git ran and said so): the current
        // directory is the root, as it was before the probe could
        // refuse.
        return probe.Root ?? Environment.CurrentDirectory;
    }

    // #1219 item 5: the refusal text of a probe that answered nothing at
    // all: under the fail-closed model "no answer" is a refusal and never
    // "there is no repository here", so the current directory is not used
    // as a root.
    private const string NoAnswer = "the git probe gave no answer";
}
