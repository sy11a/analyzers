namespace Sy11a.Deps.Rules;

// One installed component the host comparison reads (case 0011
// R-060): a shared framework's name or `sdk`, the version as the
// listing wrote it, and the component's own directory relative to the
// dotnet root, `/`-terminated — the place a finding of the component
// points at. A record, because the component is data with value
// equality.
internal sealed record HostComponent(string Kind, string Version, string Path);
