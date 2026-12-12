namespace Sy11a.Test.Cli;

// One "error" line of the base tree's build output (#1120): the file and line when MSBuild named them, the
// diagnostic code ("ERROR" when the line has none) and its message.
internal sealed record BaseBuildError(string? File, int? Line, string Code, string Message);
