using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.Cli;

internal static class CliRoot
{
    // The problem ids of the gate's own failures: a usage error, and a
    // directory that is not a git work tree.
    private const string NoRepositoryProblemId = "SYG-NOREPO";

    private const string CheckCommandName = "check";
    private const string OutputOptionName = "--output";

    public static RootCommand Build()
    {
        return CliRootShape.Build(
            "sy11a-git: branch, commit and pull-request gate",
            BuildCheckCommand());
    }

    // R-002: a command line the parser refused (an unknown option, an option
    // without its value) is a usage error of `check`: exit 2 with a report,
    // as the validation of the options makes it. The parser has already
    // printed its error and the help to stderr, so the report points there;
    // it is written where --output says, else at the default path. A command
    // line that did not reach `check` has no report to write, and exits 2
    // alone.
    internal static async Task<int> ReportUsageErrorAsync(
        RootCommand root,
        ParseResult parseResult,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(args);

        Command? check = root.Subcommands.FirstOrDefault(command => string.Equals(command.Name, CheckCommandName, StringComparison.Ordinal));
        if (check is null || args.Count is 0 || !string.Equals(args[0], CheckCommandName, StringComparison.Ordinal))
        {
            return CheckExitCodes.For(CheckStatus.Error);
        }

        string? output = check.Options
            .OfType<Option<string?>>()
            .Where(option => string.Equals(option.Name, OutputOptionName, StringComparison.Ordinal))
            .Select(option => parseResult.GetValue(option))
            .FirstOrDefault();
        string? repositoryRoot = null;
        try
        {
            repositoryRoot = await ResolveRepositoryRootAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException)
        {
            // No work tree: the report is written only where --output says.
        }

        ToolProblem failure = new(
            CheckOptionValidation.UsageProblemId,
            "usage error: the command line was refused (the error and the help are on stderr)");
        CheckOptions checkOptions = new(
            Base: null,
            Head: "HEAD",
            Branch: null,
            Title: null,
            BodyText: null,
            PullRequest: null,
            Point: GatePoint.LocalCi,
            Output: output,
            RepositoryRoot: repositoryRoot);
        return await CheckCommand.RunAsync(checkOptions, failure, cancellationToken).ConfigureAwait(false);
    }

