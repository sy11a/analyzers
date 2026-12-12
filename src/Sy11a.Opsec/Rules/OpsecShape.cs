using System.Text.RegularExpressions;

namespace Sy11a.Opsec.Rules;

// One shape of the gate's shipped rule file (case 0013 R-020): the id a finding names
// ("github-classic"), the rule it serves (SYO0002 or SYO0003), the human kind of the
// finding's message ("GitHub token"), the candidate pattern compiled with
// NonBacktracking | CultureInvariant, and the one-line description of the family. The
// `hyphenJoinsWord` flag (R-021, amended 2026-11-17) says a hyphen directly before a
// match is part of the word, not a boundary - the sk shape alone carries it true; every
// other shape keeps a hyphen a boundary, and only SYO0002 shapes read the flag.
internal sealed record OpsecShape(string Id, string Rule, string Kind, Regex Pattern, string Description, bool HyphenJoinsWord);
