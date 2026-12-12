namespace Sy11a.Git.Rules;

// The signals of the globalconfigs of a change (case 0010 R-052, spec
// C-6): the keys whose severity the head raises, and the exemptions the
// head drops.
//
// The comparison is pure: it reads the texts of a globalconfig at the
// base and at the head and answers which keys the change makes
// stricter. The rule reads the two texts and hands them over.
internal static class GlobalConfigSignals
{
    // The signals of a globalconfig: the keys whose severity the head
    // raises, and the exemptions the head drops. A key the base does not
    // hold is a raise when the head gives it a warning or an error; a
    // key the head lowers is no signal, because a looser gate is a fix
    // (R-052). An exemption the head drops is a signal: the rule falls
    // back to the broader key, so the gate gets stricter.
    //
    // The set holds the keys the signals name, over all the configured
    // globalconfigs: a key an earlier file signalled is no signal here,
    // and the first file of the configured order names it (R-052).
    //
    // The bool that says every rule is at error comes from
    // `EveryRuleIsErrorAsync`.
    internal static IReadOnlyList<string> Compare(
        string? baseText,
        string? headText,
        HashSet<string> reported,
        bool everyRuleIsError)
    {
        // A globalconfig that is gone at the head is read as an empty
        // text: deleting it lifts the exemptions it held, and a lifted
        // exemption makes the gate stricter (R-052).
        IReadOnlyList<GateSignals.Severity> baseSeverities = GateSignals.Severities(baseText ?? string.Empty);
        IReadOnlyList<GateSignals.Severity> headSeverities = GateSignals.Severities(headText ?? string.Empty);

        List<string> signals = [];
        signals.AddRange(RaiseSignals(baseSeverities, headSeverities, reported));
        signals.AddRange(DropSignals(baseSeverities, headSeverities, reported, everyRuleIsError));
        return signals;
    }

    // The keys whose severity the head raises: a key the base does not
    // hold, or holds a severity the gate cannot rank, is a raise when
    // the head gives it a warning or an error; a key the base holds
    // with a lower severity is a raise too (R-052). The keys the
    // signals name are collected, so that no key is reported twice: a
    // key an earlier globalconfig signalled is no signal here, and the
    // first file of the configured order names it.
    private static IEnumerable<string> RaiseSignals(
        IReadOnlyList<GateSignals.Severity> baseSeverities,
        IReadOnlyList<GateSignals.Severity> headSeverities,
        HashSet<string> reported)
        => KeySignals(headSeverities, baseSeverities, reported, static (severity, baseValue) => RaiseSignal(severity, baseValue));

    // The exemptions the head drops: a key the base holds with a
    // severity below `warning`, or with no rank at all, and the head
    // holds with no rank or does not hold at all. The exemption is
    // lifted, so the rule falls back to the broader key, and the gate
    // gets stricter (R-052). A key the base holds with a warning or an
    // error is no signal, unless the rule falls back to a broader key
    // at `error` (see `DroppedStrictSetting`). A key the raise signals
    // named is no signal either: one key is one signal, over all the
    // configured globalconfigs, and the first file of the configured
    // order names it.
    //
    // A key the head holds with the value the base holds is no signal:
    // the setting is unchanged, and an edit elsewhere in the file must
    // not report it. The values are compared without regard to case and
    // after trimming, as Roslyn reads them.
    //
    // The bool that says every rule is at error comes from
    // `EveryRuleIsErrorAsync`.
    private static IEnumerable<string> DropSignals(
        IReadOnlyList<GateSignals.Severity> baseSeverities,
        IReadOnlyList<GateSignals.Severity> headSeverities,
        HashSet<string> reported,
        bool everyRuleIsError)
    {
        return KeySignals(
            baseSeverities,
            headSeverities,
            reported,
            (severity, headValue) => DropSignal(severity, headValue, everyRuleIsError));
    }

    // The signals of the keys of one list of severities, compared with
    // the keys of the other list: the walker walks the keys of the list
    // it is given, holds the values of the other list by key, and asks
    // the comparison for the signal of a key. A key the signals already
    // named is no signal here: one key is one signal, over all the
    // configured globalconfigs, and the first file of the configured
    // order names it (R-052).
    private static IEnumerable<string> KeySignals(
        IReadOnlyList<GateSignals.Severity> walked,
        IReadOnlyList<GateSignals.Severity> other,
        HashSet<string> reported,
        Func<GateSignals.Severity, string?, string?> signal)
    {
        Dictionary<string, string> otherValues = ValuesByKey(other);

        foreach (GateSignals.Severity severity in walked)
        {
            if (reported.Contains(severity.Key))
            {
                continue;
            }

            string? otherValue = otherValues.TryGetValue(severity.Key, out string? found) ? found : null;
            string? text = signal(severity, otherValue);
            if (text is null)
            {
                continue;
            }

            reported.Add(severity.Key);
            yield return text;
        }
    }