    private static Command BuildCheckCommand()
    {
        Option<string?> baseRef = BuildBaseOption();
        Option<string?> head = BuildHeadOption();
        Option<string?> branch = BuildBranchOption();
        Option<string?> title = BuildTitleOption();
        Option<string?> bodyFile = BuildBodyFileOption();
        Option<string?> pullRequest = BuildPullRequestOption();
        Option<string?> point = BuildPointOption();
        Option<string?> output = BuildOutputOption();

        Command command = new(CheckCommandName, "Check the branch, its commits and its pull request text against the house rules (skeleton: no rules yet)")
        {
            baseRef,
            head,
            branch,
            title,
            bodyFile,
            pullRequest,
            point,
            output,
        };

        // The action of the check: the body of the run, with the options
        // the command line carries read from the parse.
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            CheckOptionValues options = ReadOptions(parseResult, baseRef, head, branch, title, bodyFile, pullRequest, point, output);
            CheckStart start = await ValidateAndResolveRootAsync(options, cancellationToken).ConfigureAwait(false);
            ToolProblem? failure = start.Failure;
            string? bodyText = null;
            if (failure is null && options.BodyFile is not null)
            {
                bodyText = await ReadBodyFileAsync(options.BodyFile, cancellationToken).ConfigureAwait(false);
                if (bodyText is null)
                {
                    failure = new ToolProblem(
                        CheckOptionValidation.UsageProblemId,
                        $"--body-file could not be read: {options.BodyFile}");
                }
            }

            CheckOptions checkOptions = new(
                options.Base,
                options.Head,
                options.Branch,
                options.Title,
                bodyText,
                start.PullRequestNumber,
                start.Point,
                options.Output,
                start.RepositoryRoot);
            return await CheckCommand.RunAsync(checkOptions, failure, cancellationToken).ConfigureAwait(false);
        });

        return command;
    }

    // The hand-off from the command line to the run: the options are
    // validated, and the work tree the run sits in is looked up even on a
    // refused command line (#879) — the report of the refusal belongs
    // under the root of the repository the run started in, and only a
    // lookup that names none leaves the run without a root.
    private static async Task<CheckStart> ValidateAndResolveRootAsync(CheckOptionValues options, CancellationToken cancellationToken)
    {
        ToolProblem? failure = CheckOptionValidation.Validate(
            options.PullRequest,
            options.Title,
            options.BodyFile,
            options.Point,
            options.Base,
            options.Head,
            options.Branch,
            out int? pullRequestNumber,
            out GatePoint point);
        string? repositoryRoot = null;
        try
        {
            repositoryRoot = await ResolveRepositoryRootAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            // The shared library runs here, not the reader: its failure is not a GitReadException.
            failure ??= new ToolProblem(NoRepositoryProblemId, $"not a git work tree: {ex.Message}");
        }

        return new CheckStart(pullRequestNumber, point, repositoryRoot, failure);
    }

    internal static CheckOptionValues ReadOptions(
        ParseResult parseResult,
        Option<string?> baseRef,
        Option<string?> head,
        Option<string?> branch,
        Option<string?> title,
        Option<string?> bodyFile,
        Option<string?> pullRequest,
        Option<string?> point,
        Option<string?> output)
    {
        return new CheckOptionValues(
            parseResult.GetValue(baseRef),
            parseResult.GetValue(head) ?? "HEAD",
            parseResult.GetValue(branch),
            parseResult.GetValue(title),
            parseResult.GetValue(bodyFile),
            parseResult.GetValue(pullRequest),
            parseResult.GetValue(point),
            parseResult.GetValue(output));
    }

    // The text of the planned pull request body: the file the command line
    // named. A file it cannot read is a usage error, not a failure of the
    // run.
    private static async Task<string?> ReadBodyFileAsync(string path, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The repository the run belongs to: the work tree the current directory
    // is in. The call only reads; it never changes the repository.
    private static async Task<string> ResolveRepositoryRootAsync(CancellationToken cancellationToken)
    {
        // R-005: the argument list goes through the read-only guard of the
        // git reader before the shared library runs it.
        GitCliReader.EnsureAllowed(["rev-parse", "--show-toplevel"]);
        string output = await GitChanges.RunGitAsync(
            Directory.GetCurrentDirectory(),
            ["rev-parse", "--show-toplevel"],
            hint: string.Empty,
            tempIndex: null,
            cancellationToken).ConfigureAwait(false);
        return output.Trim();
    }

    private static Option<string?> BuildBaseOption()
    {
        return new("--base")
        {
            Description = "Git ref the head is compared against (default: the default branch's remote ref)",
        };
    }

    private static Option<string?> BuildHeadOption()
    {
        return new("--head")
        {
            Description = "Git ref of the head side (default: HEAD)",
        };
    }

    private static Option<string?> BuildBranchOption()
    {
        return new("--branch")
        {
            Description = "Name of the branch under check (default: the current branch)",
        };
    }

    private static Option<string?> BuildTitleOption()
    {
        return new("--title")
        {
            Description = "Title of the planned pull request (cannot be combined with --pr)",
        };
    }

    private static Option<string?> BuildBodyFileOption()
    {
        return new("--body-file")
        {
            Description = "Path of the file with the planned pull request body (cannot be combined with --pr)",
        };
    }

    private static Option<string?> BuildPullRequestOption()
    {
        return new("--pr")
        {
            Description = "Number of the pull request; its title, body, base and state are read with gh",
        };
    }

    private static Option<string?> BuildPointOption()
    {
        return new("--point")
        {
            Description = "Point of the run's life: pre-push, pre-create, local-ci or merge (default: local-ci)",
        };
    }

    private static Option<string?> BuildOutputOption()
    {
        return new(OutputOptionName, "-o")
        {
            Description = "Path of the SARIF report",
        };
    }

    internal sealed record CheckOptionValues(
        string? Base,
        string Head,
        string? Branch,
        string? Title,
        string? BodyFile,
        string? PullRequest,
        string? Point,
        string? Output);

    // What the command line handed the run: the pull request and the run
    // point the validation read out of the options, the root the lookup
    // found — null when it names none — and the failure of the command
    // line or of the lookup, when one did.
    internal sealed record CheckStart(
        int? PullRequestNumber,
        GatePoint Point,
        string? RepositoryRoot,
        ToolProblem? Failure);
}
