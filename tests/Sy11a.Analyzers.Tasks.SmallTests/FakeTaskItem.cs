using System.Collections;
using Microsoft.Build.Framework;

namespace Sy11a.Analyzers.Tasks.SmallTests;

/// <summary>
/// An item with its spec kept verbatim: MSBuild's own TaskItem runs a spec through FixFilePath, which on Linux turns a literal
/// '\' into '/', and the rows need that character to reach both tasks unchanged.
/// </summary>
internal sealed class FakeTaskItem(string itemSpec, IReadOnlyDictionary<string, string>? metadata = null) : ITaskItem
{
    private readonly Dictionary<string, string> _metadata = new(metadata ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);

    public string ItemSpec { get; set; } = itemSpec;

    public ICollection MetadataNames => _metadata.Keys;

    public int MetadataCount => _metadata.Count;

    public string GetMetadata(string metadataName) => _metadata.TryGetValue(metadataName, out string? value) ? value : string.Empty;

    public void SetMetadata(string metadataName, string metadataValue) => _metadata[metadataName] = metadataValue;

    public void RemoveMetadata(string metadataName) => _metadata.Remove(metadataName);

    public void CopyMetadataTo(ITaskItem destinationItem)
    {
        ArgumentNullException.ThrowIfNull(destinationItem);
        foreach (KeyValuePair<string, string> entry in _metadata)
        {
            destinationItem.SetMetadata(entry.Key, entry.Value);
        }
    }

    public IDictionary CloneCustomMetadata() => new Dictionary<string, string>(_metadata, StringComparer.OrdinalIgnoreCase);
}
