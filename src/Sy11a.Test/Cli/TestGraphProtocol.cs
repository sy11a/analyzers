namespace Sy11a.Test.Cli;

// sy11a-test's own graph protocol names: the target the Gate reader invokes and the
// property carrying the run dir. Distinct from the lint's gate tokens, whose byte
// match is exempt only in the lint's own targets file.
internal static class TestGraphProtocol
{
    public const string ListReferencesTarget = "Sy11aTestListReferences";
    public const string RunDirProperty = "Sy11aTestRunDir";
}
