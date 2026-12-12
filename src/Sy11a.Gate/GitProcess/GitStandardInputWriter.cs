namespace Sy11a.Gate.GitProcess;

// The writer of a child's standard input: the pipe to write into and
// the token of the run. The writer returns when it has written
// everything it had to say, and the runner closes the pipe then, so a
// child that reads its input to the end sees the end of it.
//
// The writer is asynchronous on purpose: the write runs beside the
// pumps of the run, so the words of a call go to the child while its
// answers come back - the batch of `cat-file --batch` is a
// conversation, and a run that ends its input before it reads the
// answers cannot hold one.
//
// A writer that fails is a failed run: the child would wait for input
// that never comes, so the tree is killed and the run fails closed
// with the kind of the breach, instead of waiting for the deadline.
//
// Public (#1246): the callers outside this assembly - the docs
// client's batch of `cat-file --batch` - write their request lines
// through it, and no caller hands in a start info, a program or a
// path: the runner owns those, and the git of a run is the runner's
// own.
public delegate Task GitStandardInputWriter(Stream stdin, CancellationToken ct);
