namespace Sy11a.Git.Rules;

// A file the rule checks (case 0010 R-052): the path it has at the base
// and the path it has at the head. A null base path means that the base
// of the file is unknown (#764, R-052).
internal readonly record struct SignalFile(string? BasePath, string HeadPath);
