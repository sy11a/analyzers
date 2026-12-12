namespace Sy11a.Arch.Pack;

// The touched set (case 0005 P1, Shape item 6). Files and namespaces
// are stored flat so the section builders can iterate them once.
//
// `TouchedProjectNames`, `TouchedSymbolIds` and `AllDeclaredTypeFullNames`
// are pre-computed once from the file list with an ordinal comparer, so
// each section builder does not rebuild the whitelist it needs (case
// 0005 P2: "do not recompute them in each builder"). They are exposed as
// `IReadOnlySet<string>` precisely so builders can call `.Contains`
// without copying into a new `HashSet`.
//
// `TouchedProjectNames` uses `project.AssemblyName`, the project
// identity `MetricDebtBuilder` and the metric_debt entries in
// `architecture.yaml` share, so a debt entry keyed by assembly name
// matches the touched set's project set.
internal sealed class TouchedSet
{
    private readonly List<TouchedFile> _files;
    private readonly List<TouchedNamespace> _namespaces;

    public TouchedSet(List<TouchedFile> files, List<TouchedNamespace> namespaces)
    {
        _files = files;
        _namespaces = namespaces;

        HashSet<string> all = [with(StringComparer.Ordinal)];
        HashSet<string> projectNames = [with(StringComparer.Ordinal)];
        HashSet<string> symbolIds = [with(StringComparer.Ordinal)];
        HashSet<string> declaredTypeFullNames = [with(StringComparer.Ordinal)];

        foreach (TouchedFile file in files)
        {
            foreach (string ns in file.Namespaces)
            {
                _ = all.Add(ns);
            }

            foreach (string projectName in file.ProjectNames)
            {
                _ = projectNames.Add(projectName);
            }

            foreach (string id in file.SymbolIds)
            {
                _ = symbolIds.Add(id);
            }

            foreach (string typeName in file.DeclaredTypeFullNames)
            {
                _ = declaredTypeFullNames.Add(typeName);
            }
        }

        foreach (TouchedNamespace ns in namespaces)
        {
            _ = all.Add(ns.Namespace);
        }

        List<string> sortedAll = [.. all];
        sortedAll.Sort(StringComparer.Ordinal);
        AllNamespaces = sortedAll;

        TouchedProjectNames = projectNames;
        TouchedSymbolIds = symbolIds;
        AllDeclaredTypeFullNames = declaredTypeFullNames;
    }

    public IReadOnlyList<TouchedFile> Files => _files;

    public IReadOnlyList<TouchedNamespace> Namespaces => _namespaces;

    public IReadOnlyList<string> AllNamespaces { get; }

    public IReadOnlySet<string> TouchedProjectNames { get; }

    public IReadOnlySet<string> TouchedSymbolIds { get; }

    public IReadOnlySet<string> AllDeclaredTypeFullNames { get; }

    public bool IsEmpty => _files.Count is 0 && _namespaces.Count is 0;
}
