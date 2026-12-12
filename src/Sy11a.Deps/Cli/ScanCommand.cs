using System.CommandLine;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// `sy11a-deps scan --root <dir> ...` (case 0011 R-063, R-022, R-003,
// R-061): every git repository under each root at its default branch's
// remote ref — grouped by remote, read once per remote, without a
// checkout — plus the host once, as one JSON document for clerk to
// read (V15). The mirror freshness gate (R-022) is checked once before
// the repositories: a stale or missing source is the SYV-MIRROR
// refusal, exit 2. A repository whose ref will not resolve, whose
// commit will not read or whose head read refuses is not skipped: each
// refusal is one ERROR finding in the document under its id, and the
// exit is the findings' — 1 while any error finding exists, 0 with
// advisory findings alone. It writes no SARIF: this is the fleet's
// report, not a run's; refusals are stderr lines and the document goes
// to `--output` (the gate's link-safe write, the whole document or
// none) or to stdout, with one stderr line per finding beside it. The
// document carries the refs the scan read and the lines naming what it
// did not check (R-063 as amended, PR #1020): what the walk did not
// read and what the reads did not judge is visible in the report, and
// the keys carry the installed version and the channel, so two
// components of one channel and two channels of one project are two
// findings. The remote a repository is named by is its identity
// normalised (`RemoteIdentity`): no credential in it, and one spelling
// for one remote, in the key of the findings, in the refs member and
// in the not-checked lines alike.
internal static class ScanCommand
{
    public static Command Build(TimeProvider time, MirrorOptions mirror, HostOptions host)
    {
        Option<string[]> roots = new("--root")
        {
            Description = "Directory to scan for git repositories; repeat the option for more",
            Required = true,
            AllowMultipleArgumentsPerToken = false,
            Arity = ArgumentArity.OneOrMore,
        };
        Option<string?> output = new("--output", "-o")
        {
            Description = "Path of the JSON document (default: stdout)",
        };

        Command command = new("scan", "Scan every repository under the roots at their default branch's remote ref, and the host, and write one JSON document")
        {
            roots,
            output,
        };

        command.SetAction(new ScanAction(roots, output, time, mirror, host).Invoke);

        return command;
    }

    // The action of the scan command: the body of the scan, with the
    // options it reads. The closure holds the five of them, so the
    // command wires the action itself — an action that only awaits a
    // method of its own would be an async state machine with nothing to
    // do — and the action is an anonymous function, not a method group
    // (RCS1207).
    private sealed class ScanAction(
        Option<string[]> roots,
        Option<string?> output,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host)
    {
        public Func<ParseResult, CancellationToken, Task<int>> Invoke
        {
            get
            {
                return async (parseResult, cancellationToken) =>
                {
                    string[] rootValues = parseResult.GetValue(roots) ?? [];
                    string? outputPath = parseResult.GetValue(output);

                    // The freshness gate of the whole run (R-022): checked once,
                    // before any repository is walked or read, so a scan never
                    // spends its reads on a mirror it would refuse by.
                    MirrorStore store = new(mirror.Directory);
                    DateTimeOffset now = time.GetUtcNow();
                    IReadOnlyList<string> stale = MirrorFreshness.Problems(store, now);
                    if (stale.Count > 0)
                    {
                        return Refuse(GateErrors.Mirror, stale);
                    }

                    RootRepositoriesResult found = await RootRepositories.DiscoverAsync(rootValues, cancellationToken).ConfigureAwait(false);
                    if (found.HasProblem)
                    {
                        return Refuse(GateErrors.Usage, [found.Problem!]);
                    }

                    return await ScanAsync(found.Groups, found.NotChecked, outputPath, time, mirror, host, now, cancellationToken).ConfigureAwait(false);
                };
            }
        }
    }

