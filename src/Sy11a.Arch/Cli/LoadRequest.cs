namespace Sy11a.Arch.Cli;

// What the parent asks the load child to load (#1369 S2b, plan section 1.1
// step 1): the resolved entry files (one, or the targets of `debt A B`
// batched into one child), the profile-mode global properties, and for each
// target the result file in the run directory and the nonce its result must
// carry. The packages folder and the trusted dotnet reach the child through
// its environment (NUGET_PACKAGES, DOTNET_HOST_PATH), as they reached the
// in-process load. Written by the parent into the run directory and read by
// the child before any repository code runs.
internal sealed record LoadRequest(
    int Schema,
    IReadOnlyDictionary<string, string>? GlobalProperties,
    IReadOnlyList<LoadRequestTarget> Targets)
{
    public const int CurrentSchema = 1;
}
