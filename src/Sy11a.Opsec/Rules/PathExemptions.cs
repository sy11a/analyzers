using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Opsec.Rules;

// The allowPaths entries at work (case 0013 R-032): the question of the rule iteration
// seam - a rule asks "is this path exempt for my id?" - and the record of what each entry
// exempted, for the header the run prints. An entry exempts the paths its glob matches
// from the rules it lists and from nothing else; a rule nobody lists - SYO0001, which the
// settings can never list (decision 0015) - always runs on every file.
internal sealed class PathExemptions(IReadOnlyList<SettingAllowPath> entries)
{
    // The run without a settings file, or with an empty list: every rule runs on every
    // file, and the header prints no entry.
    public static PathExemptions None { get; } = new([]);

    // One entry at work: the glob as the file wrote it, the rule ids it names, the reason
    // a reviewer reads, and the scanned paths it exempted, in the order the scan read
    // them - the listing of the header (R-032).
    internal sealed record Entry(string Path, IReadOnlyList<string> Rules, string Reason)
    {
        private readonly List<string> _exempted = [];

        public IReadOnlyList<string> Exempted => _exempted;

        // Whether the entry's glob names the path: the house matcher of the settings
        // globs (Sy11a.Gate.PathGlob), whole-path and repository-relative.
        public bool Covers(string path) => PathGlob.IsMatch(Path, path);

        // The path the scan exempted, kept once however many of the entry's rules
        // exempted it: the header lists the files an entry covered (R-032), not its
        // rules again.
        internal void Note(string path)
        {
            if (_exempted.Contains(path))
            {
                return;
            }

            _exempted.Add(path);
        }
    }

    public IReadOnlyList<Entry> Entries { get; } = [.. entries.Select(static entry => new Entry(entry.Path, entry.Rules, entry.Reason))];

    // The question of the rule iteration seam (R-032): whether any entry exempts this
    // path from the rule id. SYO0001 never reaches this question through the settings, for
    // no entry may name it (R-031, decision 0015).
    public bool IsExempt(string path, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(ruleId);

        foreach (Entry entry in Entries)
        {
            if (Names(entry, ruleId) && entry.Covers(path))
            {
                return true;
            }
        }

        return false;
    }

    // The path the scan exempted from the rule id: every entry that caused the exemption
    // keeps the path - once per entry, however many of its rules exempted the file - so
    // the header of the run says what each entry did (R-032).
    public void Note(string path, string ruleId)
    {
        foreach (Entry entry in Entries)
        {
            if (Names(entry, ruleId) && entry.Covers(path))
            {
                entry.Note(path);
            }
        }
    }

    private static bool Names(Entry entry, string ruleId)
        => entry.Rules.Contains(ruleId, StringComparer.Ordinal);
}
