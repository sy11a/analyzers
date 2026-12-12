namespace Sy11a.Docs.Repository;

// The failure of a listing of the index of a repository whose root git
// named (case 0009 R-005, #834): the listing of the index failed, or git
// printed an entry of it in no known form. The failure carries the root
// git named, so the caller knows the root of the run even though the
// index of the repository cannot be listed.
internal sealed class RepositoryRootException : Exception
{
    public RepositoryRootException(string root, Exception failure)
        : base("The index of the repository at '" + root + "' could not be listed: " + failure.Message, failure)
    {
        Root = root;
        Failure = failure;
    }

    // The root of the repository, as git named it: the root of the run,
    // even though the index of the repository cannot be listed.
    public string Root { get; }

    // The failure the listing ended with: the failure of the git call that
    // listed the index, or the failure of the parse of what it printed.
    public Exception Failure { get; }
}
