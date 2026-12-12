namespace Sy11a.Gate;

// One row of the 0006 step 4 profile-options file: the editorconfig key
// a profile is allowed to set, the kebab-case `family` it groups under
// (shared rules across a family are mirrored to all of its keys), the
// exact set of values the profile may pick, and the human reason the
// rule exists (0006 step 4 R-...).
public sealed record ProfileOptionEntry(string Key, string Family, IReadOnlyList<string> Values, string Reason);