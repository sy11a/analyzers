namespace Sy11a.Test.Cli;

// One <guid>.test.txt file written by sy11a-test.targets into the graph run dir.
// The strings keep the escaped form's inverse applied: TestFactsReader unescapes.
// RunAlone is the project's Sy11aTestRunAlone fact; a file without the key
// (an older or newer writer) leaves it empty, which is not run alone.
internal sealed record TestProjectFacts(
    string ProjectPath,
    string IsTestProject,
    string IsTestingPlatformApplication,
    string Tier,
    string TargetPath,
    string TargetFrameworks,
    string LangVersion,
    string TargetFramework,
    string RunAlone = "",
    string MemoryMb = "");
