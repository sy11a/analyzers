namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The console is process wide: the entry-point tests redirect it, so they share this collection and nothing runs beside it.
/// </summary>
[CollectionDefinition(ProgramMainConsoleSerial.Name, DisableParallelization = true)]
public sealed class ProgramMainConsoleSerial
{
    public const string Name = "ProgramMainConsole";
}
