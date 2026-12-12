namespace Sy11a.Docs.Rules;

// The side of the drift a file is on: the file is in the start set of one
// of the two harnesses, and in the start set of the other it is not.
//
// The order of the sides is the order of the report: the files of Claude
// Code come first, and the files of opencode after them.
internal enum DriftSide
{
    // The file is in the start set of Claude Code only.
    ClaudeOnly,

    // The file is in the start set of opencode only.
    OpencodeOnly,
}
