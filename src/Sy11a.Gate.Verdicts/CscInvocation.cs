namespace Sy11a.Gate.Verdicts;

// One compiled project context the lint's profile verdict pass feeds to the
// gate's Roslyn-free entry point (case 0006 step 7 T3 part 1): the project's
// name (file name without extension), the TargetFramework the build recorded,
// the project directory (forward-slashed absolute form, the same shape the
// Csc command line references use), and the Csc arguments already split
// (no compiler binary, no `dotnet exec ... csc.dll` wrapper). The lint owns
// the BuildEvidence-to-CscInvocation translation (the IsCsprojProject /
// FindCscTask / empty-command-line / compiler-stripping rules); the gate
// only parses and compiles.
public sealed record CscInvocation(
    string ProjectName,
    string TargetFramework,
    string ProjectDirectory,
    IReadOnlyList<string> Arguments);