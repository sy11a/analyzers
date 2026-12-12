namespace Sy11a.Gate.Workspace;

// One failing finding accepted by a verdict (case 0006 R-080): the
// finding as it would have failed (same fields), plus the verdict's
// reason and approval date. Approved is the yyyy-MM-dd value from
// verdicts.yaml, serialised in the same form. Reason is the free-text
// justification the operator recorded.
public sealed record ProfileAcceptedFinding(ProfileFinding Finding, string Reason, string Approved);
