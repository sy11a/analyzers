using System.Globalization;

namespace Sy11a.Gate;

// Versioning gate for 0006 step 4 profiles: the oldest policy a
// sy11a-lint will still understand and the refusal the gate returns
// when a profile's `policyVersion` is out of range.
public static class ProfileManifestVersion
{
    // The smallest `policyVersion` a profile is allowed to carry. A
    // profile older than this was generated before the census algorithm
    // the current sy11a-lint relies on, so its option set cannot be
    // trusted to match the analyzer diagnostics a tier expects; the
    // only safe response is to regenerate from a fresh census.
    public const string MinimumPolicyVersion = "0.26.0";

    // Returns null when `MinimumPolicyVersion <= policyVersion <= engineVersion`,
    // otherwise the message the gate surfaces to the operator. The two
    // failures are named so an operator who has not yet updated
    // sy11a-lint (the "newer than engine" branch) does not mistake the
    // message for the older-profile branch and vice versa.
    //
    // `engineVersion` is the assembly's informational version
    // (`AssemblyInformationalVersion`), not the four-part assembly
    // version (`AssemblyVersion`): a `0.27.0.0` form throws
    // `InvalidDataException` from `ParseVersion` because it has four
    // parts, not three. A pre-release engine such as `0.27.0-dev.3`
    // accepts a profile at `0.27.0` because `StripEngineSuffix` drops
    // the `-dev.3` suffix before the compare; semver would otherwise
    // order the dev build *before* `0.27.0`. The suffix drop is
    // deliberate: a profile built against the `0.27.0` line is
    // accepted by every build of that line, not only the final
    // release, so a local dev build of the engine does not gate its
    // own profile.
    public static string? Refusal(ProfileManifest manifest, string engineVersion)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(engineVersion);

        int[] minimumParts = ParseVersion(MinimumPolicyVersion);
        int[] manifestParts = ParseVersion(manifest.PolicyVersion);
        int[] engineParts = ParseVersion(StripEngineSuffix(engineVersion));

        // `manifest.PolicyVersion` has already been validated by
        // `ProfileManifest.Parse`, so its three parts parse without
        // throwing; the minimum and engine versions are validated here,
        // because a wrong gate is constructed here too.
        if (Compare(manifestParts, minimumParts) >= 0 && Compare(manifestParts, engineParts) <= 0)
        {
            return null;
        }

        return Compare(manifestParts, minimumParts) < 0
            ? "profile policyVersion " + manifest.PolicyVersion
                    + " is older than the minimum " + MinimumPolicyVersion
                    + ": regenerate the profile from a census"
            : "profile policyVersion " + manifest.PolicyVersion
                    + " is newer than the engine " + engineVersion
                    + ": update sy11a-lint";
    }

    // Three-integer semantic-version segment parser. The `-suffix` and
    // `+metadata` parts of a semver (e.g. `1.2.3-beta.1+sha.deadbeef`)
    // are not allowed in a `policyVersion` (the manifest parser rejects
    // them), but the `engineVersion` is the sy11a-lint assembly version
    // of a dev build and can carry them. `engineVersion` is stripped to
    // the bare `x.y.z` by `StripEngineSuffix`; the `policyVersion` and
    // the minimum stay strict, because a malformed version string is a
    // manifest error and not something to silently accept.
    private static int[] ParseVersion(string version)
    {
        string[] parts = version.Split('.');
        if (parts.Length is not 3)
        {
            throw new InvalidDataException("version '" + version + "' must have three non-negative integer parts separated by '.'.");
        }

        int[] result = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length is 0
                || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int segment)
                || segment < 0)
            {
                throw new InvalidDataException("version '" + version + "' must have three non-negative integer parts separated by '.'.");
            }

            result[i] = segment;
        }

        return result;
    }

    // Lexicographic three-part compare, in segment order (major, minor,
    // patch). Negative when `left` sorts before `right`, zero when
    // equal, positive when after.
    private static int Compare(int[] left, int[] right)
    {
        for (int i = 0; i < left.Length; i++)
        {
            int difference = left[i].CompareTo(right[i]);
            if (difference is not 0)
            {
                return difference;
            }
        }

        return 0;
    }

    // Dev builds carry a `-suffix` and `+metadata` (e.g. `0.27.0-dev.3+abc`).
    // Everything from the first `-` or `+` is dropped here so the three-
    // integer core is what `ParseVersion` sees; the manifest's `policyVersion`
    // and the constant minimum keep their full string form, because a
    // `-` or `+` there means a malformed manifest the policy is meant
    // to reject, not a dev tag to silently absorb.
    private static string StripEngineSuffix(string engineVersion)
    {
        int firstDash = engineVersion.IndexOf('-', StringComparison.Ordinal);
        int firstPlus = engineVersion.IndexOf('+', StringComparison.Ordinal);
        int cut;
        if (firstDash < 0)
        {
            cut = firstPlus;
        }
        else if (firstPlus < 0)
        {
            cut = firstDash;
        }
        else
        {
            cut = Math.Min(firstDash, firstPlus);
        }

        return cut < 0 ? engineVersion : engineVersion[..cut];
    }
}