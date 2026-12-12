using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// SYG0113: a new project that no solution lists (case 0010 R-066).
//
// A solution is what the build and the tests of a repository run: a
// project it does not list is a project nobody builds and nobody tests, so
// its tests and its analyzers never run.
//
// A project under the directory of a project a solution lists is left
// alone: the fixtures of a test project live under it, and a solution
// names the test project, not every fixture (case 0010 R-066, spec C-12).
// A project at the root of the repository exempts nothing, or one root
// project would exempt everything.
//
// The rule reads git only when the change adds a project: a change that
// adds none has nothing to check.
internal sealed class ProjectInSolutionRule : IGitRule
{
    private const string RuleId = "SYG0113";

    // The id of the problem of a solution that does not parse: the rule
    // cannot tell what the solution lists, and a solution that lists
    // nothing would fire on every added project.
    private const string SolutionProblemId = "SYG-SOLUTION";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "new project not in the solution",
        FullDescription: null,
        HelpUri: null,
        Why: "dotnet build and dotnet test on the solution skip a project it does not list, so its tests and analyzers never run; every one of the 91 projects this repository added outside a fixture directory was listed in the pull request that added it, and the 98 it leaves out are fixtures inside a listed test project (#726, #535)",
        Do: "add the project to the solution with dotnet sln add in the same pull request",
        Not: "do not move the project under another project's directory to pass");

    public RuleInputs Needs => RuleInputs.Diff;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        IReadOnlyList<string> added = AddedProjects(context.Change);
        IGitReader? git = context.Git;
        if (added.Count is 0 || git is null)
        {
            return RuleOutcome.Clean;
        }

        try
        {
            return await CheckWithGitAsync(git, context, added, ct).ConfigureAwait(false);
        }
        catch (GitReadException error)
        {
            return RuleOutcome.ProblemOf(GitChangeLoader.GitProblemId, $"SYG0113 could not read the repository: {error.Message}");
        }
    }

    // The check of the rule, with the reader of the repository at hand: the
    // solutions of the head, the projects they list and the findings of the
    // added projects no solution lists.
    private static async Task<RuleOutcome> CheckWithGitAsync(
        IGitReader git,
        RunContext context,
        IReadOnlyList<string> added,
        CancellationToken ct)
    {
        IReadOnlyList<string> files = await git.ListFilesAtAsync(context.Change.HeadSha, ct).ConfigureAwait(false);
        List<string> solutions = [.. files.Where(static path => IsSolution(path))];
        if (solutions.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        List<string> listed = [];
        foreach (string solution in solutions)
        {
            string? text = await git.ReadFileAtAsync(context.Change.HeadSha, solution, ct).ConfigureAwait(false);
            if (text is null)
            {
                continue;
            }

            try
            {
                listed.AddRange(SolutionProjects.Parse(solution, text));
            }
            catch (FormatException error)
            {
                return RuleOutcome.ProblemOf(SolutionProblemId, $"SYG0113 could not read {solution}: {error.Message}");
            }
        }

        List<Finding> findings = [];
        foreach (string project in added)
        {
            if (IsListed(project, listed) || IsNested(project, listed))
            {
                continue;
            }

            findings.Add(Finding(project, solutions));
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The projects the change adds: a `*.csproj` at the head that was not
    // at the base. A moved project is an addition and a deletion, so it
    // counts as one.
    private static IReadOnlyList<string> AddedProjects(GitChange change)
    {
        List<string> added = [];
        foreach (ChangedPath changed in change.ChangedPaths)
        {
            if (changed.Status is 'A' && changed.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                added.Add(changed.Path);
            }
        }

        return added;
    }

    // Whether the path is a solution file: a `.sln` or a `.slnx`.
    private static bool IsSolution(string path)
    {
        return path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);
    }

    // Whether a solution lists the project: the paths are compared without
    // case, because a solution written on Windows names a project with
    // another case than the one the path has.
    private static bool IsListed(string project, IReadOnlyList<string> listed)
        => listed.Contains(project, StringComparer.OrdinalIgnoreCase);

    // Whether the project is under the directory of a project a solution
    // lists: the fixtures of a listed project live under it, and a solution
    // names the project, not its fixtures.
    //
    // A listed project at the root of the repository exempts nothing: its
    // directory is the root, and everything is under it.
    //
    // The directory of the listed project is the whole of it, so a listed
    // project directly under `src/` exempts every project under `src/`.
    // That is C-12 read literally: the exemption is the directory of a
    // listed project, and it is intended (case 0010 R-066, spec C-12).
    private static bool IsNested(string project, IReadOnlyList<string> listed)
    {
        foreach (string path in listed)
        {
            int slash = path.LastIndexOf('/', StringComparison.Ordinal);
            if (slash <= 0)
            {
                continue;
            }

            if (project.StartsWith(path[..slash] + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The finding of an added project that no solution lists: the
    // solutions of the repository, the solution the fix adds the project
    // to, and the fix itself.
    //
    // The fix commits the solution alone: `git commit -a` would commit
    // every modified file of the writer, and the work of the writer that
    // has nothing to do with the solution would travel in the commit.
    private static Finding Finding(string project, IReadOnlyList<string> solutions)
    {
        string target = SolutionProjects.TargetFor(project, solutions) ?? solutions[0];
        string message = $"{project} is a new project that no solution lists ({PathList.Describe(solutions)}): add it to {target}";
        string fix = "dotnet sln " + ShellQuote.Quote(target)
            + " add " + ShellQuote.Quote(project)
            + " && git commit -m " + ShellQuote.Quote("build: list " + FileName(project) + " in " + FileName(target))
            + " -- " + ShellQuote.Quote(target);
        return PathFinding.Create(RuleId, project, message, fix);
    }

    // The name of a file in a path: the last part of it.
    private static string FileName(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? path : path[(slash + 1)..];
    }
}
