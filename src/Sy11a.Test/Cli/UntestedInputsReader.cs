using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Reads the *.untested.txt files from the graph run dir (one per C# project
// evaluation; a multi-targeted project appears once per target framework).
// Each file is a list of paths and one count: line 1 is the project's full
// path; line 2 is `ownCompile=<n>`, the number of Compile items flowing
// from the project's own tree (not under `obj/`, not AutoGen); further
// lines are the `%(FullPath)` of every ProjectReference that counts for
// R-061 (all except `OutputItemType=Analyzer`). The reader takes the
// union across evaluations so a multi-targeted project gets one map
// entry with the max own-compile count and the union of references.
// The paths are MSBuild `%(FullPath)` values, already folded by MSBuild,
// and PathHelper.NormalizeAbsolute folds `\\` only on Windows since
// #841, so the strings compare ordinally against the graph's project
// paths. A file with fewer than
// two lines, or with a line 2 that does not start with `ownCompile=`
// followed by a non-negative integer, is skipped (the same way
// the sidecar reader skips unreadable files).
internal static class UntestedInputsReader
{
    public static IReadOnlyDictionary<string, UntestedInputs> Read(string runDir)
    {
        Dictionary<string, UntestedInputs> byProject = [with(StringComparer.Ordinal)];

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(runDir, "*.untested.txt");
        }
        catch (DirectoryNotFoundException)
        {
            return byProject;
        }

        foreach (string file in files)
        {
            MergeUntestedInputsFile(byProject, file);
        }

        return byProject;
    }

    private static void MergeUntestedInputsFile(
        Dictionary<string, UntestedInputs> byProject,
        string file)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (lines.Length < 2)
        {
            return;
        }

        string project = NormalizePath(lines[0]);
        if (project.Length is 0)
        {
            return;
        }

        if (!TryParseOwnCompile(lines[1], out int ownCompile))
        {
            return;
        }

        HashSet<string> references = ReadReferences(lines);
        AddOrMerge(byProject, project, ownCompile, references);
    }

    private static void AddOrMerge(
        Dictionary<string, UntestedInputs> byProject,
        string project,
        int ownCompile,
        HashSet<string> references)
    {
        if (byProject.TryGetValue(project, out UntestedInputs? existing))
        {
            HashSet<string> merged = new(existing.CountedReferences, StringComparer.Ordinal);
            foreach (string reference in references)
            {
                _ = merged.Add(reference);
            }

            byProject[project] = new UntestedInputs(
                Math.Max(existing.OwnCompileCount, ownCompile),
                merged);
        }
        else
        {
            byProject[project] = new UntestedInputs(ownCompile, references);
        }
    }

    private static HashSet<string> ReadReferences(string[] lines)
    {
        HashSet<string> references = [with(StringComparer.Ordinal)];
        SidecarReader.AddPayload(references, lines, firstLine: 2);
        return references;
    }

    // `ownCompile=<n>` on line 2. Anything else on line 2 (typos, missing
    // prefix, a negative number, an empty value) is treated the same as an
    // unreadable file: the record is skipped, the run continues.
    private static bool TryParseOwnCompile(string line, out int ownCompile)
    {
        const string prefix = "ownCompile=";
        if (line.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(line[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out ownCompile)
            && ownCompile >= 0)
        {
            return true;
        }

        ownCompile = 0;
        return false;
    }

    // The values are MSBuild %(FullPath), already folded by MSBuild;
    // PathHelper.NormalizeAbsolute folds `\\` only on Windows since
    // #841, so the keys compare ordinally against the graph's project paths.
    private static string NormalizePath(string path) => PathHelper.NormalizeAbsolute(path.Trim());
}