using System.Text.RegularExpressions;

namespace Sy11a.Gate.Workspace;

// gate.json's `profile`: the NuGet package id and exact version of the
// operator's profile package (0006 step 4, R-040). Restored from the sy11a
// feed by InjectPackages when a profile is named. The id and version flow
// into the restore project's PackageDownload Include/Version (0006 step 4,
// S3c2 security fix): an id that escapes its attribute could inject MSBuild
// XML into a project the gate runs, and a crafted id could also traverse
// out of the trust packages root. `Validate` enforces NuGet's id grammar
// and a strict MAJOR.MINOR.PATCH[-prerelease] on the version, used both
// here (gate.json loader) and by ProfilePackage (defence in depth, before
// the bytes reach InjectPackages). Kept as a `record` (R-002: the
// profile is data with value equality on Id + Version) but `partial`
// because the GeneratedRegex source generator needs the partial
// declaration to emit the regex body.
public sealed partial record WorkspaceProfile(string Id, string Version)
{
    // The NuGet id grammar (https://learn.microsoft.com/en-us/nuget/concepts/package-naming-and-behavior#package-id-rules,
    // S3c2): a run of [A-Za-z0-9_] followed by zero or more (sep
    // [A-Za-z0-9_]+) where sep is '.' or '-', at most 100 characters.
    // Refused inputs surface with a one-line message naming `gate.json`
    // and the member (`profile.id` / `profile.version`).
    [GeneratedRegex("^[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*\\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex IdPattern { get; }

    // The strict version grammar (S3c2): MAJOR.MINOR.PATCH, an optional
    // `-prerelease` made of one or more dot-separated segments of
    // [0-9A-Za-z-]. No build metadata (`+...`), no ranges (`[`, `]`,
    // `>=`, `<=`), no wildcards (`*`), no leading `v`. The pre-release
    // hyphen is mandatory - NuGet's `1.0.0-beta` is a valid pre-release;
    // `1.0.0` alone is. Hyphens inside a pre-release segment are part of
    // the segment (`1.0.0-pre-release` is two segments: `pre` and
    // `release`). Each numeric component is `0` or a run of digits with
    // no leading zero (`01` is refused) so the folder NuGet normalises
    // (`<id lower>/<version>`) cannot drift from another valid form.
    // Anchored with `\z`, not `$`: `$` matches before a final `\n`, so
    // `1.0.0\n` would otherwise pass.
    [GeneratedRegex("^(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*)?\\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VersionPattern { get; }

    // One error message or null. The caller decides whether the message
    // becomes a WorkspaceException (gate.json load) or a
    // ProfileProblemIds.Profile problem (ProfilePackage, defence in depth
    // after the load already passed).
    public static string? Validate(string id, string version)
    {
        if (string.IsNullOrEmpty(id))
        {
            return "gate.json: profile.id must not be empty";
        }

        if (id.Length > 100)
        {
            return "gate.json: profile.id must be at most 100 characters";
        }

        if (!IdPattern.IsMatch(id))
        {
            return "gate.json: profile.id '" + id + "' is not a valid NuGet package id";
        }

        if (string.IsNullOrEmpty(version))
        {
            return "gate.json: profile.version must not be empty";
        }

        return VersionPattern.IsMatch(version)
            ? null
            : "gate.json: profile.version '" + version + "' must be MAJOR.MINOR.PATCH with an optional -prerelease of [0-9A-Za-z-] dot segments";
    }
}
