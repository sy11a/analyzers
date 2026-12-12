namespace Sy11a.Gate.GitProcess;

// The types a tree entry can have: a file, a directory, a submodule.
internal enum LsTreeType
{
    Unknown,
    Blob,
    Tree,
    Commit,
}
