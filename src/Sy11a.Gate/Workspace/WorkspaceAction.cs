using System.Reflection;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Workspace;

// The shared profile-mode prologue (case 0006 step 3): the workspace
// check, the R-001 / R-004 write-safety probe, the settings load, the
// base-ref default and the exception -> SY-WORKSPACE / SY-GIT /
// mapped-tool-problem / SY-INTERNAL mapping. Every profile-mode command
// (lint's `check --changed --workspace` and its census, arch's
// `check --changed --workspace`) derives from it and holds its own body;
// the flow exists once, here.
//
// The command layer's own input is the type parameter: the command reads
// its arguments from it (lint and arch read them from the parse result),
// so the gate never names a CLI type. The three hooks are the seam: the
// arguments are read synchronously, the tool's own exception kinds are
// mapped synchronously, and the tool's body is the async part - a real
// multi-await body, never a forwarder.
public abstract class WorkspaceAction<TInput>(
    WorkspaceTool tool,
    WorkspaceErrorReport errorReport,
    Assembly versionAssembly)
{
    // The workspace directory and the base-ref override, read from the
    // command's own input.
    protected abstract WorkspaceArguments ReadArguments(TInput input);

    // The tool's own exception kinds (lint's ProfileException and
    // TrustFailureException, anything a tool adds later) mapped to a
    // profile problem; null for an exception the tool does not know, so
    // the SY-INTERNAL fallback runs.
    protected abstract ProfileProblem? MapToolException(Exception exception);

    // The command's own body. It runs inside the prologue's guards: the
    // workspace is confirmed safe to write into, the settings are loaded
    // and the base ref is resolved (never null here - the prologue takes
    // gate.json's target branch when the command line names none).
    protected abstract Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct);

    // The prologue itself. The workspace-not-found arm is the early
    // return; every other failure is the catch ladder below.
    public async Task<int> InvokeAsync(TInput input, CancellationToken ct)
    {
        WorkspaceArguments arguments = ReadArguments(input);
        string workspaceFullPath = Path.GetFullPath(arguments.Workspace);
        if (!Directory.Exists(workspaceFullPath))
        {
            await Console.Error.WriteLineAsync($"{tool.Name}: workspace not found: {arguments.Workspace}", ct).ConfigureAwait(false);
            return CheckExitCodes.ToolFailure;
        }

        // R-001 / R-004: profile mode writes nothing into the repository, and
        // <ws>/reports/* is the only place the report file is allowed to land.
        // Anything thrown before the workspace is confirmed safe to write into
        // (any ProfileException or WorkspaceException from
        // WorkspaceSettings.LoadAsync - no gate.json, invalid JSON, a wrong
        // engine.version - or anything the catch-all below catches before the
        // check) reaches an error handler that would otherwise write into
        // <ws>/reports/*. workspaceWritable starts false and only flips to
        // true in two cases:
        //  - the workspace has no `.git` directory or file on the way up to
        //    the file system root (WorkspaceLocation.IsInsideAnyRepository
        //    returns false): a valid workspace with a bad gate.json still
        //    gets its error report (R-005);
        //  - the workspace is inside a work tree and
        //    WorkspaceLocation.EnsureOutsideRepository confirms it is OUTSIDE
        //    the repository gate.json names.
        // Any failure of the probe (resolving the path or walking to a parent
        // throws) returns true (fail closed): WorkspaceLocation.IsInsideAnyRepository
        // claims the workspace IS inside a repository, and the report goes to
        // stdout instead of being written somewhere the gate cannot vouch for.
        bool workspaceWritable = !WorkspaceLocation.IsInsideAnyRepository(workspaceFullPath);

        string toolVersion = WorkspaceEngine.VersionOf(versionAssembly);
        string? baseRef = arguments.BaseRef;
        try
        {
            WorkspaceSettings settings = await WorkspaceSettings.LoadAsync(workspaceFullPath, toolVersion, tool.Name, ct).ConfigureAwait(false);
            baseRef ??= settings.TargetBranch;
            WorkspaceLocation.EnsureOutsideRepository(workspaceFullPath, settings.Repository);
            workspaceWritable = true;
            return await RunToolAsync(workspaceFullPath, settings, baseRef, toolVersion, ct).ConfigureAwait(false);
        }
        catch (WorkspaceException ex)
        {
            return errorReport.ReportOrStdout(workspaceFullPath, workspaceWritable, baseRef, toolVersion, new ProfileProblem("SY-WORKSPACE", ex.Message));
        }
        catch (Exception ex) when (ex is AffectedException or BuildSandboxException)
        {
            // #1388: a sandbox refusal (the temp root's TMPDIR, WorkspaceTempRoot.Create) is SY-SANDBOX, exit 2.
            return errorReport.ReportOrStdout(workspaceFullPath, workspaceWritable, baseRef, toolVersion, new ProfileProblem(ProblemId(ex), ex.Message));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not WorkspaceException and not AffectedException and not BuildSandboxException and not OperationCanceledException)
        {
            return HandleUnexpected(workspaceFullPath, workspaceWritable, baseRef, toolVersion, ex);
        }
    }

    // #1388: the id a sandbox refusal or a failed git read is reported
    // under - SY-SANDBOX for a sandbox refusal (thrown as such, or carried by
    // the diff's AffectedException), SY-GIT otherwise.
    private static string ProblemId(Exception ex) =>
        ex is AffectedException affected ? affected.ProblemIdOr("SY-GIT") : "SY-SANDBOX";

    // The catch-all path. The tool's own mapper (lint's ProfileException /
    // TrustFailureException -> SY-* code, anything else each tool adds)
    // gets first crack: a non-null problem is reported through the shared
    // error-report writer exactly like a known failure, exit 2, and the
    // report is written only when workspaceWritable is true. The
    // SY-INTERNAL fallback writes the exception type and full text to
    // stderr so the operator can see what crashed before the gate reports
    // "internal error", and emits the SY-INTERNAL problem with the same
    // message the tool's own copies use.
    private int HandleUnexpected(
        string workspaceFullPath,
        bool workspaceWritable,
        string? baseRef,
        string toolVersion,
        Exception ex)
    {
        ProfileProblem? mapped = MapToolException(ex);
        if (mapped is not null)
        {
            return errorReport.ReportOrStdout(workspaceFullPath, workspaceWritable, baseRef, toolVersion, mapped);
        }

        Console.Error.WriteLine($"{tool.Name}: internal error: {ex.GetType().FullName}: {ex.Message}");
        Console.Error.WriteLine(ex.ToString());
        return errorReport.ReportOrStdout(workspaceFullPath, workspaceWritable, baseRef, toolVersion,
            new ProfileProblem("SY-INTERNAL", "an unexpected exception aborted the run; see stderr for details"));
    }
}
