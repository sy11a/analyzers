namespace Sy11a.Arch.Cli;

// One project's worth of precomputed data the rule passes read: the loaded
// project, the set of assemblies actually used by a symbol anywhere in P
// (including generated trees and test projects for SYA1001), the declared
// source namespaces, the project's own generated namespaces (filtered by
// #633, used only as SYA1002 targets and in SYA1101's union), and the
// documentation ids of Q's declared types for SYA1002. Built once per
// project in RulePasses.
internal sealed class ProjectData
{
    public ProjectData(LoadedProject project)
    {
        Project = project;
        UsedAssemblyNames = [with(StringComparer.Ordinal)];
        _sourceNamespaces = [with(StringComparer.Ordinal)];
        SourceNamespacesOrdered = [];
        _ownGeneratedNamespaces = [with(StringComparer.Ordinal)];
        OwnGeneratedNamespacesOrdered = [];
        DeclaredTypeIds = [with(StringComparer.Ordinal)];
        GeneratedCandidates = [];
    }

    public LoadedProject Project { get; }

    // Names of every `IAssemblySymbol.Name` that any used symbol's
    // `ContainingAssembly` had, across every tree (test projects and generated
    // trees included). Used by SYA1001.
    public HashSet<string> UsedAssemblyNames { get; }

    // Every source namespace declared in this project's trees, the global
    // namespace included as the empty string, deduplicated and in insertion
    // order. Used by SYA1002 to feed `AllowsNamespace(s, q, typeIdsOfQ)` for
    // every (s, q) pair.
    public List<string> SourceNamespacesOrdered { get; }

    // Own generated namespaces (generated trees, filtered by the rule in
    // #633): a namespace G declared in a non-test, generated tree of this
    // project counts only when G is not "" and G == the project's
    // AssemblyName, G starts with the project's AssemblyName + ".", G
    // equals one of this project's non-generated declared namespaces, or G
    // starts with one of those + ".". Such a G counts only as SYA1002
    // targets and in SYA1101's union; never as a source side for SYA1002,
    // never in the use walk, cycle edges, or metrics.
    public List<string> OwnGeneratedNamespacesOrdered { get; }

    // The documentation ids (`T:...`) of every type declared in this project's
    // non-test, non-generated trees, plus the types of its own generated
    // namespaces (#633). Used by SYA1002 to feed
    // `AllowsNamespace(_, _, typeIdsOfQ)`.
    public SortedSet<string> DeclaredTypeIds { get; }

    // Pending candidates collected from this project's non-test, generated
    // trees during the gather pass: every namespace declaration symbol or
    // declared type's containing namespace, paired with the declaring
    // type's documentation comment id when the symbol is a type (null for
    // raw namespace declarations). `FinalizeOwnGenerated` filters these
    // by the #633 rule and promotes the survivors into
    // `OwnGeneratedNamespacesOrdered` (and into `DeclaredTypeIds`).
    public List<(string Namespace, string? TypeId)> GeneratedCandidates { get; }

    public void AddSourceNamespace(string displayName)
    {
        if (!_sourceNamespaces.Add(displayName))
        {
            return;
        }

        SourceNamespacesOrdered.Add(displayName);
    }

    public void AddOwnGeneratedNamespace(string displayName)
    {
        if (!_ownGeneratedNamespaces.Add(displayName))
        {
            return;
        }

        OwnGeneratedNamespacesOrdered.Add(displayName);
    }

    private readonly HashSet<string> _sourceNamespaces;
    private readonly HashSet<string> _ownGeneratedNamespaces;
}
