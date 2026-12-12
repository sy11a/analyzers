namespace Sy11a.Gate.Tests;

/// <summary>
/// The mask a tool binds on the bounded runner's sanitiser (<c>BoundedGit.SanitizedMask</c>) is process wide: the rows that
/// bind one run in this collection, and nothing runs beside them.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SanitizedMaskSerial
{
    public const string Name = "SanitizedMask";
}
