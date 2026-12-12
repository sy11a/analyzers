namespace Sy11a.Test.ProcessTests;

// Classes that change process-wide environment variables share this collection, so none of them runs in
// parallel with another class (a child process started elsewhere would otherwise inherit the changed value).
[CollectionDefinition(EnvironmentCollection.Name, DisableParallelization = true)]
public sealed class EnvironmentSerialization;