    // The scan over the groups the walk found: each group's head is
    // read once — the ref resolved, the commit and its tree read, the
    // settings and the projects of that tree (SYV0022's inputs), every
    // refusal an error finding — and the host is compared once for the
    // whole run (R-061), on the union of the channels the repositories
    // target, so one catalog answers the frameworks and the platform
    // together. The remotes' own answers — the one network read of each
    // group, `RemoteHead`'s `git ls-remote` — are asked before the
    // serial reads, `LsRemoteParallelism` calls at once (#1047), and
    // the walk below consumes them in the groups' own order. The
    // document carries the refs that were read and the lines naming
    // what the walk and the reads did not check (R-063 as amended, PR
    // #1020).
    private static async Task<int> ScanAsync(
        IReadOnlyList<RepositoryGroup> groups,
        IReadOnlyList<string> walkNotChecked,
        string? output,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host,
        DateTimeOffset now,
        CancellationToken ct)
    {
        List<ScanFinding> findings = [];
        List<ScanRef> refs = [];
        List<string> notChecked = [.. walkNotChecked];
        List<string> channels = [];
        List<GroupTargets> targets = await ReadGroupsAsync(groups, findings, refs, notChecked, channels, ct).ConfigureAwait(false);

        HostRunResult run = HostRun.Evaluate(time, mirror, host, channels);
        if (run.Refused)
        {
            return Refuse(run.ErrorId, run.Messages);
        }

        DateOnly today = HostRun.Today(time);
        AddHostFindings(findings, notChecked, run);
        foreach (GroupTargets target in targets)
        {
            AddTfmFindings(findings, notChecked, target, run, today);
        }

        // One order everywhere: the document sorts its findings by key, and
        // the stderr lines walk the same sorted list, so a reader diffing the
        // console against the file sees the same sequence.
        findings.Sort(static (left, right) => string.CompareOrdinal(left.Key, right.Key));

        byte[] document = ScanDocument.Build(
            now,
            run.Platform.Root,
            ScanDocument.SourcesOf(mirror, now),
            refs,
            notChecked,
            findings);

        foreach (ScanFinding finding in findings)
        {
            await Console.Error.WriteLineAsync(
                $"{CheckReportWriter.ToolName}: {ShownText.Clean(finding.Key)}: {ShownText.Clean(finding.Message)}".AsMemory(), ct).ConfigureAwait(false);
        }

        string? refusal = await ScanDocumentFile.WriteAsync(output, document, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Refuse(GateErrors.Workspace, [refusal]);
        }

        return findings.Exists(static finding => finding.IsError)
            ? CheckExitCodes.Findings
            : CheckExitCodes.Clean;
    }

    // The groups' head resolutions (ReadGroupsAsync, through OrderedFanOut),
    // before the serial reads: the one
    // network read of each group (`RemoteHead`'s `git ls-remote --symref
    // origin HEAD`, 120s a call) is the wait of the whole scan, and run
    // one after the other it is the same wait however many groups sit
    // silent — 256 remotes that do not answer hold the scan ~8.5h
    // (#1047). So the resolutions run with a small bound,
    // `LsRemoteParallelism` calls at once, each still its own 120s and
    // its own https-only environment: the runner builds one process
    // environment per call (the fetch shape of `GitRunner.RunAsync`) and resolves git
    // stateless per call (`GitExecutable.ResolveTrusted`), so the calls share
    // nothing and need no lock. The answers land in the slots of their
    // groups, and the serial walk below reads them in the order the
    // walk found the groups — the document, its refs, its findings and
    // its not-checked lines come out in the very order the serial scan
    // wrote them, for every append to the run's lists stays serial.
    //
    // The bound of the parallel `git ls-remote` calls (#1047): eight at
    // a time. The read is network-bound — one git process, one short
    // https exchange — so eight concurrent calls cost a handful of
    // processes and connections, far under what the run already spends
    // on the reads around them, and stay well under the rate a forge
    // answers politely. Eight is the top of the range the review named
    // (4–8), taken for the wait: the worst case — every remote silent,
    // each call its full 120s — falls from ~8.5h (256 remotes, one
    // after the other) to ~64 minutes.
    private const int LsRemoteParallelism = 8;

