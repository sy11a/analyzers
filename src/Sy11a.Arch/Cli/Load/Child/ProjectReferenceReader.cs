using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;

namespace Sy11a.Arch.Cli.Load.Child;

// Direct `ProjectReference`s of every project in the solution, from MSBuild
// evaluation (not from a full build: the SDK's transitive references are added
// by targets, so they are not in the evaluated items, which is what SYA1001
// and SYA1002 want — a direct P -> Q edge, R-020 / R-021).
//
// The reader is the only place that walks project files. A reference declared
// in `Directory.Build.props`, `.targets`, or another import is reachable:
// MSBuild evaluation folds the imports in. `Condition`s are honoured (an item
// that does not evaluate true is not in `GetItems`), and `$(...)` properties
// in `Include` are evaluated against the imported environment.
//
// Evaluation is the expensive part, so the reader is a per-run instance that
// owns one `ProjectCollection` and caches each evaluated `Project` by its
// normalized full path. `Read` extracts the `ProjectReference` items from a
// cached project; `GetProperty` reads an evaluated property off the same
// `Project`, so SY-POLICYVERSION's per-project property lookup and SYA1001 /
// SYA1002's reference walk share one evaluation per project. The reader is
// created only after `ChildMSBuild` has registered `MSBuildLocator` (no
// method on this class may run before that) and is disposed at the end of
// the child's load.
//
// #1369 S2b: the reader runs in the sandboxed load child only
// (ChildWorkspaceLoad), which records its answers into the load result
// (LoadResultEvaluationRecorder); the parent answers the checks from that
// record (RecordedProjectEvaluation) and evaluates no project file itself.
// The child's environment is already the gate's allowlist (BuildProcess:
// GateEnvironment, plus DOTNET_HOST_PATH and NUGET_PACKAGES of the load), so
// the evaluation, which reads the environment as properties, never sees a
// planted MSBUILDENABLEALLPROPERTYFUNCTIONS or DOTNET_* word.
//
// An evaluation failure is rethrown as `ProjectEvaluationException`, which the
// recorder writes as the project's evaluation error; the parent raises it
// again when a check asks, and the call sites translate it to an `SY-LOAD`
// tool problem and exit 2 - silently missing a reference would let SYA1001 /
// SYA1002 produce phantom findings.
internal sealed class ProjectReferenceReader : IProjectEvaluation, IDisposable
{
    private readonly Dictionary<string, Project> _projects = [with(StringComparer.Ordinal)];
    private ProjectCollection? _collection;

    public IReadOnlyList<EvaluatedProjectReference> Read(string projectPath)
    {
        Project project = LoadOrGetProject(projectPath);

        List<EvaluatedProjectReference> references = [];
        foreach (ProjectItem item in project.GetItems("ProjectReference"))
        {
            string? outputAssembly = item.GetMetadataValue("ReferenceOutputAssembly");
            if (string.Equals(outputAssembly, "false", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string resolved = ResolveInclude(item.EvaluatedInclude, projectPath);
            ElementLocation location = item.Xml.Location;
            string locationFile = string.IsNullOrEmpty(location.File) ? projectPath : location.File;
            references.Add(new EvaluatedProjectReference(
                TargetPath: resolved,
                SourceFile: locationFile,
                Line: location.Line,
                Column: location.Column));
        }

        return references;
    }

    // Returns the evaluated value of an MSBuild property for the given project
    // (the property Directory.Build.props / targets set, after every import has
    // been folded in). SY-POLICYVERSION reads `Sy11aAnalyzersVersion` here for
    // every loaded project. Shares `_projects` with `Read`, so a project already
    // evaluated by SYA1001 / SYA1002's reference walk returns its value without
    // a second `LoadProject`. Empty string when the property is unset.
    public string GetProperty(string projectPath, string name)
    {
        Project project = LoadOrGetProject(projectPath);
        return project.GetPropertyValue(name);
    }

    // The full paths of the evaluated items of the given name, one per item.
    // SYA1004 reads the `Sy11aTestRepositoryReads` items of a test project
    // this way: the item list is what the project declares it reads as text
    // (#1233), and MSBuild has already expanded a glob into one item per
    // file, so every item names one file. The item's `FullPath` metadata is
    // the absolute path.
    public IReadOnlyList<string> ReadItems(string projectPath, string itemName)
    {
        Project project = LoadOrGetProject(projectPath);

        List<string> paths = [];
        foreach (ProjectItem item in project.GetItems(itemName))
        {
            paths.Add(item.GetMetadataValue("FullPath"));
        }

        return paths;
    }

    private Project LoadOrGetProject(string projectPath)
    {
        string normalized = ProcessHelpers.NormalizeFullPath(projectPath);
        if (_projects.TryGetValue(normalized, out Project? cached))
        {
            return cached;
        }

        Project project = Evaluate(projectPath);
        _projects[normalized] = project;
        return project;
    }

    private Project Evaluate(string projectPath)
    {
        try
        {
            _collection ??= new ProjectCollection();
            return _collection.LoadProject(projectPath);
        }
        catch (InvalidProjectFileException ex)
        {
            throw new ProjectEvaluationException(projectPath, ex.Message);
        }
    }

    public void Dispose() => _collection?.Dispose();

    private static string ResolveInclude(string includeAttr, string sourceProjectPath)
    {
        if (Path.IsPathFullyQualified(includeAttr))
        {
            return Path.GetFullPath(includeAttr);
        }

        string sourceDirectory = Path.GetDirectoryName(sourceProjectPath) ?? string.Empty;
        return Path.GetFullPath(Path.Combine(sourceDirectory, includeAttr));
    }
}
