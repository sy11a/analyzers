using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The gate's one text read over the public face of the bounded runner (R-003: every git call
// goes through BoundedGit): the answer decoded strictly, a non-zero exit failed closed, the
// caps and the deadline the caller's word - the listings are real output and the
// batch-check's answers are small, both bounded and finite.
internal static class GitRunText
{
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static async Task<string> RunAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        BoundedGit.GitRunOptions options,
        CancellationToken ct)
    {
        BoundedGit.GitRun run = await BoundedGit.RunAsync(repositoryRoot, arguments, options, ct).ConfigureAwait(false);
        if (run.ExitCode is not 0)
        {
            string reason = run.SanitisedError.Length is 0 ? "<empty>" : run.SanitisedError;
            throw new GitReadException(
                GitReadBreachKind.ExitCode,
                string.Create(CultureInfo.InvariantCulture, $"{GitCommandText.Of(arguments)} failed (exit {run.ExitCode}): {reason}"));
        }

        try
        {
            return _strictUtf8.GetString(run.OutputBytes());
        }
        catch (DecoderFallbackException ex)
        {
            throw new GitReadException(
                GitReadBreachKind.ReadFailure,
                $"{GitCommandText.Of(arguments)}: output is not valid UTF-8 (UTF-16 or another encoding is not read)",
                ex);
        }
    }
}
