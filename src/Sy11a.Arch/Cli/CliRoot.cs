using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

internal static class CliRoot
{
    public static RootCommand Build()
    {
        CliCommandSet commands = CliCommandSet.Build(new CliCommandSetText
        {
            RootDescription = "sy11a-arch: architecture gate for the operator's .NET repositories",
            CheckDescription = "Load the solution and run the architecture checks (skeleton: no rules yet)",
            FullDescription = "Load the whole solution and run every check (default)",
            AffectedDescription = "Run only checks on projects affected by the working-tree changes (vs --base or origin/HEAD)",
            BaseDescription = "Git ref to diff against (with --affected or --changed); --affected defaults to origin/HEAD, --changed to gate.json's targetBranch",
            TargetName = "target",
            TargetDescription = "Solution/project file or directory; defaults to the current directory",
        });

        CliCheckCommand check = commands.Check;
        Option<bool> changed = BuildChangedOption();
        Option<string?> workspace = BuildWorkspaceOption();
        check.Command.Add(changed);
        check.Command.Add(workspace);
        check.Command.SetAction(BuildCheckAction(check, changed, workspace));

        RootCommand root = commands.Root;
        root.Add(BuildInitCommand());
        root.Add(DiagramCommand.BuildCommand());
        root.Add(DebtCommand.BuildCommand());
        return root;
    }

    // The check command's action: the body the command line runs - the
    // shared refusal, the profile-mode validation and the run itself
    // (the profile-mode run or the plain gate). The body lives in the
    // lambda the command line takes, so the action is the flow and not
    // a forwarder.
    private static Func<ParseResult, CancellationToken, Task<int>> BuildCheckAction(
        CliCheckCommand check,
        Option<bool> changed,
        Option<string?> workspace)
    {
        return async (parseResult, cancellationToken) =>
        {
            CliCheckValues values = check.Read(parseResult);

            // Refuse --full with --affected here; all the other flag rules
            // (including --base needs --affected or --changed) are
            // WorkspaceInvocation.ValidateChangedOnly's, with lint's messages.
            if (await values.RefuseCombinedFlagsAsync(check.ToolName).ConfigureAwait(false) is int exitCode)
            {
                return exitCode;
            }

            bool isChanged = parseResult.GetValue(changed);
            string? workspaceValue = parseResult.GetValue(workspace);

            // Profile mode (case 0006, R-001 / R-005 / R-010): --changed
            // and --workspace select profile mode together, and inside it
            // none of the plain gate's targeting or output options may
            // appear - the target comes from gate.json and the reports go
            // to <ws>/reports. The combinations live in WorkspaceInvocation
            // so this action stays small; a broken one is a stderr line and
            // exit 2. arch calls ValidateChangedOnly because its command has
            // neither --self-policy (lint-only) nor a census mode (a lint
            // mode, #1229), so a lone --workspace line names --changed alone.
            string? profileError = WorkspaceInvocation.ValidateChangedOnly(
                isChanged, workspaceValue, values.Full, values.Affected, values.BaseRef, values.Output, values.Target);
            if (profileError is not null)
            {
                await Console.Error.WriteLineAsync($"sy11a-arch: {profileError}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            return isChanged
                ? await new ArchProfileCheckAction(workspace, check.BaseRef).InvokeAsync(parseResult, cancellationToken).ConfigureAwait(false)
                : await CheckCommand.RunAsync(
                    values.Target,
                    values.Output,
                    values.Affected,
                    values.BaseRef,
                    cancellationToken).ConfigureAwait(false);
        };
    }

    private static Option<bool> BuildChangedOption()
    {
        return new("--changed")
        {
            Description = "Gate only the change from the merge base to the working tree, in the repository gate.json names (profile mode, with --workspace)",
        };
    }

    private static Option<string?> BuildWorkspaceOption()
    {
        return new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json, reports go to <ws>/reports (needs --changed)",
        };
    }

    private static Command BuildInitCommand()
    {
        Argument<string?> target = new("target")
        {
            Description = "Solution/project file or directory; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Option<string?> workspace = new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json and the draft architecture.yaml (case 0006 R-050)",
        };

        Command command = new("init", "Draft the repository's first architecture.yaml from the observed edges (case 0003 R-070)")
        {
            target,
            workspace,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            string? workspaceValue = parseResult.GetValue(workspace);
            string? targetValue = parseResult.GetValue(target);
            if (workspaceValue is not null && targetValue is not null)
            {
                await Console.Error.WriteLineAsync(ProfileWorkspaceMessages.WorkspaceAndTargetAreMutuallyExclusive, cancellationToken).ConfigureAwait(false);
                return 2;
            }

            return await InitCommand.RunAsync(targetValue, workspaceValue, cancellationToken).ConfigureAwait(false);
        });

        return command;
    }
}
