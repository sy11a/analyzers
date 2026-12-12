namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The three steps of one pack attempt, as the repack loop drives them.
/// </summary>
internal interface IPackAttempts
{
    Task PackAndInstallAsync(CancellationToken cancellationToken);

    List<string> FindMismatches();

    void Reset();
}
