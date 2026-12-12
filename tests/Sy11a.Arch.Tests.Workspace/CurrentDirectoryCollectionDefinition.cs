namespace Sy11a.Arch.Tests;

// A non-parallel collection runs alone, so it is safe for both the console capture and the current directory (both are process wide).
[CollectionDefinition(CurrentDirectoryCollection.Name, DisableParallelization = true)]
public sealed class CurrentDirectoryCollectionDefinition;
