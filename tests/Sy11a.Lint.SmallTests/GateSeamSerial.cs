namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The gate-config rows set two static seams of GateNuGetConfig, so they share this collection and never run at the same
/// time as any other row.
/// </summary>
[CollectionDefinition(GateSeamScope.CollectionName, DisableParallelization = true)]
public sealed class GateSeamSerial;
