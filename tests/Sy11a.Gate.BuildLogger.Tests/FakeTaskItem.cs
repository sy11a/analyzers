using System.Collections;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// An ITaskItem with an item spec and custom metadata, as the build forwards task inputs.
internal sealed class FakeTaskItem : ITaskItem
{
    private readonly Dictionary<string, string> _metadata;

    public FakeTaskItem(string itemSpec, params (string Name, string Value)[] metadata)
    {
        ItemSpec = itemSpec;
        _metadata = metadata.ToDictionary(static m => m.Name, static m => m.Value, StringComparer.Ordinal);
    }

    public string ItemSpec { get; set; }

    public ICollection MetadataNames => _metadata.Keys;

    public int MetadataCount => _metadata.Count;

    public string GetMetadata(string metadataName) => _metadata.GetValueOrDefault(metadataName, string.Empty);

    public void SetMetadata(string metadataName, string metadataValue) => _metadata[metadataName] = metadataValue;

    public void RemoveMetadata(string metadataName) => _ = _metadata.Remove(metadataName);

    public void CopyMetadataTo(ITaskItem destinationItem)
    {
        foreach ((string name, string value) in _metadata)
        {
            destinationItem.SetMetadata(name, value);
        }
    }

    public IDictionary CloneCustomMetadata() => new Dictionary<string, string>(_metadata, StringComparer.Ordinal);
}
