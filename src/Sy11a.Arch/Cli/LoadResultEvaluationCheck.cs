namespace Sy11a.Arch.Cli;

// One recorded evaluation of the load result, checked and turned into the
// entry RecordedProjectEvaluation answers from (#1369 S2b). Only
// RecordedEvaluation's names may appear; a reference target is held to the
// repository root, its declaring file to the tool-input roots (an import may
// live in the packages folder); neither has to exist (a dangling
// ProjectReference is the checks' finding, not the load's). Item paths are
// checked for their spelling only: SYA1004 compares them as text and drops
// the ones outside the repository. A failed evaluation carries nothing else.
internal static class LoadResultEvaluationCheck
{
    public static RecordedProjectEntry Entry(LoadResultEvaluation? evaluation, LoadResultPathTable paths, string project)
    {
        LoadResultEvaluation recorded = evaluation ?? throw LoadResultRefusedException.Sandbox($"project {project} has no recorded evaluation");
        IReadOnlyList<LoadResultEvaluatedReference> references = LoadResultText.List(recorded.References, $"the evaluated references of {project}", LoadResultBounds.MaxProjectReferencesPerProject);
        IReadOnlyDictionary<string, string> properties = recorded.Properties ?? throw LoadResultRefusedException.Sandbox($"the evaluation of {project} has no properties");
        IReadOnlyDictionary<string, IReadOnlyList<int>> items = recorded.Items ?? throw LoadResultRefusedException.Sandbox($"the evaluation of {project} has no items");
        if (recorded.Error is not null)
        {
            return references.Count is 0 && properties.Count is 0 && items.Count is 0
                ? new RecordedProjectEntry(LoadResultText.Shown(recorded.Error, $"the evaluation error of {project}"), [], new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal))
                : throw LoadResultRefusedException.Sandbox($"the failed evaluation of {project} still records references, properties or items");
        }

        return new RecordedProjectEntry(Error: null, References(references, paths, project), Properties(properties, project), Items(items, paths, project));
    }

    private static List<EvaluatedProjectReference> References(IReadOnlyList<LoadResultEvaluatedReference> references, LoadResultPathTable paths, string project)
    {
        List<EvaluatedProjectReference> checkedReferences = [];
        foreach (LoadResultEvaluatedReference reference in references)
        {
            if (reference is null || reference.Line is < 0 or > LoadResultBounds.MaxLineOrColumn || reference.Column is < 0 or > LoadResultBounds.MaxLineOrColumn)
            {
                throw LoadResultRefusedException.Sandbox($"an evaluated reference of {project} is missing or has a line or column outside 0 to {LoadResultText.Count(LoadResultBounds.MaxLineOrColumn)}");
            }

            checkedReferences.Add(new EvaluatedProjectReference(
                paths.Placed(reference.Target, $"the ProjectReference target of {project}", LoadResultPathScope.Repository, file: false),
                paths.Placed(reference.SourceFile, $"the file declaring a ProjectReference of {project}", LoadResultPathScope.ToolInputs, file: false),
                reference.Line,
                reference.Column));
        }

        return checkedReferences;
    }

    private static Dictionary<string, string> Properties(IReadOnlyDictionary<string, string> properties, string project)
    {
        Dictionary<string, string> checkedProperties = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, string> property in properties)
        {
            if (!RecordedEvaluation.PropertyNames.Contains(property.Key))
            {
                throw LoadResultRefusedException.Sandbox($"the evaluation of {project} records the property {LoadResultText.Shown(property.Key, "a property name")}, which is not in the recorded name table");
            }

            checkedProperties[property.Key] = LoadResultText.PropertyValue(property.Value, $"the property {property.Key} of {project}");
        }

        return checkedProperties;
    }

    private static Dictionary<string, IReadOnlyList<string>> Items(IReadOnlyDictionary<string, IReadOnlyList<int>> items, LoadResultPathTable paths, string project)
    {
        Dictionary<string, IReadOnlyList<string>> checkedItems = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, IReadOnlyList<int>> item in items)
        {
            if (!RecordedEvaluation.ItemNames.Contains(item.Key))
            {
                throw LoadResultRefusedException.Sandbox($"the evaluation of {project} records the item {LoadResultText.Shown(item.Key, "an item name")}, which is not in the recorded name table");
            }

            IReadOnlyList<int> indices = LoadResultText.List(item.Value, $"the {item.Key} items of {project}", LoadResultBounds.MaxItemsPerName);
            checkedItems[item.Key] = [.. indices.Select(index => paths.Spelled(index, $"an {item.Key} item of {project}"))];
        }

        return checkedItems;
    }
}
