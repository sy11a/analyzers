using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// Resolves the repository root that owns the target (#881): the shared
// `CliTargetRoot` resolver - the lexical root of the spelled path, a
// refusal for a target named through a folder link inside the
// repository, and the git probe of that root. The probe answers in the
// three shapes of `GitProbeResult`: the root it named, "there is no
// repository here" (the lexical fallback of today stays) and the
// refusal that says why the answer could not be had (#1219 item 5: no
// trusted git, a start failure, a timeout, a .git git refused). A
// refused probe refuses the target: the resolver answers with the
// refusal, and InitCommand reports it and exits 2.
// The git probe is the gate's shared `GitRepositoryRoot.ShowToplevel`,
// named here at the call site: the resolver takes the probe as a
// delegate, and InitCommand reads the resolver's own answer - the root
// or the refusal - from it.
internal static class RepositoryRoot
{
    public static TargetRepositoryRootResult ResolveForTarget(string targetFullPath)
        => CliTargetRoot.Resolve(targetFullPath, directory => GitRepositoryRoot.ShowToplevel(directory));
}
