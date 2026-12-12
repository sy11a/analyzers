using System.Runtime.Versioning;
using System.Text;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The real-bwrap attacks the sandbox rows run, shared by the arch tool plans' rows here (ToolPlanFixture,
/// ToolPlanToolPathFolderTests, BuildSandboxGateStoreBwrapTests) and the lint plans' rows in Sy11a.Lint.Tests (linked, not
/// copied: SYA1201): the script runner, the refusal errors, the <c>--tool-path</c> folder attack (#1510, #1511) and the local
/// store attack (#1513).
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class SandboxAttacks
{
    // EBUSY: the rename of a mount point (a pinned store or one of its ancestors).
    public const string Busy = "Device or resource busy";

    // EROFS: a write, or a rename, inside a folder bound read-only.
    public const string ReadOnly = "Read-only file system";

    // Overwrites the shim $1, creates the folder $2 and renames $3 to $3.x; one `done <arg>` or `refused <arg>: <error>` line
    // each.
    private const string ToolPathScript =
        "if out=$( (printf x > \"$1\") 2>&1 ); then echo \"done $1\"; else echo \"refused $1: $out\"; fi; "
        + "if out=$(mkdir -p \"$2\" 2>&1); then echo \"done $2\"; else echo \"refused $2: $out\"; fi; "
        + "if out=$(mv \"$3\" \"$3.x\" 2>&1); then echo \"done $3\"; else echo \"refused $3: $out\"; fi";

    // Creates the folder $1 and renames $2 to $2.x; one `done <arg>` or `refused <arg>: <error>` line each.
    private const string LocalStoreScript =
        "if out=$(mkdir -p \"$1\" 2>&1); then echo \"done $1\"; else echo \"refused $1: $out\"; fi; "
        + "if out=$(mv \"$2\" \"$2.x\" 2>&1); then echo \"done $2\"; else echo \"refused $2: $out\"; fi";

    // Runs `/bin/sh -c script sh args...` in a real bwrap under `sandbox`, started the way BuildProcess starts it
    // (BuildSandboxArguments.Command: bwrap by the plan's path, or for a restore the plan's setpriv, unshare and pasta chain in
    // front of it, #1438 part b); answers its stdout lines. A run that fails or exits non-zero fails the row.
    public static async Task<string[]> RunInBwrapAsync(BuildSandbox sandbox, string workingDirectory, string script, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(
            sandbox,
            BuildSandboxArguments.Build(sandbox, workingDirectory, "/bin/sh", ["-c", script, "sh", .. args]));
        BoundedChild.Run run = await BoundedChild.RunAsync(
            ChildProcessStartInfo.Create(program, arguments, workingDirectory), cap: 64 * 1024, stderrCap: 64 * 1024, TimeSpan.FromMinutes(2), cancellationToken);
        string output = Encoding.UTF8.GetString(run.OutputBytes());
        Assert.True(run.Failure is null && run.ExitCode is 0, "stdout: " + output + "; stderr: " + Encoding.UTF8.GetString(run.ErrorBytes()));
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    // The write into `file` failed read-only (EROFS).
    public static void AssertRefusedReadOnly(string[] lines, string file)
    {
        string refused = Assert.Single(lines, line => line.StartsWith("refused " + file + ": ", StringComparison.Ordinal));
        Assert.EndsWith(ReadOnly, refused, StringComparison.Ordinal);
    }

    // #1510, #1511: in a real bwrap under `sandbox`, whose plan binds the `--tool-path` folder `toolPath` read-only whole, the
    // sandboxed code cannot overwrite the shim `<path>/sy11a-lint` (EROFS), create `<path>/.store/sy11a.test/x`, a gate id
    // absent from the store (EROFS), or rename `<path>` (EBUSY, pinned); the host tree is as it was, `tool` included.
    public static async Task AssertToolPathHeldAsync(BuildSandbox sandbox, string workingDirectory, string toolPath, string tool, CancellationToken cancellationToken)
    {
        string shim = Path.Combine(toolPath, "sy11a-lint");
        await File.WriteAllTextAsync(shim, "shim", cancellationToken);
        string absent = Path.Combine(toolPath, ".store", "sy11a.test", "x");

        string[] lines = await RunInBwrapAsync(sandbox, workingDirectory, ToolPathScript, [shim, absent, toolPath], cancellationToken);

        Assert.Equal(3, lines.Length);
        AssertRefusedReadOnly(lines, shim);
        AssertRefusedReadOnly(lines, absent);
        Assert.Equal("shim", await File.ReadAllTextAsync(shim, cancellationToken));
        AssertPinnedAndKept(lines[2], toolPath, absent, tool);
    }

    // #1513: in a real bwrap under `sandbox`, whose plan binds the local tool store `store` read-only whole, the sandboxed code
    // cannot create `<store>/sy11a.test/x`, a gate id absent from the store (EROFS), or rename the store (EBUSY, pinned); the
    // host tree is as it was, `tool` included.
    public static async Task AssertLocalStoreHeldAsync(BuildSandbox sandbox, string workingDirectory, string store, string tool, CancellationToken cancellationToken)
    {
        string absent = Path.Combine(store, "sy11a.test", "x");

        string[] lines = await RunInBwrapAsync(sandbox, workingDirectory, LocalStoreScript, [absent, store], cancellationToken);

        Assert.Equal(2, lines.Length);
        AssertRefusedReadOnly(lines, absent);
        AssertPinnedAndKept(lines[1], store, absent, tool);
    }

    // The rename of the pinned `folder` failed busy (EBUSY, its `line`), and the host tree is as it was: no `absent` gate id
    // folder, no `<folder>.x`, and `tool` still at its spelling.
    private static void AssertPinnedAndKept(string line, string folder, string absent, string tool)
    {
        Assert.StartsWith("refused " + folder + ": ", line, StringComparison.Ordinal);
        Assert.EndsWith(Busy, line, StringComparison.Ordinal);
        Assert.False(Path.Exists(Path.GetDirectoryName(absent)), "the sandbox created a gate id in the store");
        Assert.False(Path.Exists(folder + ".x"), "the pinned folder was renamed on the host");
        Assert.True(Directory.Exists(tool), "the tool directory left its spelling on the host");
    }
}
