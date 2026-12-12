namespace Sy11a.Gate;

// The optional extras of a finding. Subject names the text a finding sits in
// when it is not a file (for example "title", "body", "commit:<sha>",
// "branch"); the finding's StartLine is then the line inside that text.
// The fix fields describe the repair: its safety, the exact command and
// whether the fix would touch something that is already shared.
// PathBaseId names the base a finding's Path is relative to when that is not
// the repository (a host finding, relative to the dotnet root); null means
// the repository, as today. The name does not start with "Uri" because
// CA1056 and CA1054 - both errors in this repository's own policy - forbid a
// public string member with such a name; the SARIF key it is written under is
// still "uriBaseId".
public sealed record FindingDetails(string? Subject, string? FixSafety, string? FixCommand, bool? FixSharedRef, string? PathBaseId = null);
