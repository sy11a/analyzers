namespace Sy11a.Arch.Pack;

// The pack's header line (case 0005 R-003): a single line that records
// the package version, the budget, the pinned jscpd version, and that
// the `--semantic` model is not yet built (P5). No timestamps, no
// absolute paths.
//
// The version and the jscpd pin are passed in by the caller
// (`PackOutput.BuildForRules` for the on-demand query,
// `PackOutput.BuildForPack` for the budgeted pack) so the
// `Sy11a.Arch.Pack` layer does not need to reach back into
// `Sy11a.Arch.Cli` for `EmbeddedPackageVersion` or `JscpdPolicy`
// (one-direction dependency: Pack -> Cli).
//
// `FormatDiff` adds the `| diff <base ref> <base sha, first 12
// characters>` part the review pack records (case 0005 R-004, P4), in
// the order the `Format` line lays down: budget, jscpd, diff, then
// `semantic: not built`. The base sha prefix is the first 12
// hex characters (or the whole sha when shorter); the base ref is the
// ref `check --affected` resolved (the user's `--base` or the default
// `origin/HEAD`). The plan-format word is `diff` so the worker pack
// and the review pack can be told apart from the line alone.
//
// Both headers are produced by one body: `Format` calls it without a
// diff part, `FormatDiff` with one. The plain header stays byte-identical
// to before.
//
// In profile mode (case 0006, R-050 to R-062), the header carries an
// extra ` | profile` part right before ` | semantic: not built`, after
// the diff part when present. No absolute path of the workspace goes
// anywhere in the output. `profileMode: false` keeps the header
// byte-identical to today.
internal static class PackHeader
{
    public static string Format(int? budgetTokens, string version, string jscpdVersion, bool profileMode)
        => Build(budgetTokens, version, jscpdVersion, diffPart: null, profileMode);

    public static string FormatDiff(int? budgetTokens, string version, string jscpdVersion, string baseRef, string baseSha, bool profileMode)
    {
        string shaPrefix = baseSha.Length <= 12 ? baseSha : baseSha[..12];
        string diffPart = " | diff " + baseRef + " " + shaPrefix;
        return Build(budgetTokens, version, jscpdVersion, diffPart, profileMode);
    }

    private static string Build(int? budgetTokens, string version, string jscpdVersion, string? diffPart, bool profileMode)
    {
        string sanitisedVersion = string.IsNullOrEmpty(version) ? "unknown" : version;
        string budget = budgetTokens is { } value
            ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " tokens"
            : "none";
        string profilePart = profileMode ? " | profile" : string.Empty;
        return "<!-- sy11a-arch pack " + sanitisedVersion + " | budget " + budget + " | jscpd " + jscpdVersion + (diffPart ?? string.Empty) + profilePart + " | semantic: not built -->";
    }
}
