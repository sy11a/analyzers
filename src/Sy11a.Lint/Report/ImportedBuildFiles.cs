using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// #1246 ruling 1: the one filter over a project's recorded imports that both
// the anchor side (BypassFileCache.InRepositoryImports: the files a finding
// may anchor at) and the profile change (ProfileImportedChange.Widen: the
// untracked files that join the change) run, so the two cannot drift. An
// import is kept when it is an absolute path under the repository root, is
// not the project file itself and is not build output (CompiledProject
// .IsBuildOutput: an untracked file under the project's intermediate or
// output directories). The build-output exclusion matters: restore imports the
// untracked `obj/<P>.csproj.nuget.g.props`, which sets NuGetPackageRoot, and
// every project would get a SY-BUILDPROP there and an inflated change. Path is
// the repository root as given joined with Relative, the repository-relative
// key (PathHelper.ToRepoRelative) the change is keyed by.
internal static class ImportedBuildFiles
{
    public static IEnumerable<InRepositoryImport> InRepository(CompiledProject project, TrackedFiles tracked, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        return InRepositoryOf(project, tracked, repositoryRoot);
    }

    private static IEnumerable<InRepositoryImport> InRepositoryOf(CompiledProject project, TrackedFiles tracked, string repositoryRoot)
    {
        foreach (BuildEvidenceImport import in project.Imports)
        {
            if (!PathHelper.IsAbsolutePath(import.Path) || !PathHelper.IsUnder(import.Path, repositoryRoot))
            {
                continue;
            }

            string relative = PathHelper.ToRepoRelative(import.Path, repositoryRoot);
            string path = Path.Combine(repositoryRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if ((project.ProjectPath is not null && PathHelper.PathsEqual(path, project.ProjectPath))
                || project.IsBuildOutput(path, tracked))
            {
                continue;
            }

            yield return new InRepositoryImport(path, relative);
        }
    }
}
