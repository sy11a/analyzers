namespace Sy11a.Gate.FileTree;

// Why a gate wrote no report: the message for stderr and the problem of
// the run, the reason for the last line of stdout — the `sarif: none (…)`
// line an agent that reads only stdout sees.
public sealed record TreeWriteRefusal(string Message, string Reason);
