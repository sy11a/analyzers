namespace Sy11a.Deps.Cli;

// One scanned remote's ref (case 0011 R-063 as amended, PR #1020):
// the remote the group is, the local tracking ref that was read, the
// object id that ref resolved to — the commit the head read — and the
// object id the remote's own `ls-remote` answer named. Both ids in
// the document make a stale local tracking ref visible: the scan reads
// the repository's state as the local ref has it, and the remote's
// own answer says where that state stands against the remote. A
// remote whose ref would not resolve is in the document too, with
// nothing known of it: the member is there and its null says what is
// unknown. A record, because the entry is data with value equality.
internal sealed record ScanRef(
    string Remote,
    string? Ref,
    string? LocalObjectId,
    string? RemoteObjectId);
