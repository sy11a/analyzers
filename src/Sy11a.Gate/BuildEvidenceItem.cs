namespace Sy11a.Gate;

// One logged item: the item spec plus its metadata (name → value).
public sealed record BuildEvidenceItem(
    string Spec,
    IReadOnlyDictionary<string, string> Metadata);
