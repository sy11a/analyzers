namespace Sy11a.Test.Cli;

// A test project sy11a-test will build and run, selected from the graph facts.
// RunAlone is the project's Sy11aTestRunAlone fact: true only for the literal
// "true" (case-insensitive), like IsTestProject.
// MemoryThresholdBytes is the memory the project's large-tier run waits for
// (its Sy11aTestMemoryMb, clamped to [512 MiB, MemTotal]; the default when
// the project gives none). MemoryThresholdGivenMegabytes is the value the
// project gave in megabytes (null: none, or a value that does not parse),
// so the run can name a clamped value in its notes.
internal sealed record TestProject(
    string Name,
    string ProjectPath,
    string RepoRelativePath,
    string TargetPath,
    TestTierLimit Tier,
    bool RunAlone = false,
    long MemoryThresholdBytes = TestMemoryGuard.DefaultThresholdBytes,
    long? MemoryThresholdGivenMegabytes = null);
