namespace Sy11a.Git.Rules;

// The class of a path in the split of a repository (case 0010 R-064): the
// code of the repository, the text of the repository, or neither.
//
// The repository names the two sets in `git.splitCodeAndText`, and the
// built-in text paths of R-050 (the documentation and the licence) are text
// as well. A path that no set names is other: a change that touches it is
// no mix of code and text.
internal enum SplitClass
{
    Other,
    Code,
    Text,
}
