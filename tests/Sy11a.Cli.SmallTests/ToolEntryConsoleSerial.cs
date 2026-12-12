namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The console is process wide: the shared entry point writes its internal-error report to it, so the rows that redirect it
/// share this collection and nothing runs beside it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ToolEntryConsoleSerial
{
    public const string Name = "ToolEntryConsole";
}