    // The signal of a raised severity of a globalconfig: the rank of the
    // head severity and the rank of the base severity say whether the
    // head raises it, and the message names the key (R-052, spec C-6).
    // A severity the head gives no rank is no signal.
    private static string? RaiseSignal(GateSignals.Severity severity, string? baseValue)
    {
        if (GateSignals.Rank(severity.Value) is not int headRank)
        {
            return null;
        }

        string name = GateSignals.NameOf(severity.Key);
        int? baseRank = baseValue is null ? null : GateSignals.Rank(baseValue);
        if (!GateSignals.IsRaise(baseRank, headRank))
        {
            return null;
        }

        if (baseRank is null)
        {
            // The base holds no rank, so the message names no base
            // severity.
            return $"raises {name} to {severity.Value}";
        }

        return $"raises {name} from {baseValue} to {severity.Value}";
    }

    // The signal of a dropped setting of a globalconfig: a key the base
    // holds with a severity below `warning`, or with no rank at all,
    // and the head holds with no rank or does not hold at all. The
    // exemption is lifted, so the rule falls back to the broader key,
    // and the gate gets stricter (R-052). A key the base holds with a
    // warning or an error is no signal: the head takes a stricter
    // setting away, and that is a fix, unless the rule falls back to
    // a broader key at `error` (see `DroppedStrictSetting`).
    //
    // The wording names the two ways the setting goes away. The head
    // still holds the key at a value with no rank (`none` to
    // `default`), and the setting is lifted to that value, so the
    // message is `lifts the {base} setting of {name} to {head value}`.
    // The head holds the key no more (or the file is gone at the head),
    // and the setting is dropped, so the message is `drops the {base}
    // setting of {name}` (#757).
    private static string? DropSignal(GateSignals.Severity severity, string? headValue, bool everyRuleIsError)
    {
        int? baseRank = GateSignals.Rank(severity.Value);
        string name = GateSignals.NameOf(severity.Key);

        if (baseRank is not null and >= GateSignals.WarningRank)
        {
            // The base holds a warning or an error: the setting is not
            // an exemption, and the head takes a stricter setting away.
            return DroppedStrictSetting(severity, baseRank.Value, headValue, everyRuleIsError);
        }

        if (headValue is null)
        {
            // The head holds the key no more: the setting is dropped,
            // and the rule falls back to the broader key.
            return $"drops the {severity.Value} setting of {name}";
        }

        // The head holds the key with the value the base holds: the
        // setting is unchanged, and it is no signal.
        if (string.Equals(headValue.Trim(), severity.Value.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (GateSignals.Rank(headValue) is not null)
        {
            // The head holds the key with a severity the gate can
            // rank: the exemption is still there, or the head holds
            // a stricter setting, and that is a raise.
            return null;
        }

        // The head holds the key at a value with no rank: the setting
        // is lifted to that value, and the rule falls back to the
        // broader key.
        return $"lifts the {severity.Value} setting of {name} to {headValue}";
    }

    // The signal of a setting the head drops that the base holds at a
    // warning or an error: the head takes a stricter setting away, and
    // that is a fix. That is not always true: a key at `warning` that
    // the head drops falls back to the broader key, and a broader key
    // at `error` makes the rule stricter than the `warning` it ran at.
    // The broader key the gate can resolve here is the key of every
    // rule, `dotnet_analyzer_diagnostic.severity`, so a key at
    // `warning` that the head drops is a signal when the head holds
    // that key at `error`: the message is `drops the {base} setting of
    // {name} under error` (#757). Whether every rule is at error is
    // the bool that decides this. It is determined over the globalconfigs
    // the head and the base configure, including the base-configured
    // globalconfigs still in the head tree, so the broader key may come
    // from another file than the one that holds the dropped key (R-052).
    //
    // A category key cannot be resolved without the catalog: the
    // catalog does not say which rules a category holds, and the rule
    // reads it for the rules the head adds, not for the categories of
    // a globalconfig. A category key at `warning` that the head drops
    // under a category key at `error` is therefore no signal.
    private static string? DroppedStrictSetting(
        GateSignals.Severity severity,
        int baseRank,
        string? headValue,
        bool everyRuleIsError)
    {
        if (headValue is not null)
        {
            // The head still holds the key: the setting is not
            // dropped, and a raise names it when it is stricter.
            return null;
        }

        if (baseRank != GateSignals.WarningRank)
        {
            // The base holds an error: the rule runs at the broader
            // key now, and that is not stricter than an error.
            return null;
        }

        if (!everyRuleIsError)
        {
            // The broader key is not at `error`: the rule does not run
            // stricter than the `warning` it ran at.
            return null;
        }

        return $"drops the {severity.Value} setting of {GateSignals.NameOf(severity.Key)} under error";
    }

    // The values of the severities by key: the keys are compared without
    // regard to case, and a later value overwrites an earlier one, as
    // Roslyn reads the settings.
    private static Dictionary<string, string> ValuesByKey(IReadOnlyList<GateSignals.Severity> severities)
    {
        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (GateSignals.Severity severity in severities)
        {
            values[severity.Key] = severity.Value;
        }

        return values;
    }
}
