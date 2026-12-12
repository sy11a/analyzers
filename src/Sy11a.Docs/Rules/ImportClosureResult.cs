using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The result of the import closure: the regular files it loads, the name
// each of them is loaded by, the findings of the imports that do not
// resolve, and the finding of an entry link that resolves to no file.
//
// The names are as many as the files, and they stand in the same order:
// the name of a file is the name the harness loads it by, the linked name
// of a file below a directory link (#781) and the path of the file itself
// in every other case. The file is the file the harness reads, and the
// name is the name it counts it under (#900).
internal sealed record ImportClosureResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Names,
    IReadOnlyList<Finding> Findings,
    Finding? EntryFinding);
