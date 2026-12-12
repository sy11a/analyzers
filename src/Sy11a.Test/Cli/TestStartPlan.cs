namespace Sy11a.Test.Cli;

// The planned start of one MTP run (#951): FileName is the resolved full
// path of the program that runs — dotnet, or the sandbox's bwrap — and is
// null when no trusted PATH entry holds the sandbox's bwrap, the answer
// TestProcessRunner fails closed on. #961: Refused is the refusal text
// when SandboxProgramTrust's ownership check refused the bwrap candidate
// (exactly one of FileName / Refused is null then); the consumer reports
// it as the could-not-start detail. Both null is the not-found answer of
// #951, and the plain dotnet path carries neither.
internal sealed record TestStartPlan(string? FileName, string? Refused, string WorkingDirectory, IReadOnlyList<string> Arguments, string? RunDirectory = null);