    // Every group's head read: the remote heads first, `LsRemoteParallelism`
    // at once (OrderedFanOut, #1047), then the serial reads in the groups'
    // own order, so every append to the run's lists stays serial.
    private static async Task<List<GroupTargets>> ReadGroupsAsync(
        IReadOnlyList<RepositoryGroup> groups,
        List<ScanFinding> findings,
        List<ScanRef> refs,
        List<string> notChecked,
        List<string> channels,
        CancellationToken ct)
    {
        RemoteHeadResult[] heads = await OrderedFanOut.RunAsync(
            groups,
            LsRemoteParallelism,
            async (group, token) => await RemoteHead.ResolveAsync(group.Checkout, token).ConfigureAwait(false),
            ct).ConfigureAwait(false);
        List<GroupTargets> targets = [];
        for (int index = 0; index < groups.Count; index++)
        {
            GroupTargets? read = await ReadGroupAsync(groups[index], heads[index], findings, refs, notChecked, channels, ct).ConfigureAwait(false);
            if (read is not null)
            {
                targets.Add(read);
            }
        }

        return targets;
    }

    // One group's head read (R-063): the default branch's remote ref
    // resolved without a checkout (`RemoteHead`, asked before the
    // serial reads by `ReadGroupsAsync`), the commit and its tree
    // read at that ref (`HeadCommit` — a remote-tracking ref is a
    // revision git resolves locally), the settings of that tree and
    // its projects (SYV0022's inputs, exactly as `check` reads them).
    // Every refusal is one error finding under its id — the ref and
    // the commit under SYV-TFM with `-` for the project, the settings
    // under SY-SETTINGS, the head read's own SYV-TFM problems joined
    // into the one finding of a repository that refused — and the
    // answer for a refused group is null: nothing of it is compared,
    // nothing of it is skipped quietly. The group's channels join the
    // run's union as they are read, so the host comparison asks the
    // catalog for every channel the fleet targets. The ref that was
    // read joins the document's refs (R-063 as amended, PR #1020): the
    // local tracking ref, the object id it resolved to and the object
    // id the remote's own answer named — and a remote whose ref would
    // not resolve is in the refs too, with nothing known of it, so the
    // reader sees the remote that was not read. The remote's identity
    // is normalised (`RemoteIdentity`): no credential in it, one
    // spelling for one remote, in the key of the findings, in the
    // refs member and in the not-checked lines alike.
    private static async Task<GroupTargets?> ReadGroupAsync(
        RepositoryGroup group,
        RemoteHeadResult resolved,
        List<ScanFinding> findings,
        List<ScanRef> refs,
        List<string> notChecked,
        List<string> channels,
        CancellationToken ct)
    {
        string remote = RemoteIdentity.Normalize(group.Key);

        foreach (string line in resolved.NotCheckedLines)
        {
            notChecked.Add($"{remote}: {line}");
        }

        if (resolved.HasProblem)
        {
            refs.Add(new ScanRef(remote, Ref: null, LocalObjectId: null, RemoteObjectId: null));
            findings.Add(Refused(remote, GateErrors.Tfm, resolved.Problem!));
            return null;
        }

        string refName = resolved.Ref!;
        HeadCommitResult head = await HeadCommit.ReadAsync(group.Checkout, refName, ct).ConfigureAwait(false);
        refs.Add(new ScanRef(
            remote,
            refName,
            head.HasProblem ? null : head.Head!.CommitOid,
            resolved.RemoteObjectId));
        if (head.HasProblem)
        {
            findings.Add(Refused(remote, GateErrors.Tfm, head.Problem!));
            return null;
        }

        return await ReadTargetsAsync(remote, head.Head!, findings, channels, ct).ConfigureAwait(false);
    }

