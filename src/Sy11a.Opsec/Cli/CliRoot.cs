using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// The command line of `sy11a-opsec` (case 0013 R-002): one `check` command with the two modes
// and the target. The problem ids of the gate's own failures: a usage error (SYO-USAGE, in
// CheckOptionValidation) and a target that is no git work tree (SYO-NOREPO, here).
internal static class CliRoot
{
    private const string NoRepositoryProblemId = "SYO-NOREPO";

    private const string CheckCommandName = "check";
    private const string OutputOptionName = "--output";

    public static RootCommand Build()
    {
        return CliRootShape.Build(
            "sy11a-opsec: the gate for protected names, secrets and engagement data in tracked content",
            BuildCheckCommand());
    }

    // R-002: a command line the parser refused (an unknown option, an option without its
    // value) is a usage error of `check`: exit 2 with a report, as the validation of the
    // options makes it. The parser has already printed its error and the help to stderr, so
    // the report points there; it is written where --output says, else at the default path
    // under the root of the repository the run started in, when git names one (#879).
    //
    // The refused command line still shows paths of its own - the `sarif:` line of the
    // default report under the root (M4 of the review over #1300 + #1305) - so the list
    // is loaded for the mask before the report is written: a wall that cannot see its
    // list refuses (R-011), and a refusal that can still see it masks what it shows.
    internal static async Task<int> ReportUsageErrorAsync(RootCommand root, ParseResult parseResult, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(args);

        // A command line that did not reach `check` has no report to write: exit 2 alone.
        if (args.Count is 0 || !string.Equals(args[0], CheckCommandName, StringComparison.Ordinal))
        {
            return CheckExitCodes.For(CheckStatus.Error);
        }

        Command? check = root.Subcommands.FirstOrDefault(command => string.Equals(command.Name, CheckCommandName, StringComparison.Ordinal));
        if (check is null)
        {
            return CheckExitCodes.For(CheckStatus.Error);
        }

        RepositoryRootProbe probed = await ResolveRepositoryRootAsync(target: null, CancellationToken.None).ConfigureAwait(false);
        ToolProblem failure = new(
            CheckOptionValidation.UsageProblemId,
            "usage error: the command line was refused (the error and the help are on stderr)");
        CheckOptions options = new(Staged: false, Output: OutputOf(check, parseResult), RepositoryRoot: probed.Root);
        return await CheckCommand.RunAsync(options, failure, CancellationToken.None).ConfigureAwait(false);
    }

    // The --output path the refused command line named: the check command's own option,
    // read from the parse the refusal came from. Null when the command line named none.
    private static string? OutputOf(Command check, ParseResult parseResult)
    {
        foreach (Option<string?> option in check.Options.OfType<Option<string?>>())
        {
            if (string.Equals(option.Name, OutputOptionName, StringComparison.Ordinal))
            {
                return parseResult.GetValue(option);
            }
        }

        return null;
    }

    private static Command BuildCheckCommand()
    {
        Option<bool> staged = new("--staged")
        {
            Description = "Scan the index blob of every staged added, copied, modified or renamed path",
        };

        Option<bool> full = new("--full")
        {
            Description = "Scan the index blob of every index entry (every tracked file)",
        };

        Argument<string?> target = new("target")
        {
            Description = "Directory inside the repository to scan (default: the current directory)",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Option<string?> output = new(OutputOptionName, "-o")
        {
            Description = "Path of the SARIF report",
        };

        Command command = new(CheckCommandName, "Check tracked content for protected names, secrets and engagement data (SYO0001: the protected list; SYO0002: secret shapes; SYO0003: engagement data)")
        {
            staged,
            full,
            target,
            output,
        };

        // The action of the check: the options read from the parse, the mode validated (R-002's
        // exactly one), the work tree of the target looked up even on a refused command line
        // (#879), and the one hand-off to the command's own run.
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            bool stagedValue = parseResult.GetValue(staged);
            string? targetValue = parseResult.GetValue(target);
            CheckOptions options = new(
                Staged: stagedValue,
                Output: parseResult.GetValue(output),
                RepositoryRoot: null);
            ToolProblem? failure = CheckOptionValidation.Validate(stagedValue, parseResult.GetValue(full));

            // A target token that is shaped like an option is a usage error (R-002), never
            // a SYO-NOREPO that names the option as the path it went looking for.
            ToolProblem? optionShaped = OptionShapedTargetProblem(parseResult, targetValue);
            failure ??= optionShaped;

            // The work tree even here (#879): from the current directory when the target is
            // the option-shaped token no path can be read of.
            RepositoryRootProbe root = await ResolveRepositoryRootAsync(optionShaped is null ? targetValue : null, cancellationToken).ConfigureAwait(false);
            failure ??= root.Problem;
            return await CheckCommand.RunAsync(options with { RepositoryRoot = root.Root }, failure, cancellationToken).ConfigureAwait(false);
        });

