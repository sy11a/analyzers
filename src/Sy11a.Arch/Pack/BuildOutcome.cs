namespace Sy11a.Arch.Pack;

// The outcome of building a `TouchedSet`: either a `Set` to render, or a
// `Failure` (the argument was neither a file nor a parseable namespace,
// or it was a file that does not belong to the loaded solution). The
// command exits 2 with the `Message`; the optional `Hint` line is
// appended underneath for the case where the user typed a wrong path
// or name.
internal abstract record BuildOutcome
{
    internal sealed record Ok(TouchedSet Set) : BuildOutcome;

    internal sealed record Failure(string Message, string? Hint) : BuildOutcome;
}
