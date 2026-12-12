using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Builds the check pipeline's <see cref="BuildRequest"/> for a full run, the way the sandbox and restore tests need it: the
/// repository, the dotnet and the trust roots are given; the rest defaults to the repository unless a test names it.
/// </summary>
internal static class BuildRequestBuilder
{
    public static BuildRequest Full(
        string repository,
        string dotnet,
        TrustRoots trust,
        string? target = null,
        string? tempRoot = null,
        string? targetsPath = null,
        string? workingDirectory = null,
        bool selfPolicy = false,
        PolicyResolution? policy = null)
    {
        return new(
            Target: target ?? Path.Combine(repository, "App.csproj"),
            TempRoot: tempRoot ?? repository,
            TargetsPath: targetsPath ?? Path.Combine(repository, "unused.targets"),
            RepositoryRoot: repository,
            Workspace: null,
            RunInfoTemplate: new CheckRunInfo(Mode: "full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
            SelectedProjects: null,
            SelfPolicy: selfPolicy,
            BuildWorkingDirectory: workingDirectory ?? repository,
            DotnetPath: dotnet,
            Trust: trust,
            TrackedFiles: TrackedFiles.Unavailable,
            ExpectedProjectsForFull: null,
            Policy: policy);
    }
}
