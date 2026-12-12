namespace Sy11a.Test.Cli;

// The outcome of a base build. Succeeded needs exit 0 AND no error line: an exit code alone is not evidence.
internal sealed record BaseBuildResult(bool Succeeded, int ExitCode, IReadOnlyList<BaseBuildError> Errors)
{
    public static BaseBuildResult Of(int exitCode, string output)
    {
        IReadOnlyList<BaseBuildError> errors = BaseBuildErrorClassifier.Parse(output);
        return new BaseBuildResult(exitCode is 0 && errors.Count is 0, exitCode, errors);
    }
}
