namespace Sy11a.Docs.Tests;

/// <summary>
/// The tests that change the <c>PATH</c> of the test process, which is process wide: they share one collection that nothing
/// runs beside.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateGroup
{
    public const string Name = "ProcessState";
}
