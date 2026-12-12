using System.Collections;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger;

// The evaluation snapshots of the build logger (plan 0001 M7, T71): reading the
// evaluated properties and the PackageReference items out of a live in-process
// evaluation. Moved out of Sy11aBuildLogger for its class-coupling budget (#288).
// No state of its own; a snapshot that never settles reports through the
// callback so the record fails closed.
internal static class EvaluationSnapshots
{
    // The bound on retry attempts for a live in-process evaluation collection.
    // Five is enough for a node that keeps building on the same thread - the
    // collection sees one extra mutation per attempt on the median path; a
    // build that never settles fails closed.
    internal const int SnapshotAttempts = 5;

    internal static Dictionary<string, string>? SnapshotPropertiesWithRetry(
        IEnumerable? properties, string projectName, Action<Exception?, string, string> recordSnapshotFailure)
    {
        return WithRetry(
            () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            destination => CopyPropertiesInto(properties, destination),
            projectName,
            "properties",
            recordSnapshotFailure);
    }

    private static void CopyPropertiesInto(IEnumerable? properties, Dictionary<string, string> destination)
    {
        if (properties is null)
        {
            return;
        }

        foreach (object entry in properties)
        {
            string? name;
            string? value;
            if (entry is DictionaryEntry dictionaryEntry)
            {
                // The shape forwarded from other nodes.
                name = dictionaryEntry.Key as string;
                value = dictionaryEntry.Value as string;
            }
            else
            {
                // The in-process shape: property instances from the Microsoft.Build
                // assembly, which the logger cannot reference - read Name and
                // EvaluatedValue by reflection.
                Type type = entry.GetType();
                name = type.GetProperty("Name")?.GetValue(entry) as string;
                value = type.GetProperty("EvaluatedValue")?.GetValue(entry) as string;
            }

            if (name is null || value is null || !BuildEvidence.EvaluatedPropertyNames.Contains(name))
            {
                continue;
            }

            _ = destination.TryAdd(name, value);
        }
    }

    // Reads the PackageReference items from ProjectEvaluationFinishedEventArgs.Items
    // (fix 3). Two shapes arrive (verified on SDK 10.0.106, -m:2, -v:m):
    //   - cross-node (forwarded through BuildEventArgs serialization): a flat
    //     sequence of DictionaryEntry whose Key is the item type string and Value
    //     is a single ITaskItem;
    //   - in-process: a sequence of KeyValuePair<string, LinkedList<ProjectItemInstance>>
    //     with Key the item type and Value an IEnumerable whose elements
    //     implement ITaskItem. The logger cannot reference Microsoft.Build, so
    //     Key and Value are read by reflection on the runtime type.
    // Items that are not PackageReference are skipped; non-ITaskItem entries in
    // the cross-node shape are skipped (defensive - the build should not forward
    // anything else). Each kept item keeps only the VersionOverride metadata,
    // empty when absent (plan 0001 M7, T71). SnapshotPackageReferencesWithRetry
    // is the entry point; this copies one attempt into the destination.
    internal static List<BuildEvidenceItem>? SnapshotPackageReferencesWithRetry(
        IEnumerable? items, string projectName, Action<Exception?, string, string> recordSnapshotFailure)
    {
        return WithRetry(
            () => new List<BuildEvidenceItem>(),
            destination => CopyPackageReferencesInto(items, destination),
            projectName,
            "PackageReferences",
            recordSnapshotFailure);
    }

    // One snapshot under the retry bound: each attempt copies into its
    // own fresh result, and an evaluation that mutates mid-copy discards
    // that attempt's partial result and tries again — the retry may
    // never return a partial list as if it were complete. A run past the
    // bound reports through the callback and answers null.
    private static T? WithRetry<T>(
        Func<T> newAttemptResult,
        Action<T> copyInto,
        string projectName,
        string what,
        Action<Exception?, string, string> recordSnapshotFailure)
        where T : class
    {
        InvalidOperationException? lastFailure = null;
        for (int attempt = 0; attempt < SnapshotAttempts; attempt++)
        {
            T attemptResult = newAttemptResult();
            try
            {
                copyInto(attemptResult);
                return attemptResult;
            }
            catch (InvalidOperationException ex)
            {
                lastFailure = ex;
            }
        }

        recordSnapshotFailure(lastFailure, projectName, what);
        return null;
    }

    private static void CopyPackageReferencesInto(IEnumerable? items, List<BuildEvidenceItem> destination)
    {
        if (items is null)
        {
            return;
        }

        foreach (object entry in items)
        {
            if (entry is null)
            {
                continue;
            }

            string? itemType;
            if (entry is DictionaryEntry dictionaryEntry)
            {
                itemType = dictionaryEntry.Key as string;
                if (!string.Equals(itemType, "PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (dictionaryEntry.Value is ITaskItem crossNodeItem)
                {
                    destination.Add(new BuildEvidenceItem(crossNodeItem.ItemSpec, MetadataOf(crossNodeItem)));
                }

                continue;
            }

            Type entryType = entry.GetType();
            itemType = entryType.GetProperty("Key")?.GetValue(entry) as string;
            if (!string.Equals(itemType, "PackageReference", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (entryType.GetProperty("Value")?.GetValue(entry) is not IEnumerable taskItems)
            {
                continue;
            }

            foreach (object element in taskItems)
            {
                if (element is ITaskItem inProcessItem)
                {
                    destination.Add(new BuildEvidenceItem(inProcessItem.ItemSpec, MetadataOf(inProcessItem)));
                }
            }
        }
    }

    // Pulls the VersionOverride metadata from a PackageReference item. Other
    // metadata is dropped: the lint only needs the optional central-management
    // override to detect a PackageReference that bypasses Directory.Packages.props.
    private static IReadOnlyDictionary<string, string> MetadataOf(ITaskItem taskItem)
    {
        Dictionary<string, string> metadata = [with(StringComparer.Ordinal)];
        foreach (DictionaryEntry entry in taskItem.CloneCustomMetadata())
        {
            if (entry.Key is string key
                && string.Equals(key, "VersionOverride", StringComparison.OrdinalIgnoreCase))
            {
                metadata["VersionOverride"] = entry.Value as string ?? string.Empty;
            }
        }

        return metadata;
    }
}
