namespace Sy11a.Deps.Tests;

/// <summary>
/// The tests that run the command in this process change the current directory and the console, which are process wide: they
/// share one collection that nothing runs beside.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InProcessGroup
{
    public const string Name = "InProcess";
}
