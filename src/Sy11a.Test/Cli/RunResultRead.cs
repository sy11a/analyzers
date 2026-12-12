namespace Sy11a.Test.Cli;

// The answer of one link-safe results read (#884): the text of a regular
// file inside the bound, the refusal that names why the file was not read,
// or — both null — a file that is not there. The refusal is what the
// callers report as that project's SYT-RUN run-stop; a missing file is
// none (the callers keep their own no-file handling: the TRX read's "no
// TRX", the coverage enumeration's silent skip of a file that vanished
// between the enumeration and the read, the mutation report read's own
// not-found line). The mutation report's caller is the mutate flow, not
// `check`: it maps a refusal to the mutate tool-failure — a `sy11a-test`
// stderr line and the pair outcome's ToolFailure — over the same answer.
internal sealed record RunResultRead(string? Text, string? Refusal)
{
    public static RunResultRead Read(string text) => new(text, Refusal: null);

    public static RunResultRead Gone() => new(Text: null, Refusal: null);

    public static RunResultRead Refuse(string refusal) => new(Text: null, refusal);

    // True when the file is not there at all: neither a text nor a refusal.
    public bool Missing => Text is null && Refusal is null;
}