        return command;
    }

    // System.CommandLine binds an unknown option to the optional target argument (the same
    // reading the docs gate makes of its root argument, #725), so a target token that is
    // shaped like an option is a usage error of the command line: exit 2 with SYO-USAGE. The
    // tokens of the command line tell where the value stood: a value behind the bare '--' is
    // a path, not an option (#836), and the text of a token is the string it renders as, not
    // its Value - the Value is a type of System.CommandLine.Parsing.
    private static ToolProblem? OptionShapedTargetProblem(ParseResult parseResult, string? targetValue)
    {
        if (targetValue is null)
        {
            return null;
        }

        List<string> tokens = [.. parseResult.Tokens.Select(static token => $"{token}")];
        return CliTokens.OptionShapedError(targetValue, tokens) is { } optionError
            ? new ToolProblem(CheckOptionValidation.UsageProblemId, "usage error: " + optionError)
            : null;
    }

    // The repository the run scans (R-002): the work tree of the target - the current
    // directory when the command line named none. The probe is the shared one of the gates
    // (GitRepositoryRoot.ShowToplevel): git answers the real root, and a target that is no
    // work tree, or a git that cannot say, is the failure the run reports as SYO-NOREPO
    // (#1219 item 5: a refused probe is a refusal, never a root git never confirmed).
    //
    // The SYO-NOREPO messages quote what they were refused with - the target's own path,
    // git's refusal, the resolver's failure - and the quote is named text like any other
    // (M4, m3 of the review over #1300 + #1305): the list is loaded for the mask before
    // the message is built, the quote is masked whole before ShownText.Of cuts it short,
    // and the cut of the quote can no longer split a match in half. A list the mask
    // cannot read leaves the message as it was: nothing is known, so nothing can be
    // masked, and the refusal is already the run's whole outcome.
    private static async Task<RepositoryRootProbe> ResolveRepositoryRootAsync(string? target, CancellationToken ct)
    {
        string start;
        try
        {
            start = Directory.GetCurrentDirectory();
        }
        catch (IOException)
        {
            return new(Root: null, Problem: new ToolProblem(NoRepositoryProblemId, "not a git work tree: the current directory no longer exists"));
        }

        try
        {
            string directory = string.IsNullOrWhiteSpace(target) ? start : Path.GetFullPath(target, start);
            if (File.Exists(directory))
            {
                directory = Path.GetDirectoryName(directory) ?? start;
            }
            else if (!Directory.Exists(directory))
            {
                await CheckCommand.LoadFragmentsForMaskingAsync(ct).ConfigureAwait(false);
                return new(Root: null, Problem: new ToolProblem(NoRepositoryProblemId, $"not a git work tree: the target does not exist ({ShownText.Of(ProtectedText.Mask(target ?? start))})"));
            }

            GitProbeResult probe = GitRepositoryRoot.ShowToplevel(directory);
            if (probe.Root is { } root)
            {
                return new(root, Problem: null);
            }

            await CheckCommand.LoadFragmentsForMaskingAsync(ct).ConfigureAwait(false);
            return new(
                Root: null,
                Problem: new ToolProblem(
                    NoRepositoryProblemId,
                    probe.Refusal is { } refusal
                        ? $"not a git work tree: {ShownText.Of(ProtectedText.Mask(refusal))}"
                        : "not a git work tree: git named no repository here"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            await CheckCommand.LoadFragmentsForMaskingAsync(ct).ConfigureAwait(false);
            return new(Root: null, Problem: new ToolProblem(NoRepositoryProblemId, $"not a git work tree: the target cannot be resolved ({ShownText.Of(ProtectedText.Mask(ex.Message))})"));
        }
    }

    // The root the probe named, and the problem that replaces it when none did: one of the
    // two is always null.
    private sealed record RepositoryRootProbe(string? Root, ToolProblem? Problem);
}
