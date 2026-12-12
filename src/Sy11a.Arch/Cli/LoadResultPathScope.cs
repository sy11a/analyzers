namespace Sy11a.Arch.Cli;

// Which roots a path of the load result may lie under (#1369 S2b, Q2).
internal enum LoadResultPathScope
{
    // Project files and project-reference targets.
    Repository,

    // Documents, additional and analyzer config documents, metadata
    // references, the declaring file of a ProjectReference item.
    ToolInputs,
}
