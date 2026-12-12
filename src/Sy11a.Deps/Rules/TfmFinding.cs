namespace Sy11a.Deps.Rules;

// One finding of the target-framework rules (case 0011 R-062): the
// rule id (SYV0022), whether it fails the gate or is an advisory
// signal (R-004), the file and line where the project wrote the
// moniker — a project finding has a line, unlike a host one, whose
// place is an install directory — and the message. The project the
// finding is about and the channel it judged travel with it: the
// rules judge once per project and channel, and the caller keys the
// finding by the project the finding names (review r37 M1) — the
// place is where the moniker was written, which is not the project's
// own file when a shared `Directory.Build.props` wrote it, so the
// place cannot name the project. A record, because the finding is
// data with value equality.
internal sealed record TfmFinding(
    string RuleId,
    bool IsError,
    string File,
    int Line,
    string Message,
    string ProjectPath = "",
    string Channel = "");
