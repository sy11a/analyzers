namespace Sy11a.Cli.SmallTests;

/// <summary>
/// One option a tool keeps for itself: the name and the description its
/// root file declares for it. A record so a root's own options are data
/// (literals the file pins), not logic.
/// </summary>
internal sealed record OwnOptionText(string Name, string Description);
