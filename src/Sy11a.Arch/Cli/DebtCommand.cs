using System.CommandLine;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// `sy11a-arch debt [target...] [--add-new]` (case 0004 R-066 to R-069).
// Loads one or more solution or project targets, measures the loaded
// projects, reads the manifest's `metric_debt`, and refreshes the
// block: removes paid entries, tightens too-loose values, leaves
// regressions alone (they are reported, never raised), and on
// `--add-new` writes the new entries the run would otherwise surface
// as `would add`. Pre-write validation: the new text must parse
// cleanly, and a re-evaluation with the new entries must come back
// clean except for the entries the run explicitly chose to leave
// outstanding (`regressed` always; `would add` only when `--add-new`
// was not passed). The file is written atomically; an unchanged
// manifest is left alone. Exit 0 when nothing is outstanding, 1
// when a `regressed` entry remains or `would add` was not written,
// 2 on a tool failure.
//
// `--workspace <ws>` is refused (case 0006 R-051): debt rewrites the
// manifest, and in profile mode the gate never changes the workspace
// manifest. The refusal lives in `BuildCommand`'s SetAction so the
// command's signature (which tests call directly) stays unchanged.
internal static class DebtCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> targets, bool addNew, CancellationToken cancellationToken)
    {
        string workingDirectory = Directory.GetCurrentDirectory();
        IReadOnlyList<string> resolvedTargets = targets.Count is 0 ? [workingDirectory] : targets;

        IReadOnlyList<string>? targetFullPaths = await DebtTargetResolver.ResolveAsync(resolvedTargets, cancellationToken).ConfigureAwait(false);
        if (targetFullPaths is null)
        {
            return 2;
        }

        // #881: every target must resolve to the SAME repository root;
        // a refusal of any target, or two different roots, is exit 2.
        if (await ResolveCommonRootAsync(targetFullPaths).ConfigureAwait(false) is not { } repositoryRoot)
        {
            return 2;
        }

        DebtManifestResolution? manifest = await DebtManifestResolver.ResolveAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            return 2;
        }

        DebtLoadResult? loaded = await DebtTargetLoader.LoadAllAsync(targetFullPaths, workingDirectory, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return 2;
        }

        DebtSplitEntries split = DebtEntrySplitter.Split(manifest.Manifest, loaded.ProjectsByAssembly);
        List<ProjectInputs> projectInputs = DebtProjectMeasurer.MeasureAll(loaded.ProjectsByAssembly, loaded.SolutionsByProject, split.LoadedByProject, cancellationToken, manifest.RepositoryRoot);
        DebtMergeOutcome merge = DebtMerge.Merge(projectInputs, split.NotLoaded);
        DebtExecution execution = DebtExecutionBuilder.Build(merge, addNew);

        DebtApplyOutcome outcome = await DebtApplier.ApplyAndValidateAsync(manifest.ManifestPath, loaded.ProjectsByAssembly, loaded.SolutionsByProject, execution, cancellationToken, manifest.RepositoryRoot).ConfigureAwait(false);
        if (outcome is DebtApplyOutcome.Failed)
        {
            return 2;
        }

        DebtReportWriter.Write(execution.Report, Console.Out);
        return execution.Report.HasOutstandingFailures ? 1 : 0;
    }

    // #881: every target must resolve to the SAME repository root
    // (the shared target resolver refuses a target named through a
    // folder link inside the repository). #1219 item 5: a git probe
    // that refuses (no trusted git, a start failure, a timeout) is one
    // of those refusals too - the resolver replaces the lexical
    // fallback with the refusal, and the report names the probe's own
    // text. The refusal and the two-roots diagnostics go to stderr;
    // null means exit 2, any other value is the common root.
    private static async Task<string?> ResolveCommonRootAsync(IReadOnlyList<string> targetFullPaths)
    {
        if (await CliTargetRoot.ResolveOrReportAsync(targetFullPaths[0], "sy11a-arch", Console.Error, directory => GitRepositoryRoot.ShowToplevel(directory)).ConfigureAwait(false) is not { } repositoryRoot)
        {
            return null;
        }

        foreach (string targetFullPath in targetFullPaths.Skip(1))
        {
            if (await CliTargetRoot.ResolveOrReportAsync(targetFullPath, "sy11a-arch", Console.Error, directory => GitRepositoryRoot.ShowToplevel(directory)).ConfigureAwait(false) is not { } otherRoot)
            {
                return null;
            }

            if (!PathHelper.PathsEqual(repositoryRoot, otherRoot))
            {
                await Console.Error.WriteLineAsync($"sy11a-arch: the debt targets span two repository roots: '{repositoryRoot}' and '{otherRoot}'", CancellationToken.None).ConfigureAwait(false);
                return null;
            }
        }

        return repositoryRoot;
    }

    public static Command BuildCommand()
    {
        Argument<string[]> targets = new("target")
        {
            Description = "Solution/project file or directory; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrMore,
        };

        Option<bool> addNew = new("--add-new")
        {
            Description = "Also write the new debt entries (R-067). Without this flag, only shrinking is written.",
        };

        // R-051: profile mode never rewrites the workspace manifest. Refused
        // by the SetAction below (exit 2), not by RunAsync, so the command's
        // signature stays the one the tests call directly.
        Option<string?> workspace = new("--workspace")
        {
            Description = "Profile-mode workspace directory: refused by debt (case 0006 R-051)",
        };

        Command command = new("debt", "Refresh the metric_debt block of architecture.yaml from the current measurement (case 0004 R-066)")
        {
            targets,
            addNew,
            workspace,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (parseResult.GetValue(workspace) is not null)
            {
                await Console.Error.WriteLineAsync("sy11a-arch: debt does not run in profile mode: the gate never rewrites the workspace manifest (0006 R-051)", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            string[] values = parseResult.GetValue(targets) ?? [];
            return await RunAsync(values, parseResult.GetValue(addNew), cancellationToken).ConfigureAwait(false);
        });

        return command;
    }
}