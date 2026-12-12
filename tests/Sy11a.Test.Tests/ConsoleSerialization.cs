namespace Sy11a.Test.Tests;

// Classes that capture or write Console.Out / Console.Error share this collection, so none of them runs in
// parallel with another (a redirected writer would otherwise swallow or receive another class's output).
[CollectionDefinition(ConsoleCollection.Name, DisableParallelization = true)]
public sealed class ConsoleSerialization;
