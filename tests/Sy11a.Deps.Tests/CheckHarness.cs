using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>check --full</c> run in this process over a <see cref="TempRepository"/>: the fixture mirror seeded at the run's clock,
/// the platform given by the test (default: the fixture mirror's latest patch of 10.0), nothing read from the machine.
/// The callers belong to <see cref="InProcessGroup"/>.
/// </summary>
internal static class CheckHarness
{
    /// <summary>
    /// The default clock: 16 days before the end of support of 9.0 (2026-11-10).
    /// </summary>
    public static DateTimeOffset Clock { get; } = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    public static string MirrorDirectory(TempRepository repository) => Path.Combine(repository.SideDirectory, "mirror");

    /// <summary>
    /// <c>check --full</c> and the extra arguments, at the default clock, on the platform at the fixture mirror's latest patch.
    /// </summary>
    public static DepsInvocation FullCheck(TempRepository repository, params string[] extra)
        => Seeded(repository, Clock, PlatformFixtures.AtLatest(), ["check", "--full", .. extra]);

    /// <summary>
    /// <c>check --full</c> and the extra arguments at the clock <paramref name="at"/>.
    /// </summary>
    public static DepsInvocation FullCheckAt(TempRepository repository, DateTimeOffset at, params string[] extra)
        => Seeded(repository, at, PlatformFixtures.AtLatest(), ["check", "--full", .. extra]);

    /// <summary>
    /// <c>check --full</c> and the extra arguments on the given platform.
    /// </summary>
    public static DepsInvocation FullCheckOn(TempRepository repository, PlatformListing platform, params string[] extra)
        => Seeded(repository, Clock, platform, ["check", "--full", .. extra]);

    /// <summary>
    /// The command line over the repository at the clock <paramref name="at"/> on the platform, with the fixture mirror seeded
    /// at that clock (the seeding happens here, before the run).
    /// </summary>
    public static DepsInvocation Seeded(TempRepository repository, DateTimeOffset at, PlatformListing platform, params string[] arguments)
    {
        MirrorFixtures.Seed(MirrorDirectory(repository), at);
        return new DepsInvocation(
            repository.WorkDirectory,
            new FixedTimeProvider(at),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            PlatformFixtures.Seam(platform),
            arguments);
    }

    public static CheckSarif Sarif(TempRepository repository) => CheckSarif.Read(repository.DefaultSarif);

    /// <summary>
    /// The lines the run printed on stderr, trimmed.
    /// </summary>
    public static string[] ErrorLines(DepsRun run)
        => run.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
