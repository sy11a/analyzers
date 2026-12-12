namespace Sy11a.Docs.Repository;

// The third name of opencode, below the layer line: the classifier of the
// AI items and the inventory of them read the name here, and the layer
// above reads it through `EntryFiles`.
//
// #944 (opencode V2, the `AGENTS.md` alone) drops the name with the four
// places of `EntryFiles.cs:47-52`: the classifier case, the pass of the
// inventory that shadows it, the branch of SYD0001 that reads it and the
// case of the link rule that reads it.
internal static class EntryNames
{
    // The third name of opencode: it is an entry file of opencode alone,
    // and no rule of Claude Code reads it (opencode v1.19.4, ruling of
    // the review 2026-10-27, #906).
    internal const string ContextMd = "CONTEXT.md";
}
