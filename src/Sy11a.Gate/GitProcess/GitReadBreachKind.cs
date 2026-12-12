namespace Sy11a.Gate.GitProcess;

// What ended a bounded git read without an answer: the kind names
// the breach, so a caller can word the failure its own way - the
// catalog's fetch says "git fetch timed out after 120 s" - without
// reading the message of the runner and guessing what it says. The
// names are the ones the runner's messages use, so a caller that shows
// the kind shows what the message says.
//
// Public (#1246): the callers of the runner outside this assembly read
// it - the catalog's corpus fetch, the deps runner, the docs client -
// and they read the kind of the failure, not a word of its message.
public enum GitReadBreachKind
{
    // No breach of the runner: the failure is not one of the runner's
    // (an answer in no known form, a refusal of a caller).
    None = 0,

    // The git could not start: none on the PATH, one the ownership
    // check refused, or a start that failed.
    StartFailure = 1,

    // The deadline of the run passed: the git ran too long, or its
    // output did not close before the deadline.
    Timeout = 2,

    // The stdout of the run grew past its cap.
    OutputCap = 3,

    // The stderr of the run grew past its ceiling.
    ErrorCap = 4,

    // The git answered with a non-zero exit.
    ExitCode = 5,

    // The answer could not be read: a pipe that broke, a fault of the
    // reader, an output in an encoding that is not read.
    ReadFailure = 6,
}
