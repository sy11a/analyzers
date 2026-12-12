using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The Cli's map between the platform's own shapes and the ones the
// rules and the report read (case 0011 R-060): the listing becomes the
// components the rules compare and the channels the catalog is asked
// for, the catalog becomes the rules' channels, and the verdict becomes
// the report's parts. The manifest lets only this layer name both
// sides (`DepsCli` -> `DepsInputs`, `DepsRules`, `DepsMirror`), so the
// map lives here and nowhere else.
internal static class HostPlatform
{
    // The SARIF base id a host finding's path is relative to: the
    // dotnet root, the one root the run checked (plan ruling "Which
    // platform `host` reads").
    public const string RootBaseId = "DOTNET_ROOT";

    // The listing as the rules read it: every framework and every SDK
    // the root listed, in listing order, each with the directory of
    // its installed version relative to the root — the path a finding
    // of the component points at. A framework the release metadata
    // does not carry is mapped like any other: the rules refuse it to
    // `NotChecked` themselves, in the one place that knows the names.
    public static IReadOnlyList<HostComponent> Components(PlatformListing platform)
    {
        List<HostComponent> components = [];
        foreach (InstalledFramework framework in platform.Frameworks)
        {
            components.Add(new HostComponent(framework.Name, framework.Version, Relative(framework.Directory, platform.Root)));
        }

        foreach (InstalledSdk sdk in platform.Sdks)
        {
            components.Add(new HostComponent(HostInput.Sdk, sdk.Version, Relative(sdk.Directory, platform.Root)));
        }

        return components;
    }

    // One installed directory relative to the root the listing named,
    // `/` separators and a trailing `/` — `shared/<name>/<version>/`,
    // `sdk/<version>/` — the shape a host finding's path carries.
    private static string Relative(string directory, string root)
        => Path.GetRelativePath(root, directory).Replace('\\', '/') + "/";

    // The channels the catalog is asked for: every shared framework of
    // the ruling (plan ruling "Which platform `host` reads") and every
    // SDK contributes the major.minor of its version, in listing order,
    // each channel once. A version the rules cannot parse asks for
    // nothing: the rules list it as NotChecked themselves, and a
    // prerelease of a channel the index does not list (a daily
    // `12.0.0-alpha` build) must not make the catalog fail. Anything
    // else a listing may carry has no channel in the release metadata,
    // so it must not demand one.
    public static IReadOnlyCollection<string> ChannelsOf(PlatformListing platform)
    {
        List<string> channels = [];
        foreach (InstalledFramework framework in platform.Frameworks)
        {
            if (HostInput.SharedFrameworks.Contains(framework.Name))
            {
                AddChannel(channels, framework.Version);
            }
        }

        foreach (InstalledSdk sdk in platform.Sdks)
        {
            AddChannel(channels, sdk.Version);
        }

        return channels;
    }

    // The channel of one version the rules will compare — only those ask:
    // a version `HostVersions` cannot parse never reaches the catalog.
    // The guards are inverted, so the add ends the method (RCS1208).
    private static void AddChannel(List<string> channels, string version)
    {
        if (!HostVersions.TryParse(version, out Version parsed))
        {
            return;
        }

        string channel = HostVersions.ChannelOf(parsed);
        if (channels.Contains(channel))
        {
            return;
        }

        channels.Add(channel);
    }

    // The catalog as the rules read it: one `HostChannel` per channel
    // the catalog holds, keyed as the catalog holds it — the rules
    // freeze the comparer again on their side.
    public static IReadOnlyDictionary<string, HostChannel> Channels(ReleaseCatalog catalog)
    {
        Dictionary<string, HostChannel> channels = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, ChannelReleases> pair in catalog.Channels)
        {
            channels[pair.Key] = new HostChannel(pair.Value.Channel, pair.Value.EndOfSupport, Releases(pair.Value.Releases));
        }

