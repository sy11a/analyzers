namespace Sy11a.Arch.Cli;

// What the parent knows before it reads a load result (#1369 S2b): where
// the child was told to write it (inside its run directory, the untrusted
// tree), the nonce the parent put in the request, the child's exit code,
// the allowed roots, and the project files the parent itself read from the
// solution file (SolutionProjectFiles).
internal sealed record LoadResultReadRequest(
    string ResultPath,
    string RunDirectory,
    string Nonce,
    int ExitCode,
    LoadResultRoots Roots,
    IReadOnlyCollection<string> ExpectedProjectFiles);
