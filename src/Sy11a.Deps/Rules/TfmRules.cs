using System.Globalization;

namespace Sy11a.Deps.Rules;

// The target-framework comparison itself (case 0011 R-062): the
// projects' target frameworks against the same release metadata the
// host rules read. SYV0022 fires when a project targets a channel
// past its end-of-support date, and lists it as an advisory signal
// with the days left inside the same 90-day window SYV0021 keeps
// (plan ruling "End-of-support advisories"). The rule id lives here
// — one id, one home — so the rule table quotes it. Every date but
// `today` comes from the metadata, so the comparison stays a pure
// function of its inputs (plan ruling "The clock in tests").
internal static class TfmRules
{
    // The id of the targets-a-framework-past-end-of-support rule.
    public const string EndOfSupportId = "SYV0022";

    // A repository value carried into a message, cut to at most this
    // many characters, ellipsis included, so one hostile value cannot
    // swamp the report; cleaning control characters stays with the
    // CLI caller.
    private const int MaxQuotedLength = 200;

    // The cap of the not-checked list (review 1.4, item 7): a hostile
    // tree of many projects, each declaring many monikers, would else
    // write one line per moniker into the report — millions of
    // properties. The log holds at most this many lines; whatever
    // arrives past the cap is one closing line that counts it.
    private const int MaxNotChecked = 100;

    // The cap of the illegal-moniker problems (review 1.4, item 6):
    // the same hostile tree would else write one problem per illegal
    // moniker into the refusal. The list holds at most this many
    // problems, then one closing line that counts the rest — the
    // not-checked log's cap on the refusal's own list.
    private const int MaxIllegalMonikers = 100;

    // The verdict over every project's target frameworks, in input
    // order. The channel copy is the point (as `HostRules` freezes
    // its own): a channel key held with another comparer must not
    // answer the lookup the rules make ordinally.
    public static TfmVerdict Evaluate(
        IReadOnlyList<TfmInput> targets,
        IReadOnlyDictionary<string, HostChannel> channels,
        DateOnly today)
    {
        IReadOnlyDictionary<string, HostChannel> ordinal =
            new Dictionary<string, HostChannel>(channels, StringComparer.Ordinal);
        List<TfmFinding> findings = [];
        CappedLog notChecked = new(MaxNotChecked, "not checked");
        HashSet<(string Project, string Channel)> judged = [];
        foreach (TfmInput target in targets)
        {
            EvaluateTarget(target, ordinal, today, findings, notChecked, judged);
        }

        return new TfmVerdict(findings, notChecked.ToList());
    }

    // The distinct channels the inputs target, in first-seen order:
    // what the caller loads from the mirror before it evaluates —
    // one channel, however many projects target it.
    public static IReadOnlyList<string> ChannelsOf(IReadOnlyList<TfmInput> targets)
    {
        List<string> channels = [];
        foreach (TfmInput target in targets)
        {
            if (TfmChannels.ChannelOf(target.Moniker).Channel is { } channel && !channels.Contains(channel))
            {
                channels.Add(channel);
            }
        }

        return channels;
    }

    // The illegal monikers of the head, one problem each (review
    // 1.4, item 3): a moniker outside the legal grammar is a problem
    // of the head read — SYV-TFM, exit 2, through the same refusals
    // the head's projects report by — not a not-checked line, for
    // the plan allows not-checked only for a channel the index does
    // not list. The caller refuses the whole run on the first of
    // them, before the mirror or the platform is asked. The problems
    // are capped (review 1.4, item 6): at most `MaxIllegalMonikers`
    // lines, then one closing line that counts the rest, like the
    // not-checked log.
    public static IReadOnlyList<string> IllegalMonikerProblems(IReadOnlyList<TfmInput> targets)
    {
        CappedLog problems = new(MaxIllegalMonikers, "illegal monikers");
        foreach (TfmInput target in targets)
        {
            if (!TfmChannels.ChannelOf(target.Moniker).Recognised)
            {
                problems.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{target.ProjectPath}: '{Quoted(target.Moniker)}' at {target.File}:{target.Line} is not a legal target framework moniker"));
            }
        }

        return problems.ToList();
    }

