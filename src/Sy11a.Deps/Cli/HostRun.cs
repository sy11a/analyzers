using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;

namespace Sy11a.Deps.Cli;

// The host comparison both `host` and `check` run (case 0011 R-060,
// R-061): the mirror is the only adviser (R-022) — before any rule
// runs, every source must be present, readable and not older than
// `MirrorFreshness.MaxAge`, and each that is not is one SYV-MIRROR
// problem, exit 2, for the gate never falls back to a live API. The
// platform the run reads is the dotnet that runs the tool, root and
// all (R-061): a platform that does not answer its listing commands
// is SYV-HOST, exit 2, and a channel whose metadata the mirror could
// not give whole is the same refusal under SYV-MIRROR. What survives
// is compared — SYV0020 behind a security patch past its deadline,
// SYV0021 past end of support (R-080) — and the commands that run it
// (`HostCommand`, `CheckCommand`) report the refusal (`DepsRefusals`)
// or the verdict (`DepsReports.Host`); this class reads and answers,
// it writes nowhere.
internal static class HostRun
{
    // The mirror is read first (R-022), then the platform — the root
    // resolved from the tool's own runtime, never PATH — then the
    // mirror's catalog of the platform's channels plus the extra ones
    // a caller brings. The platform's own channels load whole or not
    // at all (R-022): each the mirror cannot give whole is one
    // SYV-MIRROR problem. An extra channel — `check`'s target
    // frameworks — is lenient about one thing only: the release
    // index not listing it is no problem and no entry (plan ruling
    // "Target frameworks without a build" — the mirror may be older
    // than the framework), and the rules that asked answer its
    // absence as a not-checked line, not SYV-MIRROR; an extra the
    // index does list keeps the whole-or-nothing read, for a file
    // that is missing or unreadable is a broken mirror, not an older
    // one. Last the rules run, on the clock the injected provider
    // carries: an error finding fails the run with the findings exit,
    // everything else only lists (R-004).
    public static HostRunResult Evaluate(
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host,
        IReadOnlyCollection<string> extraChannels)
    {
        MirrorStore store = new(mirror.Directory);
        IReadOnlyList<string> problems = MirrorFreshness.Problems(store, time.GetUtcNow());
        if (problems.Count > 0)
        {
            return HostRunResult.Refusal(GateErrors.Mirror, problems);
        }

        PlatformListing platform;
        try
        {
            platform = host.ReadPlatform();
        }
        catch (PlatformUnreadableException ex)
        {
            return HostRunResult.Refusal(GateErrors.Host, [ex.Message]);
        }

        // The platform's channels strict, the extras lenient in the
        // one way the comment above names — the reader owns the
        // distinction, and the dedup with it: an extra the platform
        // already carries is the platform's channel, whole or not.
        ReleaseCatalog catalog = ReleaseCatalogReader.Load(
            store, HostPlatform.ChannelsOf(platform), extraChannels);
        if (catalog.Problems.Count > 0)
        {
            return HostRunResult.Refusal(GateErrors.Mirror, catalog.Problems);
        }

        HostVerdict verdict = HostRules.Evaluate(
            HostPlatform.Components(platform),
            HostPlatform.Channels(catalog),
            catalog.KevCves,
            Today(time));
        if (verdict.MissingChannels.Count > 0)
        {
            return HostRunResult.Refusal(GateErrors.Mirror, MissingChannelProblems(verdict.MissingChannels));
        }

        return HostRunResult.Success(verdict, platform, catalog);
    }

    // The day the comparison runs on: the UTC date of the injected clock
    // (plan ruling "The clock in tests") — every deadline and every
    // end-of-support date is measured against it. The one helper every
    // rule of this tool reads the clock through, `check`'s target
    // framework rules included: one clock, one shape.
    internal static DateOnly Today(TimeProvider time)
        => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    // A channel the rules looked for and the catalog did not carry: the
    // comparison never runs on a channel it could not read, so each is
    // one SYV-MIRROR problem, phrased as the reader phrases its own.
    private static IReadOnlyList<string> MissingChannelProblems(IReadOnlyList<string> channels)
    {
        List<string> problems = [];
        foreach (string channel in channels)
        {
            problems.Add(MirrorErrors.NoSource(channel));
        }

        return problems;
    }
}
