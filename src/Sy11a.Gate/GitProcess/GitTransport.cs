namespace Sy11a.Gate.GitProcess;

// The transport of one bounded git run: what the run may dial.
// LocalOnly - the default of every read: no transport at all. The
//   environment of the run refuses every protocol (an empty
//   GIT_ALLOW_PROTOCOL, which names none) and the command line
//   refuses it too (protocol.allow=never), so a run that asks for a
//   remote fails instead of dialling.
// FetchAllowed - the one run that may reach a remote: the corpus
//   fetch of the catalog and the ls-remote of the deps runner. The
//   environment of such a run names https alone (GIT_ALLOW_PROTOCOL),
//   so a remote over ssh, the filesystem or a command is refused, fail
//   closed, not dialled.
public enum GitTransport
{
    LocalOnly = 0,
    FetchAllowed = 1,
}