    // One target framework, the guards first (R-062): a channel the
    // mirror does not carry is named in `NotChecked` — the mirror
    // may be older than the framework the project moved to. A
    // moniker outside the legal grammar never comes this far: the
    // caller refuses it as SYV-TFM before the rules run
    // (`IllegalMonikerProblems`), so the branch below is the belt
    // that keeps an unvalidated moniker named rather than silent.
    // `netstandard*` and the .NET Framework pass in silence: they
    // target no channel this gate dates. Every verdict and every
    // `NotChecked` line is once per project and channel — a
    // multi-targeted project answers for each channel it targets,
    // and two monikers of one channel (`net8.0` and `net8.0-windows`)
    // answer once, at the first of them.
    private static void EvaluateTarget(
        TfmInput target,
        IReadOnlyDictionary<string, HostChannel> channels,
        DateOnly today,
        List<TfmFinding> findings,
        CappedLog notChecked,
        HashSet<(string Project, string Channel)> judged)
    {
        TfmChannel read = TfmChannels.ChannelOf(target.Moniker);
        if (!read.Recognised)
        {
            notChecked.Add($"{target.ProjectPath}: {target.Moniker}: not a target framework the gate knows");
            return;
        }

        if (read.Channel is not { } channel)
        {
            return;
        }

        if (!judged.Add((target.ProjectPath, channel)))
        {
            return;
        }

        if (!channels.TryGetValue(channel, out HostChannel? released))
        {
            notChecked.Add(
                $"{target.ProjectPath}: {target.Moniker}: channel {channel} is not in the mirror's release index (the mirror may be older than the framework)");
            return;
        }

        EndOfSupport(target, channel, released, today, findings);
    }

    // SYV0022 (R-062): the channel's end-of-support date, windowed
    // and worded as SYV0021 windows and words its own — through
    // `SupportWindow`, the one window and the one wording both rules
    // share. The finding points at the file and line where the value
    // is written, and carries the project it is about and the channel
    // it judged: the place is where the moniker was written, which a
    // shared `Directory.Build.props` writes for several projects at
    // once, so the place cannot name the project (review r37 M1).
    private static void EndOfSupport(
        TfmInput target, string channel, HostChannel released, DateOnly today, List<TfmFinding> findings)
    {
        if (SupportWindow.Of(released.EndOfSupport, today) is not { } signal)
        {
            return;
        }

        findings.Add(new TfmFinding(
            EndOfSupportId,
            IsError: signal.Past,
            target.File,
            target.Line,
            SupportWindow.Message($"{target.ProjectPath} targets {target.Moniker}: channel {channel}", signal),
            target.ProjectPath,
            channel));
    }

    // A repository value carried into a message: whole when it fits
    // the cap, else cut one character short of it with a trailing
    // ellipsis — a moniker alone in the line, cut short so one
    // hostile value cannot swamp it; the CLI cleans the composed
    // line without cutting it. The rules keep their own quoting, for
    // the Inputs' `RepositoryText` must not reach them.
    private static string Quoted(string value)
    {
        if (value.Length <= MaxQuotedLength)
        {
            return value;
        }

        int cut = MaxQuotedLength - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut] + "…";
    }

    // One capped list of lines (review 1.4, items 6 and 7): the log
    // holds at most `max` lines — the count is taken as the lines
    // arrive, so a tree of many monikers costs the count and not the
    // lines — and whatever arrives past the cap is one closing line
    // that counts it.
    private sealed class CappedLog(int max, string moreWhat)
    {
        private readonly List<string> _lines = [];

        private int _withheld;

        public void Add(string line)
        {
            if (_lines.Count < max)
            {
                _lines.Add(line);
            }
            else
            {
                _withheld++;
            }
        }

        public IReadOnlyList<string> ToList()
        {
            return _withheld > 0
                ? [.. _lines, string.Create(CultureInfo.InvariantCulture, $"and {_withheld} more {moreWhat}")]
                : _lines;
        }
    }
}
