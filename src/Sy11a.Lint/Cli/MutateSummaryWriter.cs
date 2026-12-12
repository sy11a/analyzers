using Sy11a.Gate.Affected;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli;

// Reads `artifacts/sy11a-test/mutate.json` and the current HEAD, hands
// them to the pure renderer in `Sy11a.Lint.Report.MutateSummary`. Empty
// string when the file is absent; a read or git failure becomes a single
// warning line, never an exception (the summary is advisory).
internal static class MutateSummaryWriter
{
    public static async Task<string> RenderAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        string jsonPath = Path.Combine(repositoryRoot, MutateSummary.RelativePath);
        if (!File.Exists(jsonPath))
        {
            return string.Empty;
        }

        string jsonText;
        try
        {
            jsonText = await File.ReadAllTextAsync(jsonPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MutateSummary.RenderUnreadable(ex.Message);
        }

        MutateSummary.ParseResult parsed = MutateSummary.TryParse(jsonText);
        if (parsed.Value is null)
        {
            return MutateSummary.RenderUnreadable(parsed.Reason ?? "invalid");
        }

        MutateSummary.Report value = parsed.Value;
        string? currentHeadSha = await TryReadHeadAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        return MutateSummary.Render(value, currentHeadSha);
    }

    // `git rev-parse HEAD` through the shared runner; failure is HEAD unknown.
    private static async Task<string?> TryReadHeadAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        try
        {
            string output = await GitChanges.RunGitAsync(
                repositoryRoot, ["rev-parse", "HEAD"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
            string trimmed = output.Trim();
            return trimmed.Length is 0 ? null : trimmed;
        }
        catch (AffectedException)
        {
            return null;
        }
    }
}
