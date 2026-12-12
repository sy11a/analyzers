namespace Sy11a.Gate.Tests;

/// <summary>
/// The console is process wide: the test classes that redirect it share this collection so they never run at the same time.
/// </summary>
internal static class ConsoleCollection
{
    public const string Name = "Console";
}
