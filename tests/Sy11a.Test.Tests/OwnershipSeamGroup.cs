namespace Sy11a.Test.Tests;

/// <summary>
/// The classes that put the static ownership seam of the sandbox program trust in place share this collection, which
/// nothing runs beside: the seam is process wide, so a class that runs in parallel with one that set it would read its
/// answers.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OwnershipSeamGroup
{
    public const string Name = "OwnershipSeam";
}
