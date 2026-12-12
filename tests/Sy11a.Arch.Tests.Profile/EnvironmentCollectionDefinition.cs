namespace Sy11a.Arch.Tests;

// The classes that run the command tree in this process share this collection, so none of them runs in parallel with
// another class: an in-process load replaces the environment of the test process for the build host, and a child process
// started elsewhere (ArchTool) would otherwise inherit the filtered environment or start with no PATH. It is also the
// console collection of this project (the console is process wide).
[CollectionDefinition(EnvironmentCollection.Name, DisableParallelization = true)]
public sealed class EnvironmentCollectionDefinition;
