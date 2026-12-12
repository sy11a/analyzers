namespace Sy11a.Catalog.Tests;

/// <summary>
/// The tests that change the <c>PATH</c> or the console of the test process, which are process wide: they share one
/// collection that nothing runs beside.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateGroup
{
    public const string Name = "ProcessState";
}
