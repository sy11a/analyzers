namespace Sy11a.Gate.GitProcess;

// #1219 item 5: what the `git rev-parse --show-toplevel` probe
// answers, in the three shapes it can answer in: the repository root
// it named (Toplevel), "there is no repository here" (NoRepository),
// and the refusal that says why the answer could not be had (Refused) -
// no trusted git, a start failure, a timeout, a .git git refused. One
// answer with three shapes, because a caller that reads only the root
// cannot tell a directory that is no repository from a probe that never
// ran: the second is a legitimate fallback, the third is not, and a host
// whose git cannot be resolved must not audit its target against a
// lexical root as if git had answered.
// Public because the arch and catalog gates read the answer across the
// assembly edge, and the Gate component grants its internals to other
// assemblies by name (Sy11a.Lint, Sy11a.Deps and the test projects),
// never to them.
public sealed class GitProbeResult
{
    private GitProbeResult(string? root, string? refusal)
    {
        Root = root;
        Refusal = refusal;
    }

    // git ran and named the repository root.
    public static GitProbeResult Toplevel(string root) => new(root, refusal: null);

    // git ran and said that there is no repository here (its own words
    // say so, or it answered nothing): the caller's own fallback is the
    // right answer, exactly as it was before the probe could refuse.
    public static GitProbeResult NoRepository() => _noRepository;

    // git could not be trusted or started, did not answer in time, or
    // refused the .git it was asked about: the text says why, and the
    // caller must not read the refusal as "there is no repository
    // here".
    public static GitProbeResult Refused(string refusal) => new(root: null, refusal);

    // The one answer of the second shape: it holds nothing, so it is
    // built once.
    private static readonly GitProbeResult _noRepository = new(root: null, refusal: null);

    // The root git named; null for every answer but a toplevel.
    public string? Root { get; }

    // The refusal text; null for every answer but a refusal.
    public string? Refusal { get; }
}
