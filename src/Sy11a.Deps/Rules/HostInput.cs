namespace Sy11a.Deps.Rules;

// The vocabulary the host rules' inputs speak (case 0011 R-060): the
// kind of an installed SDK and the shared frameworks the release
// metadata carries. The Cli's map writes these values into
// `HostComponent.Kind`; the rules and the map read the same constants
// here, so a listing entry with another name is refused in the one
// place that knows the names (plan ruling "Which platform `host`
// reads").
internal static class HostInput
{
    // The kind of the SDK line, as `HostComponent.Kind` carries it.
    public const string Sdk = "sdk";

    // The shared frameworks of the release metadata: a listing entry
    // with another name has no channel in the metadata, so it is not
    // compared — it must not demand one.
    public static readonly IReadOnlySet<string> SharedFrameworks = new HashSet<string>(
        ["Microsoft.NETCore.App", "Microsoft.AspNetCore.App", "Microsoft.WindowsDesktop.App"],
        StringComparer.Ordinal);
}