    // The targets of one head commit: the settings of the tree and its
    // projects (SYV0022's inputs, exactly as `check` reads them), the
    // frameworks they declare and the channels those target. Every
    // refusal is one error finding under its id, and the answer for a
    // repository that refused is null: nothing of it is compared,
    // nothing of it is skipped quietly.
    private static async Task<GroupTargets?> ReadTargetsAsync(
        string remote,
        HeadCommit head,
        List<ScanFinding> findings,
        List<string> channels,
        CancellationToken ct)
    {
        DepsSettingsLoad settings = await DepsSettings.LoadHeadAsync(head, ct).ConfigureAwait(false);
        if (settings.Problem is { } settingsProblem)
        {
            findings.Add(Refused(remote, DepsSettings.ProblemId, settingsProblem.Message));
            return null;
        }

        HeadProjectsResult projects = await HeadProjects
            .ReadAsync(head, settings.ExcludeProjects, ct)
            .ConfigureAwait(false);
        if (projects.HasProblems)
        {
            findings.Add(Refused(remote, GateErrors.Tfm, Join(projects.Problems)));
            return null;
        }

        IReadOnlyList<TfmInput> inputs = TfmPlatform.InputsOf(projects.Projects);
        IReadOnlyList<string> monikers = TfmRules.IllegalMonikerProblems(inputs);
        if (monikers.Count > 0)
        {
            findings.Add(Refused(remote, GateErrors.Tfm, Join(monikers)));
            return null;
        }

        foreach (string channel in TfmRules.ChannelsOf(inputs))
        {
            if (!channels.Contains(channel))
            {
                channels.Add(channel);
            }
        }

        return new GroupTargets(
            remote,
            inputs,
            projects.Excluded,
            projects.ExcludedWithheld,
            projects.Submodules);
    }

    // The host findings of the one comparison, keyed `host#<channel>#<kind>#<version>`
    // (R-063 as amended, PR #1020): the component each finding points at
    // names its channel, its kind and the version installed, and the
    // version is what makes the key unique — two components of one
    // channel, or two SDK feature bands, are two findings. The
    // structured fields (R-003) are the finding's own — installed and
    // latest version, the CVE ids, KEV, the clock start, the deadline,
    // the days left — carried into the document as the rules stated
    // them. The two host advisories are findings of their own (R-063 as
    // amended): the root line and the signal of a runtime-only install.
    // The components the comparison did not compare join the
    // document's not-checked lines (R-063 as amended): a prerelease
    // version and a framework the release metadata does not carry are
    // named there, each under the host's own prefix, so what the host
    // comparison did not judge is visible in the report.
    private static void AddHostFindings(List<ScanFinding> findings, List<string> notChecked, HostRunResult run)
    {
        IReadOnlyList<HostComponent> components = HostPlatform.Components(run.Platform!);
        foreach (HostFinding finding in run.Verdict!.Findings)
        {
            findings.Add(new ScanFinding(
                HostKey(finding, components),
                finding.RuleId,
                finding.IsError,
                finding.Message,
                finding.InstalledVersion,
                finding.LatestVersion,
                finding.Cves,
                finding.Kev,
                finding.ClockStart,
                finding.Deadline,
                finding.DaysLeft));
        }

        foreach (HostAdvisory advisory in HostPlatform.Advisories(run.Platform!))
        {
            findings.Add(new ScanFinding(advisory.Key, advisory.Kind, IsError: false, advisory.Message));
        }

        foreach (string line in run.Verdict.NotChecked)
        {
            notChecked.Add($"host: {line}");
        }
    }

    // One host finding's key: the channel, the kind and the version
    // installed of the component it points at, `host#<channel>#<kind>#<version>`.
    private static string HostKey(HostFinding finding, IReadOnlyList<HostComponent> components)
    {
        foreach (HostComponent component in components)
        {
            if (string.Equals(component.Path, finding.Path, StringComparison.Ordinal)
                && HostVersions.TryParse(component.Version, out Version version))
            {
                return $"host#{HostVersions.ChannelOf(version)}#{component.Kind}#{component.Version}";
            }
        }

        // A finding no component answers — a component the listing
        // carried and the rules compared, so this is the belt — is
        // keyed by its own path and its own rule, still one stable key.
        return $"host#?#{finding.RuleId}#{finding.Path}";
    }

