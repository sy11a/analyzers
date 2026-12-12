using System.Reflection;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The time bound a test fixture puts on one child process (<c>dotnet pack</c>, a tool run). The real bound of a test
/// project is its tier timeout (0002 R-074: small 1 minute, medium 5, large 15; applied per project run through MTP
/// <c>--timeout</c>). A per-command bound only gives a hung command a clear message of its own, so it must never
/// exceed the tier timeout: it is 90% of it. A fixed number (5, 10 or 20 minutes) would either fire before a loaded
/// machine finishes or hide behind a tier timeout that fires first without naming the command.
/// It lives in a shared support library, so the tier is read from the test application that runs it (the entry
/// assembly), never from the library's own small tier.
/// </summary>
public static class TierTimeout
{
    private const string MetadataKey = "Sy11aTestTier";
    private const double CommandShare = 0.9;

    /// <summary>
    /// The per-command bound of the running test project, from its stamped tier.
    /// </summary>
    public static TimeSpan CommandBound { get; } = CommandBoundFor(StampedTier());

    public static TimeSpan Of(string tier)
    {
        return tier switch
        {
            "small" => TimeSpan.FromMinutes(1),
            "medium" => TimeSpan.FromMinutes(5),
            "large" => TimeSpan.FromMinutes(15),
            _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "the tier is small, medium or large"),
        };
    }

    public static TimeSpan CommandBoundFor(string tier) => Of(tier).Multiply(CommandShare);

    private static string StampedTier()
    {
        Assembly testApplication = Assembly.GetEntryAssembly()
            ?? throw new InvalidOperationException("the test run has no entry assembly to read the test tier from.");
        return testApplication
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key is MetadataKey)?.Value
            ?? throw new InvalidOperationException($"the test assembly carries no {MetadataKey} metadata: set Sy11aTestTier in its project file.");
    }
}
