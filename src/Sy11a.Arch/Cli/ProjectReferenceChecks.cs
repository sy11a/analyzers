using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// ProjectReference checks (case 0004 R-020, R-021, plan Shape 6; case 0006 R-054):
//   - SYA1001: a direct `ProjectReference` P -> Q such that no use in P has a
//     symbol whose ContainingAssembly is Q's assembly.
//   - SYA1002: a `ProjectReference` P -> Q (P not test) such that no pair
//     (source namespace of P, target namespace of Q) is allowed by the rules,
//     decided on namespaces only.
//
// Both locate the finding at the `ProjectReference` item whose evaluated
// `Include` resolves to Q's project path. The location is the item's XML
// location, which may be an imported file (e.g. `Directory.Build.props`).
// When the resolved path matches but no item with that location is recorded
// (or evaluation fails on the source project), the finding falls back to
// line 1 of P's project file.
//
// When `judgeAt` is non-null (case 0006 R-054) a finding is added only when it returns true for the
// reference's XML location; null judges every reference. The location is still only computed when a
// finding is about to be added.
internal static class ProjectReferenceChecks
{
    public static void Run(
        RulePassContext context,
        HashSet<string>? allowedProjectPaths,
        List<Finding> findings,
        Func<string, int, bool>? judgeAt = null)
    {
        Dictionary<string, ProjectData> projectsByPath = [with(StringComparer.Ordinal)];
        foreach (ProjectData data in context.Projects)
        {
            projectsByPath[ProcessHelpers.NormalizeFullPath(data.Project.FilePath)] = data;
        }

        foreach (ProjectData source in context.Projects)
        {
            HashSet<string>? allowed = allowedProjectPaths;
            if (allowed?.Contains(ProcessHelpers.NormalizeFullPath(source.Project.FilePath)) is false)
            {
                continue;
            }

            foreach (string referencedPath in context.Graph.DirectReferences(source.Project.FilePath))
            {
                if (!projectsByPath.TryGetValue(referencedPath, out ProjectData? target))
                {
                    continue;
                }

                ReportSya1001(context, source, target, findings, judgeAt);
                if (!source.Project.IsTestProject)
                {
                    ReportSya1002(context, source, target, findings, judgeAt);
                }
            }
        }
    }

    private static void ReportSya1001(RulePassContext context, ProjectData source, ProjectData target, List<Finding> findings, Func<string, int, bool>? judgeAt)
    {
        if (source.UsedAssemblyNames.Contains(target.Project.AssemblyName))
        {
            return;
        }

        (string path, int line, int column) = LocateReference(context, source.Project.FilePath, target.Project.FilePath);
        if (judgeAt is not null && !judgeAt(path, line))
        {
            return;
        }

        findings.Add(new Finding(
            RuleId: "SYA1001",
            Level: "error",
            Message: $"{source.Project.Name} references {target.Project.Name} but uses no type from it; remove the ProjectReference",
            Path: path,
            StartLine: line,
            StartColumn: column,
            EndLine: line,
            EndColumn: column,
            Projects: [source.Project.Name, target.Project.Name],
            TargetFrameworks: []));
    }

    private static void ReportSya1002(RulePassContext context, ProjectData source, ProjectData target, List<Finding> findings, Func<string, int, bool>? judgeAt)
    {
        // The message text must not depend on the order the namespaces were
        // declared in source; sort both lists ordinally before deciding and
        // rendering. Own generated namespaces are valid targets (#633),
        // never sources: a generated-only namespace like
        // `ProxyController.Contracts.Fleet` can be a legitimate Q target even
        // when no source namespace matches it, so such a project reference
        // can be allowed. The source side stays exactly
        // `source.SourceNamespacesOrdered` — generated declarations never
        // contribute uses, so they never contribute source namespaces.
        string[] sourceNamespaces = [.. source.SourceNamespacesOrdered.Order(StringComparer.Ordinal)];
        string[] targetNamespaces = [.. target.SourceNamespacesOrdered
            .Concat(target.OwnGeneratedNamespacesOrdered)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
        ];
        HashSet<string> typeIdsOfTarget = new(target.DeclaredTypeIds, StringComparer.Ordinal);

        bool anyAllowed = false;
        foreach (string s in sourceNamespaces)
        {
            foreach (string q in targetNamespaces)
            {
                if (context.Engine.AllowsNamespace(s, q, typeIdsOfTarget))
                {
                    anyAllowed = true;
                    break;
                }
            }

            if (anyAllowed)
            {
                break;
            }
        }

        if (anyAllowed)
        {
            return;
        }

        (string path, int line, int column) = LocateReference(context, source.Project.FilePath, target.Project.FilePath);
        if (judgeAt is not null && !judgeAt(path, line))
        {
            return;
        }

        findings.Add(new Finding(
            RuleId: "SYA1002",
            Level: "error",
            Message: FormatSya1002Message(source.Project.Name, sourceNamespaces, target.Project.Name, targetNamespaces),
            Path: path,
            StartLine: line,
            StartColumn: column,
            EndLine: line,
            EndColumn: column,
            Projects: [source.Project.Name, target.Project.Name],
            TargetFrameworks: []));
    }

    private static string FormatSya1002Message(string sourceProject, string[] sourceNamespaces, string targetProject, string[] targetNamespaces)
    {
        return $"{sourceProject} references {targetProject}, but no rule in architecture.yaml allows "
            + JoinShort(sourceNamespaces) + " to use " + JoinShort(targetNamespaces);
    }

    private static string Display(string item) => item is "" ? "<global namespace>" : item;

    private static string JoinShort(string[] items)
    {
        const int head = 3;
        if (items.Length is 0)
        {
            return "<no namespaces>";
        }

        if (items.Length <= head)
        {
            return string.Join(", ", items.Select(static item => Display(item)));
        }

        string[] first = [.. items.Take(head)];
        return string.Join(", ", first.Select(static item => Display(item)))
            + " and " + (items.Length - head).ToString(System.Globalization.CultureInfo.InvariantCulture) + " more";
    }

    // Reads the `ProjectReference` items of the source project through MSBuild
    // evaluation; the first whose resolved path equals the target wins.
    // The location is `item.Xml.Location` (which may be an imported file such as
    // `Directory.Build.props`); when that location is empty, the finding falls
    // back to line 1 of P's project file, matching the spec.
    private static (string Path, int Line, int Column) LocateReference(RulePassContext context, string sourceProjectPath, string targetProjectPath)
    {
        string normalizedTarget = ProcessHelpers.NormalizeFullPath(targetProjectPath);
        string repoRelative = PathHelper.ToRepoRelative(sourceProjectPath, context.RepositoryRoot);

        IReadOnlyList<EvaluatedProjectReference> references;
        try
        {
            references = context.ReferenceReader.Read(sourceProjectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return (repoRelative, 1, 1);
        }

        foreach (EvaluatedProjectReference reference in references)
        {
            if (string.Equals(ProcessHelpers.NormalizeFullPath(reference.TargetPath), normalizedTarget, StringComparison.Ordinal))
            {
                string path = PathHelper.ToRepoRelative(reference.SourceFile, context.RepositoryRoot);
                int line = reference.Line > 0 ? reference.Line : 1;
                int column = reference.Column > 0 ? reference.Column : 1;
                return (path, line, column);
            }
        }

        return (repoRelative, 1, 1);
    }
}