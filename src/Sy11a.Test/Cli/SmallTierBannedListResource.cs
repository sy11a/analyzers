using System.Reflection;

namespace Sy11a.Test.Cli;

// Loads the small tier's two banned-symbol lists (R-022 cumulative, R-023,
// R-085) from the manifest resources the tool's csproj embeds. The small
// list covers clocks, network, databases, process globals and Task.Delay;
// the medium list adds processes and Playwright; both apply to a medium or
// large project's compilation, so SmallCandidateFinder.Scan is fed the
// union of the two. A missing resource is a packaging bug — the tool
// could not have shipped without the list — so Load throws with the
// resource name. The lists are loaded once per process.
internal static class SmallTierBannedListResource
{
    private const string SmallListResourceName = "Sy11a.Test.BannedSymbols.Sy11a.TierSmall.txt";
    private const string MediumListResourceName = "Sy11a.Test.BannedSymbols.Sy11a.TierMedium.txt";

    private static readonly Lazy<SmallTierBannedList> _value = new(() => ReadAndParse(), LazyThreadSafetyMode.ExecutionAndPublication);

    public static SmallTierBannedList Load() => _value.Value;

    private static SmallTierBannedList ReadAndParse()
    {
        Assembly assembly = typeof(SmallTierBannedListResource).Assembly;
        return SmallTierBannedList.Parse(
        [
            ReadResource(assembly, SmallListResourceName),
            ReadResource(assembly, MediumListResourceName),
        ]);
    }

    private static string ReadResource(Assembly assembly, string name)
    {
        using Stream? stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' was not found in {assembly.GetName().Name}.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
