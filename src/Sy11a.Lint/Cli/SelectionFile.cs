using System.Security;
using System.Text;
using System.Text.Json;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;

namespace Sy11a.Lint.Cli;

// Per #281: the file MSBuild builds for the affected selection depends on
// what the user pointed at. A .sln / .slnx target keeps today's selection
// .slnf (one .slnf whose parent solution is the target's path). A .slnf
// target's parent solution is the .slnf's own `solution.path` (read from
// the .slnf, relative to the .slnf's directory); a malformed .slnf is a
// SY-GRAPH report in affected mode. A *proj target has no parent solution
// to point at, so the selection becomes a .slnx built next to the .slnf in
// the same selection directory.
//
// Per #499: that directory is the run's own directory inside the
// repository - `<base>/artifacts/sy11a-lint/<run-id>` - not a temp folder
// under the OS temp root. Only the directory changes; what this file writes
// and how it is named stays exactly as before. Per #880 the bytes land
// through TreeReportFile, the shared link-safe write of every gate: a link
// on the way into the run directory is refused with the one wording, and
// the file arrives by a rename, never half-written.
internal static class SelectionFile
{
    private static readonly JsonSerializerOptions _slnfOptions = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // The selection file of the run, and the refusal of a write that
    // does not go through: the bytes land through the shared link-safe
    // write (#880), so the caller turns the refusal into its
    // SY-WORKSPACE report.
    //
    // Per #601: parentSolution is the parent ParentSolutionOf resolved once,
    // at the base check; the .slnf is not read a second time here, so a
    // changed .slnf cannot name a different parent than the base that was
    // checked, and nothing here throws AffectedException.
    public static (string SelectionPath, TreeWriteRefusal? Refusal) Write(string selectionDirectory, string graphTarget, string parentSolution, IReadOnlyList<SelectedProject> selected, string repositoryRoot)
    {
        string ext = Path.GetExtension(graphTarget);
        if (string.Equals(ext, ".slnf", StringComparison.OrdinalIgnoreCase))
        {
            return WriteSlnf(selectionDirectory, parentSolution, selected, repositoryRoot);
        }

        if (ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
        {
            return WriteSlnx(selectionDirectory, selected, repositoryRoot);
        }

        return WriteSlnf(selectionDirectory, graphTarget, selected, repositoryRoot);
    }

    // Per #499: the directory the run directory is created under, and the
    // directory a `--full` build of the same target starts from. A `.slnf`
    // target names its parent solution, so the base is that solution's
    // directory (MSBuild resolves the selection filter against it); a `.sln` /
    // `.slnx` / `*proj` target is its own directory, with no parent to walk
    // up to. The run directory sits at `<base>/artifacts/sy11a-lint/<run-id>`
    // inside the repository, and SelectionRunDirectory refuses a chain file
    // between it and the base, so the two gate-owned directories stay neutral.
    public static string ResolveBaseDirectory(string graphTarget) =>
        BaseDirectoryOf(ParentSolutionOf(graphTarget));

    // Per #601: the one read of a `.slnf` target's parent solution (its own
    // `solution.path`); every other target is its own parent. The caller
    // resolves it once and hands it to BaseDirectoryOf and to Write, so the
    // base that is checked and the parent the selection names cannot differ.
    // Throws AffectedException for a `.slnf` that cannot be read.
    public static string ParentSolutionOf(string graphTarget)
    {
        return string.Equals(Path.GetExtension(graphTarget), ".slnf", StringComparison.OrdinalIgnoreCase)
            ? ReadSlnfParentSolution(graphTarget)
            : graphTarget;
    }

    public static string BaseDirectoryOf(string parentSolution) =>
        Path.GetDirectoryName(Path.GetFullPath(parentSolution))!;

    // Per #738 (case 0007 findings.md, the SY-LAYOUT anchor): the
    // tests/-versus-production split of a solution filter (.slnf) is
    // measured from the directory of the filter's parent solution, whose
    // paths the filter's projects are relative to; the filter's own
    // directory is the fallback, used only when the parent cannot be read.
    // The parent is the .slnf's own `solution.path`, resolved against the
    // .slnf's directory, so the layout root is that solution's directory
    // and a filter in `filters/` no longer anchors the repository at
    // `filters/`. A .slnf that cannot be read for its parent leaves the
    // target as it was, so the layout root falls back to the filter's own
    // directory; every other target (a .sln / .slnx / *proj, or a directory)
    // is returned unchanged.
    internal static string LayoutTargetOf(string graphTarget)
    {
        string ext = Path.GetExtension(graphTarget);
        if (string.Equals(ext, ".slnf", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return ReadSlnfParentSolution(graphTarget);
            }
            catch (AffectedException)
            {
                return graphTarget;
            }
        }

        return graphTarget;
    }

    private static (string SelectionPath, TreeWriteRefusal? Refusal) WriteSlnf(
        string selectionDirectory,
        string solutionPath,
        IReadOnlyList<SelectedProject> selected,
        string repositoryRoot)
    {
        string solutionDirectory = Path.GetDirectoryName(solutionPath)!;
        List<string> relativeProjects = [];
        foreach (SelectedProject? p in selected.OrderBy(p => p.FullPath, StringComparer.Ordinal))
        {
            relativeProjects.Add(Path.GetRelativePath(solutionDirectory, p.FullPath).Replace('\\', '/'));
        }

        string slnfPath = Path.Combine(selectionDirectory, "selection.slnf");
        var payload = new
        {
            solution = new
            {
                path = solutionPath.Replace('\\', '/'),
                projects = relativeProjects,
            },
        };
        return (slnfPath, WriteText(slnfPath, JsonSerializer.Serialize(payload, _slnfOptions), repositoryRoot));
    }

    // Per #281: a .slnx holds one `<Project Path="..."/>` per selected
    // project. The path is relative to the .slnx's own directory, with `/`
    // separators, sorted by full path the same way WriteSlnf sorts
    // (Ordinal, by FullPath) so the produced file is deterministic. The
    // attribute value is run through `System.Security.SecurityElement.Escape`
    // so `&`, `<`, `>`, `"` and `'` in a project path round-trip safely as
    // XML entities rather than corrupting the document.
    private static (string SelectionPath, TreeWriteRefusal? Refusal) WriteSlnx(
        string selectionDirectory,
        IReadOnlyList<SelectedProject> selected,
        string repositoryRoot)
    {
        string slnxPath = Path.Combine(selectionDirectory, "selection.slnx");
        string slnxDirectory = Path.GetDirectoryName(slnxPath)!;
        StringBuilder sb = new();
        _ = sb.Append("<Solution>\n");
        foreach (SelectedProject? p in selected.OrderBy(p => p.FullPath, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(slnxDirectory, p.FullPath).Replace('\\', '/');
            _ = sb.Append("  <Project Path=\"").Append(SecurityElement.Escape(relative)).Append("\" />\n");
        }
        _ = sb.Append("</Solution>\n");
        return (slnxPath, WriteText(slnxPath, sb.ToString(), repositoryRoot));
    }

    // The bytes of a selection file through the shared link-safe write
    // (#880): the path is walked for links below the repository root,
    // and the file lands by a rename, the way every gate's report
    // lands.
    private static TreeWriteRefusal? WriteText(string path, string content, string repositoryRoot)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return TreeReportFile.Write(path, repositoryRoot, stream => stream.Write(bytes, 0, bytes.Length));
    }

    // Per #281: a .slnf target's parent solution is its own `solution.path`,
    // resolved against the .slnf's directory. The same path the .slnf would
    // hand to `dotnet build` if the user pointed `dotnet build` at it; the
    // selection.slnf we write uses the same parent so the build picks up the
    // same solution-level properties and packages.
    //
    // Per Opus review: a .slnf written by Visual Studio uses `\` in
    // `solution.path`; `\` is replaced with `/` before
    // Path.IsPathFullyQualified and Path.Combine, so the absolute check and
    // the join see the path the way every other tool does.
    //
    // Per Opus review: IOException / UnauthorizedAccessException from
    // File.ReadAllText and JsonException from JsonDocument.Parse previously
    // escaped SelectionFile.Write (only AffectedException is caught in
    // RunSelectedProjectsAsync) and crashed the run with no SY-GRAPH report.
    // The three are now caught here and re-thrown as AffectedException with
    // the first line of the underlying exception's message as the reason,
    // so the caller writes the SY-GRAPH report for the affected run.
    private static string ReadSlnfParentSolution(string slnfPath)
    {
        try
        {
            string text = File.ReadAllText(slnfPath);
            using JsonDocument doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("solution", out JsonElement solution)
                || !solution.TryGetProperty("path", out JsonElement pathElement)
                || pathElement.ValueKind is not JsonValueKind.String)
            {
                throw new AffectedException($"{slnfPath} does not name a parent solution; the .slnf is missing solution.path");
            }

            string? raw = pathElement.GetString();
            if (string.IsNullOrEmpty(raw))
            {
                throw new AffectedException($"{slnfPath} does not name a parent solution; the .slnf is missing solution.path");
            }

            string normalised = raw.Replace('\\', '/');
            string slnfDirectory = Path.GetDirectoryName(slnfPath)!;
            return Path.IsPathFullyQualified(normalised)
                ? normalised
                : Path.GetFullPath(Path.Combine(slnfDirectory, normalised));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AffectedException($"{slnfPath} is not a readable solution filter: {ReasonOf(ex)}", ex);
        }
    }

    private static string ReasonOf(Exception ex)
    {
        string message = ex.Message ?? string.Empty;
        int newline = message.IndexOfAny(['\r', '\n']);
        string first = newline < 0 ? message : message[..newline];
        return first.TrimEnd('.');
    }
}
