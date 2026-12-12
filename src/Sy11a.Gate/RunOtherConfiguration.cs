namespace Sy11a.Gate;

// One row of the "other configurations (listed, not gated)" report section
// (operator ruling 2026-10-16: other-configuration builds are listed, not
// gated). One row per (path, configuration): the same project under two
// configurations lists two rows. Name is the file name without extension, Path
// is the path repository-relative with forward slashes.
public sealed record RunOtherConfiguration(string Name, string Path, string Configuration)
{
    // Deduplicates by (path, configuration), sorts ordinally by path then
    // configuration, and makes paths repo-relative. An empty
    // OtherConfigurations list on every record yields an empty list, which the
    // markdown writer treats as "do not render".
    public static IReadOnlyList<RunOtherConfiguration> From(
        IEnumerable<BuildEvidence> records,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        HashSet<(string ProjectPath, string Configuration)> seen = [];
        List<RunOtherConfiguration> rows = [];
        foreach (BuildEvidence record in records)
        {
            foreach (BuildEvidenceOtherConfiguration other in record.OtherConfigurations)
            {
                (string ProjectPath, string Configuration) key = (other.ProjectPath, other.Configuration);
                if (!seen.Add(key))
                {
                    continue;
                }

                string relative = PathHelper.ToRepoRelative(other.ProjectPath, repositoryRoot);
                string name = System.IO.Path.GetFileNameWithoutExtension(relative);
                rows.Add(new RunOtherConfiguration(name, relative, other.Configuration));
            }
        }

        rows.Sort(static (a, b) =>
        {
            int c = string.CompareOrdinal(a.Path, b.Path);
            return c is not 0 ? c : string.CompareOrdinal(a.Configuration, b.Configuration);
        });
        return rows;
    }
}