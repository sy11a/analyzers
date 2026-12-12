namespace Sy11a.Deps.Inputs;

// One group of the discovery walk (case 0011 R-063): every repository
// the walk found that shares one remote — the stable key the document
// keys its findings by and the dedupe of the fleet's own worktrees —
// and the checkout the group is scanned through: the first one the
// walk met, the ordinally first under the roots as they were given.
// The key is the remote's identity normalised (`RemoteIdentity`): no
// credential in it, and one spelling for one remote, so two clones of
// one remote are one group however they spell it. A repository with no
// `origin` remote is a group of its own, keyed by its absolute git
// dir: two such repositories share nothing the gate could dedupe on.
// A record, because the group is data with value equality.
internal sealed record RepositoryGroup(string Key, string Checkout);
