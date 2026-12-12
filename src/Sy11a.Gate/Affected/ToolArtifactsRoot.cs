namespace Sy11a.Gate.Affected;

// #1372: the artifacts root of a gate tool, `artifacts/<tool>/` under the
// repository root - the folder its default report (`check.sarif`,
// SarifReportFile.ResolveOutputPath) and its run output (sy11a-test's
// `run/` coverage and test results, its vacuity trees, the lint's
// selection run directories) land in. An `--affected` run leaves the
// untracked run output under it out of its change set, so the output of an
// earlier run never counts as a changed file: it would show in
// `sy11a.changedFiles` and defeat the empty change set short-circuit
// (#1368 C3). Fail closed, the exclusion is narrow: only the tool's own
// root, only untracked files, and only files that are no build input by
// AffectedSelector's own reading (IsBuildInputFile: a full-build reason
// such as Directory.Build.props, .editorconfig, a solution, NuGet.config or
// global.json, or a source or project file) - those still count, and so
// does every tracked file there, which is the repository's own.
public static class ToolArtifactsRoot
{
    // The folder under the repository root every gate tool's artifacts
    // root sits in.
    public const string FolderName = "artifacts";

    // The repository-relative prefix of the tool's artifacts root, in the
    // `/`-separated form GitChanges reports paths in.
    public static string RelativePrefixOf(string toolName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        if (toolName.Contains('/', StringComparison.Ordinal) || toolName.Contains('\\', StringComparison.Ordinal) || toolName is "." or "..")
        {
            throw new ArgumentException($"a tool name is one path segment: {toolName}", nameof(toolName));
        }

        return FolderName + "/" + toolName + "/";
    }
}
