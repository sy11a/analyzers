namespace Sy11a.Git.Tests;

/// <summary>
/// The tests that run the command in this process change the current directory, the console and <c>PATH</c>, which are process
/// wide: they share one collection that nothing runs beside.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InProcessGroup
{
    public const string Name = "InProcess";
}
