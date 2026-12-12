namespace Sy11a.Gate;

// Why a raw path spelling may be untrusted (#841): it names a different file than
// the folded/normalised form the trust check would otherwise look at.
public enum UntrustedSpelling
{
    // No untrusted spelling found.
    None,

    // The path contains a `.` or `..` segment.
    RelativeSegment,

    // The raw path contains a `\`, which on Unix is not a separator.
    Backslash,
}
