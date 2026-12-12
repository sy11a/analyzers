using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Reads the per-evaluation sidecar files of the graph run dir
// ("<guid>.<suffix>.txt"; one per project evaluation, so a multi-targeted
// project appears once per target framework) into a project -> set map: line 1
// of a file is the project's full path, the further lines are the payload.
//
// One reader for the three sidecars the run dir holds (`.asmref.txt`,
// `.anaedge.txt`, `.reads.txt`): they share the shape, and three copies of
// the same loop drift apart (the reads reader was the analyzer-edge reader's
// shape with the opposite strictness).
//
// The strictness is the one difference between them, and it follows the
// direction each sidecar is used in:
// - Strict (the analyzer edges): the evaluations of one project are
//   INTERSECTED (an edge is an analyzer edge only if every evaluation says
//   so) and a file that cannot be read, or whose first line is blank, makes
//   the whole read unclear (null): the caller keeps today's selection.
// - Lenient (the assembly references, the declared reads): the evaluations of
//   one project are UNITED (the declaration is the same for every target
//   framework, and a union can only widen) and a file that cannot be read is
//   skipped (the project then proves no reference and no read).
//
// A missing run dir gives an empty map in both readings: every project then
// lacks its evidence, and the caller keeps today's selection.
internal static class SidecarReader
{
    // The two readings of the same sidecar shape.
    internal enum Strictness
    {
        Strict,
        Lenient,
    }

    // The lenient reading: the payload of every sidecar file of the run dir,
    // by project. A run dir that cannot be listed reads as an empty one, and
    // a file that cannot be read is skipped, so the read always has a map.
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> ReadLenient(
        string runDir,
        string filePattern)
    {
        ArgumentNullException.ThrowIfNull(runDir);
        ArgumentNullException.ThrowIfNull(filePattern);

        Dictionary<string, HashSet<string>> byProject = [with(StringComparer.Ordinal)];
        foreach (string file in ListFiles(runDir, filePattern) ?? [])
        {
            if (ReadEvaluation(file) is { } evaluation)
            {
                Merge(byProject, evaluation, Strictness.Lenient);
            }
        }

        return ToReadOnly(byProject);
    }

    // The strict reading: the payload of every sidecar file of the run dir,
    // by project, or null when the evidence is unclear (the run dir cannot
    // be listed, or one of its files cannot be read).
    public static IReadOnlyDictionary<string, IReadOnlySet<string>>? ReadStrict(
        string runDir,
        string filePattern)
    {
        ArgumentNullException.ThrowIfNull(runDir);
        ArgumentNullException.ThrowIfNull(filePattern);

        string[]? files = ListFiles(runDir, filePattern);
        if (files is null)
        {
            return null;
        }

        Dictionary<string, HashSet<string>> byProject = [with(StringComparer.Ordinal)];
        foreach (string file in files)
        {
            if (ReadEvaluation(file) is not { } evaluation)
            {
                return null;
            }

            Merge(byProject, evaluation, Strictness.Strict);
        }

        return ToReadOnly(byProject);
    }

    // The sidecar files of the run dir: none when the run dir is missing,
    // null when it cannot be listed.
    private static string[]? ListFiles(string runDir, string filePattern)
    {
        try
        {
            return [.. Directory.EnumerateFiles(runDir, filePattern)];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // One evaluation of a project: the project on line 1 and the payload of
    // the further lines. Null when the file cannot be read or has no project
    // on line 1: the strict reading then calls the evidence unclear, the
    // lenient one skips the file.
    private static Evaluation? ReadEvaluation(string file)
    {
        string[]? lines = ReadLines(file);
        if (lines is null || lines.Length is 0)
        {
            return null;
        }

        string project = NormalizePath(lines[0]);
        if (project.Length is 0)
        {
            return null;
        }

        HashSet<string> payload = [with(StringComparer.Ordinal)];
        AddPayload(payload, lines, firstLine: 1);
        return new Evaluation(project, payload);
    }

    // The evaluation joins the ones of the same project read before it: the
    // strict reading intersects them, the lenient one unites them.
    private static void Merge(
        Dictionary<string, HashSet<string>> byProject,
        Evaluation evaluation,
        Strictness strictness)
    {
        if (!byProject.TryGetValue(evaluation.Project, out HashSet<string>? existing))
        {
            byProject[evaluation.Project] = evaluation.Payload;
            return;
        }

        if (strictness is Strictness.Strict)
        {
            existing.IntersectWith(evaluation.Payload);
        }
        else
        {
            existing.UnionWith(evaluation.Payload);
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> ToReadOnly(
        Dictionary<string, HashSet<string>> byProject)
    {
        // The runtime type of each value is `HashSet<string>`; the public
        // contract is the read-only interface (the `AsmRefReader` shape).
        return byProject.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlySet<string>)entry.Value,
            StringComparer.Ordinal);
    }

    // The payload lines of one file, from the first line that holds one. The
    // sidecar readers and the untested reader share this loop; the only
    // difference is the line where the payload starts (1 in the sidecars, 2 in
    // the untested reader, which has an `ownCompile=<n>` record on line 2).
    // Shared so the normalisation and skip-empty logic stay in lock-step.
    public static void AddPayload(HashSet<string> set, string[] lines, int firstLine)
    {
        for (int i = firstLine; i < lines.Length; i++)
        {
            string payload = NormalizePath(lines[i]);
            if (payload.Length is not 0)
            {
                _ = set.Add(payload);
            }
        }
    }

    private static string[]? ReadLines(string file)
    {
        try
        {
            return File.ReadAllLines(file);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The values are MSBuild %(FullPath), already folded by MSBuild;
    // PathHelper.NormalizeAbsolute folds `\\` only on Windows since
    // #841, so the keys compare ordinally against the graph's projects.
    private static string NormalizePath(string path) => PathHelper.NormalizeAbsolute(path.Trim());

    // One sidecar file read: the project it names and its payload.
    private sealed record Evaluation(string Project, HashSet<string> Payload);
}
