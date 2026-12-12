namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The state these tests touch is process wide - the registered fragments of the mask (ProtectedText) and the console of the
/// entry-point rows - so they share one collection that nothing runs beside.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideSerial
{
    public const string Name = "OpsecProcessWide";
}