    // One group's SYV0022 findings (R-062, R-063 as amended, PR #1020),
    // keyed `<repo remote>#<rule>#<project path>#<channel>`: the project
    // the finding is about and the channel the rules judged it for — the
    // finding carries both, so the key names the project the finding
    // belongs to and the channel it was judged for, and nothing is
    // looked up again: the place the finding points at is where the
    // moniker was written, which a shared `Directory.Build.props`
    // writes for several projects at once, so the place cannot name the
    // project (review r37 M1). The channel is what makes the key
    // unique: a project that targets two channels carries two
    // findings. The fields are derived from the same catalog the rules
    // judged by: the channel's end-of-support date — the clock start
    // and the deadline of an end-of-support finding are the date
    // itself — and the days left to it. The repository's not-checked
    // lines join the document's: the excluded projects, the submodules
    // and the channels the index does not list, in the report's own
    // wording, each named by the repository it belongs to.
    private static void AddTfmFindings(
        List<ScanFinding> findings,
        List<string> notChecked,
        GroupTargets target,
        HostRunResult run,
        DateOnly today)
    {
        IReadOnlyDictionary<string, HostChannel> channels = HostPlatform.Channels(run.Catalog!);
        TfmVerdict verdict = TfmRules.Evaluate(target.Inputs, channels, today);
        foreach (TfmFinding finding in verdict.Findings)
        {
            DateOnly? endOfSupport = channels.TryGetValue(finding.Channel, out HostChannel? released) ? released.EndOfSupport : null;
            findings.Add(new ScanFinding(
                $"{target.Key}#{finding.RuleId}#{ProjectOf(finding)}#{ChannelOf(finding)}",
                finding.RuleId,
                finding.IsError,
                finding.Message,
                ClockStart: endOfSupport,
                Deadline: endOfSupport,
                DaysLeft: endOfSupport is { } eos ? eos.DayNumber - today.DayNumber : null));
        }

        foreach (NotCheckedRule line in TfmPlatform.NotCheckedOf(verdict, target.Excluded, target.ExcludedWithheld, target.Submodules))
        {
            notChecked.Add($"{target.Key}: {line.Reason}");
        }
    }

    // The project a SYV0022 finding names, in the key's project slot:
    // the finding carries the project the rules judged it for, and `-`
    // for a finding that names none — the belt for a finding without a
    // project, keyed like every refusal.
    private static string ProjectOf(TfmFinding finding)
        => finding.ProjectPath.Length is 0 ? "-" : finding.ProjectPath;

    // The channel a SYV0022 finding was judged for, in the key's channel
    // slot: the finding carries it, and `-` for a finding that names
    // none — the belt for a finding without a channel, keyed like every
    // refusal.
    private static string ChannelOf(TfmFinding finding)
        => finding.Channel.Length is 0 ? "-" : finding.Channel;

    // One refusal of a repository's read as the document's error
    // finding: the group's key, the gate error's id in the rule slot,
    // `-` for the project (a refusal names its subject in its message;
    // the slot carries none of it).
    private static ScanFinding Refused(string key, string errorId, string message)
        => new($"{key}#{errorId}#-", errorId, IsError: true, message);

    // The one refusal line per problem, the stderr style of the other
    // commands' refusals; the run ends here, exit 2, no document.
    private static int Refuse(string errorId, IReadOnlyList<string> problems)
    {
        foreach (string problem in problems)
        {
            Console.Error.WriteLine($"{CheckReportWriter.ToolName}: {errorId}: {ShownText.Clean(problem)}");
        }

        return CheckExitCodes.ToolFailure;
    }

    // The problems of one refused read joined into one message, `; `
    // between them — a repository's refusal is one finding, and its
    // problems are its wording.
    private static string Join(IReadOnlyList<string> problems)
        => string.Join("; ", problems);

    // One group's head that was read whole: the group's key and the
    // target-framework inputs its projects declared — what the SYV0022
    // comparison reads after the host run answered the catalog — with
    // the paths the head read excluded, the flag that says more were
    // withheld past its own cap, and the submodules whose projects the
    // listing does not carry: the repository's not-checked lines (R-063
    // as amended, PR #1020).
    private sealed record GroupTargets(
        string Key,
        IReadOnlyList<TfmInput> Inputs,
        IReadOnlyList<string> Excluded,
        bool ExcludedWithheld,
        IReadOnlyList<string> Submodules);
}
