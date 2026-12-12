namespace Sy11a.Cli;

/// <summary>
/// The values of the check command's shared options (case 0012, R-003):
/// what <see cref="CliCheckCommand.Read"/> reads from one parse of the
/// command line. A tool's check action reads them once, runs the shared
/// refusal on them, and carries the record through its own per-tool work.
/// </summary>
/// <param name="Full">The --full flag: the whole-check arm, the default.</param>
/// <param name="Affected">The --affected flag: the change-only arm.</param>
/// <param name="BaseRef">The --base ref, or null when the command line has none.</param>
/// <param name="Output">The --output path, or null when the command line has none.</param>
/// <param name="Target">The positional target, or null when the command line names none.</param>
public sealed record CliCheckValues(bool Full, bool Affected, string? BaseRef, string? Output, string? Target)
{
    /// <summary>
    /// The refusal every check action runs first on the shared values:
    /// --affected and --full cannot be combined. Writes the tool's own
    /// refusal line to the error stream and returns 2 when the pair is
    /// combined; returns null when the values pass, so the tool goes on
    /// with its own checks.
    /// </summary>
    /// <param name="toolName">The tool's own name, the prefix of its refusal line.</param>
    /// <returns>The exit code 2 on the combined pair, or null to go on.</returns>
    public async Task<int?> RefuseCombinedFlagsAsync(string toolName)
    {
        if (!Full || !Affected)
        {
            return null;
        }

        await Console.Error.WriteLineAsync($"{toolName}: --affected and --full cannot be combined", CancellationToken.None).ConfigureAwait(false);
        return 2;
    }
}
