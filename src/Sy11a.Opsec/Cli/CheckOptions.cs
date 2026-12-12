namespace Sy11a.Opsec.Cli;

// The inputs of one `sy11a-opsec check` run (case 0013 R-002): the mode, the report path the
// command line named, and the root of the repository the run scans - null when git named no
// work tree, a run that writes no default report (#879) and always carries a failure.
internal sealed record CheckOptions(bool Staged, string? Output, string? RepositoryRoot)
{
    // The mode as the report names it (R-013): the validation ahead of the run made exactly
    // one of --staged and --full hold.
    public string Mode => Staged ? "staged" : "full";
}
