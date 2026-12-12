using System.CommandLine;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static class RootCommandBuilder
{
    public static RootCommand Build()
    {
        RootCommand root =
        [
            with("Sy11a.Catalog: dev-only tool that enumerates the analyzer rules a consumer of Sy11a.Analyzers gets"),
            BuildGenerateCommand(),
            BuildAuditCommand(),
        ];
        root.SetAction(async (_, cancellationToken) =>
        {
            ParseResult help = root.Parse(["--help"]);
            // The help's own exit code is not the action's answer (the action
            // returns 0), so the invocation is awaited as a Task and its value
            // dropped.
            Task helpTask = help.InvokeAsync(configuration: null, cancellationToken);
            await helpTask.ConfigureAwait(false);
            return 0;
        });
        return root;
    }

    private static Command BuildGenerateCommand()
    {
        Option<string?> output = new("--output", "-o")
        {
            Description = "Output path for rules.json (default: <repository root>/catalog/rules.json)",
        };

        Command command = new("generate", "Write catalog/rules.json: every diagnostic rule of every analyzer a consumer gets, with metadata and the policy decision")
        {
            output,
        };
        // The command's own action: the repository root is resolved when
        // the action runs, by the gate's git probe, and a probe that
        // refuses fails the command closed (the refusal is on stderr, the
        // exit code is 2).
        command.SetAction(GenerateCommand.Invocation(output, directory => GitRepositoryRoot.ShowToplevel(directory)));

        return command;
    }

    private static Command BuildAuditCommand()
    {
        Option<string?> corpus = new("--corpus")
        {
            Description = "Path to corpus.json (default: <repository root>/catalog/corpus.json)",
        };
        Option<string?> output = new("--output", "-o")
        {
            Description = "Output path for audit.json (default: <repository root>/catalog/audit.json or audit-policy.json with --policy)",
        };
        Option<string?> onlyName = new("--only")
        {
            Description = "Audit only the repository whose name matches",
        };
        Option<bool> keep = new("--keep")
        {
            Description = "Keep the temporary copy under Path.GetTempPath()",
        };
        Option<bool> policy = new("--policy")
        {
            Description = "Audit under the package policy (errors downgraded to warnings) instead of every catalog rule on",
        };
        Option<bool> noFetch = new("--no-fetch")
        {
            Description = "Do not run git fetch; resolve refs against what the repositories already have",
        };
        Option<string?> at = new("--at")
        {
            Description = "Audit the commits recorded in an earlier audit.json instead of resolving refs (no fetch)",
        };

        Command command = new("audit", "Build each corpus repository in a temporary copy with every catalog rule on as a warning and write catalog/audit.json")
        {
            corpus,
            output,
            onlyName,
            keep,
            policy,
            noFetch,
            at,
        };
        // The command's own action: the repository root is resolved when
        // the action runs, by the gate's git probe, and a probe that
        // refuses fails the command closed (the refusal is on stderr, the
        // exit code is 2).
        command.SetAction(AuditCommand.Invocation(corpus, output, onlyName, keep, policy, noFetch, at, directory => GitRepositoryRoot.ShowToplevel(directory)));

        return command;
    }
}