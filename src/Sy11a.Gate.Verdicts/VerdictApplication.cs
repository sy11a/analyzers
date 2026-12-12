namespace Sy11a.Gate.Verdicts;

// The shared verdict-application matcher (case 0006 R-080 to R-082,
// plan Decision 2): both profile tools (lint, arch) own the same
// shapes - a failing list, a per-item symbol key resolver, a per-item
// rule-id accessor, and the head's verdict-check results - so the
// shared part lives here in `Sy11a.Gate.Verdicts` (no
// `Sy11a.Gate.Workspace` types cross the boundary). The lint and
// arch `ApplyVerdicts` methods map the matcher's result into their
// own `ProfileAcceptedFinding` / `ProfileFinding with { Symbol,
// BodyHash }` / `ProfileExpiredVerdict` shapes.
//
// The matcher does not know what `T` is: a finding, a
// `(Finding, ProfileFinding)` tuple, or any other failing-list
// element the caller passes in.
public static class VerdictApplication
{
    // Walk `failing` in order. For each item:
    //   - `keyOf(item)` returns `null`: the item is still failing
    //     with no key (a non-`.cs` file, a symbol the workspace could
    //     not resolve). The caller's mapper leaves `Symbol`/`BodyHash`
    //     unset.
    //   - `keyOf(item)` returns a key: `VerdictCheck.Covers` is asked
    //     with `ruleOf(item)`. A match moves the item into `Accepted`
    //     with that verdict entry; an unmatched key keeps the item
    //     failing with the key attached (the caller's mapper writes
    //     `Symbol` and `BodyHash` from it so the operator can copy
    //     them into `verdicts.proposed.yaml`).
    //
    // `Expired` collects every entry in `results` whose state is not
    // `Valid`, in `results` order. An entry whose rule `warnsInProfileMode`
    // names is always listed, whatever its state, as `WarnsInProfileMode`:
    // the findings of such a rule never fail, so the verdict accepts nothing
    // and must not go stale unseen (#512 item 4). The caller maps each entry to one
    // `ProfileExpiredVerdict` using the same `gone` / `changed` text
    // (`VerdictText.State`) and the same `yyyy-MM-dd` format
    // (`VerdictText.Approved`) the lint passes already use, so a run
    // from either tool produces the same report sections byte-for-
    // byte for the same operator verdict entries.
    public static VerdictApplicationResult<T> Apply<T>(
        IReadOnlyList<T> failing,
        Func<T, SymbolKey?> keyOf,
        Func<T, string> ruleOf,
        IReadOnlyList<VerdictCheckResult> results,
        Func<string, bool>? warnsInProfileMode = null)
    {
        ArgumentNullException.ThrowIfNull(failing);
        ArgumentNullException.ThrowIfNull(keyOf);
        ArgumentNullException.ThrowIfNull(ruleOf);
        ArgumentNullException.ThrowIfNull(results);

        List<AcceptedItem<T>> accepted = [];
        List<FailingItem<T>> stillFailing = [with(failing.Count)];
        foreach (T item in failing)
        {
            SymbolKey? key = keyOf(item);
            if (key is not null)
            {
                VerdictEntry? matched = VerdictCheck.Covers(results, ruleOf(item), key);
                if (matched is not null)
                {
                    accepted.Add(new AcceptedItem<T>(item, matched));
                    continue;
                }

                stillFailing.Add(new FailingItem<T>(item, key));
                continue;
            }

            stillFailing.Add(new FailingItem<T>(item, Key: null));
        }

        List<VerdictCheckResult> expired = [];
        foreach (VerdictCheckResult result in results)
        {
            if (warnsInProfileMode?.Invoke(result.Entry.Rule) is true)
            {
                expired.Add(result with { State = VerdictState.WarnsInProfileMode });
                continue;
            }

            if (result.State is not VerdictState.Valid)
            {
                expired.Add(result);
            }
        }

        return new VerdictApplicationResult<T>(accepted, stillFailing, expired);
    }
}
