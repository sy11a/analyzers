using System.CommandLine;

namespace Sy11a.Arch.Cli;

// `sy11a-arch diagram [--module <name>] [--workspace <dir>]` (case 0004
// R-055, R-057; case 0006 R-050 for `--workspace`).
//
// Loads the solution through `ArchCommandTarget.ResolveAsync`: load
// failure -> SY-LOAD (exit 2); missing or invalid manifest -> SY-MANIFEST
// (exit 2); `SY-POLICYVERSION` mismatch -> exit 2 (except in profile
// mode, R-051). Prints a Mermaid `flowchart LR` to stdout (R-057).
// Writes no file. Exit 0 on success.
//
// Without `--module`: the module diagram.
// With `--module <name>`: the per-module subgraph. An unknown name
// exits 2 and lists the known names.
internal static class DiagramCommand
{
    private static async Task<int> RenderAsync(LoadCommandResult loaded, string? moduleName)
    {
        if (loaded is LoadCommandResult.Failed failed)
        {
            await Console.Error.WriteLineAsync(failed.Message, CancellationToken.None).ConfigureAwait(false);
            return failed.ExitCode;
        }

        LoadCommandResult.Ready ready = (LoadCommandResult.Ready)loaded;
        DiagramRenderer.Result rendered = !string.IsNullOrEmpty(moduleName)
            ? DiagramRenderer.RenderModuleSubgraph(ready.Manifest, moduleName, ready.Uses.Uses)
            : DiagramRenderer.RenderModuleDiagram(ready.Manifest, ready.Uses.Uses);

        if (!rendered.ModuleExists)
        {
            string known = string.Join(", ", rendered.KnownModules);
            await Console.Error.WriteLineAsync($"sy11a-arch: unknown module '{moduleName}'; known modules: {known}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        Console.Write(rendered.Mermaid);
        return 0;
    }

    // Used by `CliRoot.BuildCommand`.
    public static Command BuildCommand()
    {
        Argument<string?> target = new("target")
        {
            Description = "Solution/project file or directory; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Option<string?> module = new("--module")
        {
            Description = "Print a subgraph for the named module with its layers as nodes",
        };

        Option<string?> workspace = new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json and architecture.yaml (case 0006 R-050)",
        };

        Command command = new("diagram", "Print the manifest's module/layer diagram as a Mermaid flowchart (case 0004 R-055)")
        {
            target,
            module,
            workspace,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            string? targetValue = parseResult.GetValue(target);
            string? moduleValue = parseResult.GetValue(module);
            string? workspaceValue = parseResult.GetValue(workspace);

            ArchLoadedContext? context = await ArchCommandTarget.ResolveAsync(targetValue, workspaceValue, gatherUses: true, cancellationToken).ConfigureAwait(false);
            if (context is null)
            {
                return 2;
            }

            return await RenderAsync(context.Result, moduleValue).ConfigureAwait(false);
        });

        return command;
    }
}
