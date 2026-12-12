namespace Sy11a.Arch.Cli;

// The recorded evaluation the load child writes (#1369 S2b, plan section
// 1.1 step 5): for each loaded project and for the transitive
// ProjectReference closure beyond the loaded set, the direct references and
// RecordedEvaluation's properties and items, asked through
// IProjectEvaluation (in the child: ProjectReferenceReader). An evaluation
// that fails is recorded as its error, so the parent raises the same
// ProjectEvaluationException when a check asks, and not before - as the
// in-process evaluation does. An unset property is not written; the parent
// answers it as empty, which is what MSBuild answers.
internal sealed class LoadResultEvaluationRecorder
{
    private readonly IProjectEvaluation _evaluation;
    private readonly LoadResultPathInterner _paths;
    private readonly Dictionary<string, LoadResultEvaluation> _recorded = [with(StringComparer.Ordinal)];

    public LoadResultEvaluationRecorder(IProjectEvaluation evaluation, LoadResultPathInterner paths)
    {
        _evaluation = evaluation;
        _paths = paths;
    }

    public LoadResultEvaluation Record(string projectPath)
    {
        string key = ProcessHelpers.NormalizeFullPath(projectPath);
        if (_recorded.TryGetValue(key, out LoadResultEvaluation? recorded))
        {
            return recorded;
        }

        recorded = Evaluate(projectPath);
        _recorded[key] = recorded;
        return recorded;
    }

    // The closure beyond the loaded projects: every reference target not
    // loaded, and the targets it reaches in turn, each once.
    public List<LoadResultOutsideProject> Outside(IReadOnlyCollection<string> loadedProjectFiles)
    {
        HashSet<string> seen = new(loadedProjectFiles.Select(path => ProcessHelpers.NormalizeFullPath(path)), StringComparer.Ordinal);
        Queue<string> pending = new(loadedProjectFiles);
        List<LoadResultOutsideProject> outside = [];
        while (pending.TryDequeue(out string? current))
        {
            foreach (LoadResultEvaluatedReference reference in Record(current).References)
            {
                string target = _paths.Paths[reference.Target];
                if (seen.Add(ProcessHelpers.NormalizeFullPath(target)))
                {
                    outside.Add(new LoadResultOutsideProject(reference.Target, Record(target)));
                    pending.Enqueue(target);
                }
            }
        }

        return outside;
    }

    private LoadResultEvaluation Evaluate(string projectPath)
    {
        try
        {
            List<LoadResultEvaluatedReference> references = [];
            foreach (EvaluatedProjectReference reference in _evaluation.Read(projectPath))
            {
                references.Add(new LoadResultEvaluatedReference(_paths.Add(reference.TargetPath), _paths.Add(reference.SourceFile), reference.Line, reference.Column));
            }

            Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
            foreach (string name in RecordedEvaluation.PropertyNames)
            {
                string value = _evaluation.GetProperty(projectPath, name);
                if (value.Length is not 0)
                {
                    properties[name] = value;
                }
            }

            Dictionary<string, IReadOnlyList<int>> items = [with(StringComparer.Ordinal)];
            foreach (string name in RecordedEvaluation.ItemNames)
            {
                items[name] = [.. _evaluation.ReadItems(projectPath, name).Select(path => _paths.Add(path))];
            }

            return new LoadResultEvaluation(Error: null, references, properties, items);
        }
        catch (ProjectEvaluationException ex)
        {
            return new LoadResultEvaluation(ex.Detail, [], new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal));
        }
    }
}
