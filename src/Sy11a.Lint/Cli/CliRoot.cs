using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Cli;

internal static class CliRoot
{
    public static RootCommand Build()
    {
        CliCommandSet commands = CliCommandSet.Build(new CliCommandSetText
        {
            RootDescription = "sy11a-lint: code-quality gate for the operator's .NET repositories",
            CheckDescription = "Build the target, collect SARIF logs, and report findings",
            FullDescription = "Build and check the whole solution (default)",
            AffectedDescription = "Build and check only projects affected by the working-tree changes (vs --base or origin/HEAD)",
            BaseDescription = "Git ref to diff against (with --affected or --changed); --affected defaults to origin/HEAD, --changed to gate.json's targetBranch",
            OutputDescription = "Path of the merged SARIF report",
            TargetName = "target",
            TargetDescription = "Solution/project file or directory; defaults to the current directory",
        });

        CliCheckCommand check = commands.Check;
        Option<bool> selfPolicy = BuildSelfPolicyOption();
        Option<bool> changed = BuildChangedOption();
        Option<bool> census = BuildCensusOption();

        // The workspace option: the profile-mode actions (the census mode
        // and the --changed mode) take the option itself - they read the
        // value from the parse - so the option is what is threaded into
        // them, not the value.
        Option<string?> workspace = BuildWorkspaceOption();
        check.Command.Add(selfPolicy);
        check.Command.Add(changed);
        check.Command.Add(census);
        check.Command.Add(workspace);
        check.Command.SetAction(BuildCheckAction(check, selfPolicy, changed, census, workspace));

        RootCommand root = commands.Root;
        root.Add(BuildBumpCommand());
        return root;
    }

    // The check command's action: the body the command line runs - the
    // shared refusal, the profile-mode validation, the advisory line and
    // the run itself (the census mode, the profile-mode run or the plain
    // gate). The body lives in the lambda the command line takes, so the
    // action is the flow and not a forwarder.
    private static Func<ParseResult, CancellationToken, Task<int>> BuildCheckAction(
        CliCheckCommand check,
        Option<bool> selfPolicy,
        Option<bool> changed,
        Option<bool> census,
        Option<string?> workspace)
    {
        return async (parseResult, cancellationToken) =>
        {
            CliCheckValues values = check.Read(parseResult);

            int? refusal = await values.RefuseCombinedFlagsAsync(check.ToolName).ConfigureAwait(false);
            if (refusal is int code)
            {
                return code;
            }

            bool selfPolicyValue = parseResult.GetValue(selfPolicy);
            bool isChanged = parseResult.GetValue(changed);
            bool isCensus = parseResult.GetValue(census);
            string? workspaceValue = parseResult.GetValue(workspace);

            // Profile mode (#293): --changed with --workspace; the census
            // mode (#1229): --census with --workspace. The option
            // combinations live in WorkspaceInvocation so this action stays
            // small; a broken one is a stderr line and exit 2.
            string? profileError = ValidateMode(values, isChanged, isCensus, selfPolicyValue, workspaceValue);
            if (profileError is not null)
            {
                await Console.Error.WriteLineAsync($"sy11a-lint: {profileError}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            // #995 item 3: the accepted limit of a root run is printed before
            // the run starts: a notice, never a refusal - the exit code and the
            // verdict of the report are the ones the run would have had without
            // it. The rule, the words and the line's shape live in the gate
            // (Sy11a.Gate.RootUserAdvisory), which the lint asks for its line.
            if (Sy11a.Gate.RootUserAdvisory.CurrentLine(check.ToolName) is { } advisoryLine)
            {
                await Console.Error.WriteLineAsync(advisoryLine, cancellationToken).ConfigureAwait(false);
            }

            // The census mode (#1229): the census counts the whole repository
            // of the workspace, so it runs alone - the --changed branch below
            // gates the change. The census body is CensusAction's; this
            // branch enters it from this action's own multi-await flow.
            if (isCensus)
            {
                return await new CensusAction(workspace, TimeProvider.System).InvokeAsync(parseResult, cancellationToken).ConfigureAwait(false);
            }

            if (isChanged)
            {
                // The profile mode run: the shared prologue (the workspace
                // probe, the settings load, the exception mapping) with the
                // check command's own body.
                return await new ProfileCheckAction(workspace, check.BaseRef).InvokeAsync(parseResult, cancellationToken).ConfigureAwait(false);
            }

            return await CheckCommand.RunAsync(
                values.Target, values.Output, values.Affected,
                selfPolicyValue, values.BaseRef, cancellationToken).ConfigureAwait(false);
        };
    }

    // The option combinations of the two profile modes (#293, #1229): the
    // rules live in WorkspaceInvocation, so lint and arch print the same
    // line for the same mistake. This helper only carries the lint's values
    // there (the mode flags and the workspace come from the command line);
    // it is a helper of its own so the action stays inside the MA0051 line
    // budget.
    private static string? ValidateMode(
        CliCheckValues values,
        bool changed,
        bool census,
        bool selfPolicy,
        string? workspace)
    {
        return WorkspaceInvocation.Validate(
            changed: changed, census: census,
            workspace: workspace,
            full: values.Full,
            affected: values.Affected,
            baseRef: values.BaseRef,
            output: values.Output,
            selfPolicy: selfPolicy,
            target: values.Target);
    }

    private static Command BuildBumpCommand()
    {
        Argument<string> version = new("version")
        {
            Description = "The Sy11a.Analyzers version to pin; must equal this sy11a-lint's own package version",
            Arity = ArgumentArity.ExactlyOne,
        };
        Argument<string?> target = BuildTargetArgument();

        Command command = new("bump", "Pin Sy11a.Analyzers to <version>, install the matching Sy11a.Templates, and check the repository")
        {
            version,
            target,
        };

        command.SetAction(BumpCommand.Invocation(version, target));

        return command;
    }

    private static Option<bool> BuildSelfPolicyOption()
    {
        return new("--self-policy")
        {
            Description = "Allow the lint to trust in-tree package files and the repository root's Directory.Build.props as their source. Only this repository's own verification uses this.",
        };
    }

    private static Argument<string?> BuildTargetArgument()
    {
        return new("target")
        {
            Description = "Solution/project file or directory; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };
    }

    private static Option<bool> BuildChangedOption()
    {
        return new("--changed")
        {
            Description = "Gate only the change from the merge base to the working tree, in the repository gate.json names (profile mode, with --workspace)",
        };
    }

    // The census mode's option (#1229): the census counts the findings per
    // rule, files and language versions over the workspace's repository. It
    // was a command of its own; it is a mode of check now, so the option
    // carries the words the old command's description had.
    private static Option<bool> BuildCensusOption()
    {
        return new("--census")
        {
            Description = "Count findings per rule, files, and language versions over the workspace's repositories (profile mode, needs --workspace)",
        };
    }

    private static Option<string?> BuildWorkspaceOption()
    {
        return new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json, reports go to <ws>/reports (needs --changed or --census)",
        };
    }
}
