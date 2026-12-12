namespace Sy11a.Arch.Tests;

// Classes that change the environment of the test process share this collection, so none of them runs in parallel with
// another class (a child process started elsewhere would otherwise inherit the changed value).
[CollectionDefinition(EnvironmentCollection.Name, DisableParallelization = true)]
public sealed class EnvironmentCollectionDefinition;