        return channels;
    }

    // The channel's releases in the document's order.
    private static IReadOnlyList<HostRelease> Releases(IReadOnlyList<ReleaseEntry> entries)
    {
        List<HostRelease> releases = [];
        foreach (ReleaseEntry entry in entries)
        {
            releases.Add(new HostRelease(entry.Version, entry.Date, entry.Security, entry.Cves, Versions(entry), entry.Sdks));
        }

        return releases;
    }

    // One release's runtime versions, keyed by the framework names the
    // listing and the rules speak (`HostInput.SharedFrameworks`): the
    // metadata's three runtime members map to them one to one, and a
    // member the release does not carry is simply absent.
    private static IReadOnlyDictionary<string, string> Versions(ReleaseEntry entry)
    {
        Dictionary<string, string> versions = [with(StringComparer.Ordinal)];
        AddVersion(versions, "Microsoft.NETCore.App", entry.Runtime);
        AddVersion(versions, "Microsoft.AspNetCore.App", entry.AspNetCore);
        AddVersion(versions, "Microsoft.WindowsDesktop.App", entry.WindowsDesktop);
        return versions;
    }

    // The guard is inverted, so the add ends the method (RCS1208).
    private static void AddVersion(Dictionary<string, string> versions, string name, string? version)
    {
        if (version is null)
        {
            return;
        }

        versions[name] = version;
    }

    // The verdict as the report's parts: every error finding is one
    // `Finding` of the report, every advisory finding one advisory
    // signal (R-004), every component the rules did not compare one
    // not-checked line — plus the two host advisories every host run
    // carries: the root line, and the signal of a runtime-only
    // install (review)).
    public static HostReportParts Report(HostVerdict verdict, PlatformListing platform)
    {
        List<Finding> findings = [];
        List<AdvisorySignal> advisory = [];
        foreach (HostFinding finding in verdict.Findings)
        {
            if (finding.IsError)
            {
                findings.Add(FindingOf(finding));
            }
            else
            {
                advisory.Add(SignalOf(finding));
            }
        }

        foreach (HostAdvisory host in Advisories(platform))
        {
            advisory.Add(HostSignal(host));
        }

        return new HostReportParts(findings, advisory, NotCheckedOf(verdict));
    }

    // One error finding of the report: level `error`, the component's
    // path relative to the dotnet root through the `DOTNET_ROOT` base,
    // and no line or column — the directory is the location, and a
    // directory has neither.
    private static Finding FindingOf(HostFinding finding)
    {
        return new Finding(
            finding.RuleId,
            Level: "error",
            finding.Message,
            finding.Path,
            StartLine: 0,
            StartColumn: 0,
            EndLine: 0,
            EndColumn: 0,
            Projects: [],
            TargetFrameworks: [],
            Details: new FindingDetails(
                Subject: null,
                FixSafety: null,
                FixCommand: null,
                FixSharedRef: null,
                PathBaseId: RootBaseId));
    }

    // One advisory finding as the report lists it (R-004): the rule id
    // as its kind, the component's path through the `DOTNET_ROOT` base —
    // the shape the Markdown report gives a based finding, so the path
    // does not read as one relative to the repository — no line, no
    // detail: a signal names what it is about, not where to dig.
    private static AdvisorySignal SignalOf(HostFinding finding)
        => new(finding.RuleId, RootBaseId + "/" + finding.Path, Line: 0, finding.Message, Detail: null);

    // The two host advisories every host run carries (plan ruling "Which
    // platform `host` reads"): the root the run checked, and the other
    // installations it did not — M1 reads the dotnet that runs the
    // tool, nothing else — and, for a runtime-only install, the signal
    // of the empty SDK list (review)): the
    // platform answered `--list-sdks` with nothing and exited 0, so
    // its runtimes were compared as usual — the SDK list is empty, not
    // missing. Each advisory carries the kind the report lists it
    // under and the key the scan's document gives it (R-063 as amended,
    // PR #1020).
    public static IReadOnlyList<HostAdvisory> Advisories(PlatformListing platform)
    {
        List<HostAdvisory> advisories =
        [
            new HostAdvisory(
                "host-root",
                "host#advisory#root",
                $"checked the dotnet at {platform.Root}; other installations "
                    + "(~/.dotnet, DOTNET_ROOT elsewhere, other PATH entries) are not checked in M1"),
        ];

        if (platform.Sdks.Count is 0)
        {
            advisories.Add(new HostAdvisory(
                "host-sdk",
                "host#advisory#runtime-only",
                $"no SDK installed at {platform.Root}: a runtime-only install; its runtimes are checked"));
        }

        return advisories;
    }

    // One host advisory as the report lists it: the kind, no path and
    // no line — they name the root, not a file — and no detail, like
    // every advisory of the report (R-004).
    private static AdvisorySignal HostSignal(HostAdvisory advisory)
        => new(advisory.Kind, Path: null, Line: 0, advisory.Message, Detail: null);

    // The components the rules did not compare, each one line under
    // SYV0020 — the rule a not-compared component leaves unread.
    private static IReadOnlyList<NotCheckedRule> NotCheckedOf(HostVerdict verdict)
    {
        List<NotCheckedRule> notChecked = [];
        foreach (string text in verdict.NotChecked)
        {
            notChecked.Add(new NotCheckedRule(HostRules.SecurityPatchId, text));
        }

        return notChecked;
    }
}
