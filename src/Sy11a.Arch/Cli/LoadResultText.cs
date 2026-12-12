using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The string checks of the load result (#1369 S2b, plan section 1.3).
//
// A name (project, assembly, generator, hint, alias, folder, option) and a
// path must hold no NUL, no C0/C1 control character, no line or paragraph
// separator and no format character (the bidi overrides among them): such
// text is refused as SY-LOAD and quoted through ShownText.Neutralise. The
// character rule is ShownText.Clean's - it replaces exactly those
// characters - so a text is clean when Clean leaves it as it is. A clean
// name stays raw, because the manifest matches project names and paths.
//
// Display-only text (a diagnostic message, the child's failure reason, an
// evaluation error) is not refused for its characters: it is neutralised
// here, at the boundary, once. A length past its bound is SY-SANDBOX.
internal static class LoadResultText
{
    public static string Name(string? value, string what)
    {
        string text = Bounded(value, what, LoadResultBounds.MaxNameLength);
        if (text.Length is 0)
        {
            throw LoadResultRefusedException.Sandbox($"{what} is empty");
        }

        RequireClean(text, what);
        return text;
    }

    // A text that must hold none of the refused characters (a name, a path).
    public static void RequireClean(string text, string what) => RequireClean(text, text, what);

    public static string? OptionalName(string? value, string what)
        => value is null ? null : Name(value, what);

    // An evaluated property value: multi-line values are honest (a property
    // written over several lines of XML), so TAB, CR and LF are allowed; any
    // other control, format or separator character is refused.
    public static string PropertyValue(string? value, string what)
    {
        string text = Bounded(value, what, LoadResultBounds.MaxPropertyValueLength);
        RequireClean(text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '), text, what);
        return text;
    }

    public static string Shown(string? value, string what)
        => ShownText.Neutralise(Bounded(value, what, LoadResultBounds.MaxMessageLength));

    public static string? OptionalShown(string? value, string what)
        => value is null ? null : Shown(value, what);

    public static string Count(int count)
        => count.ToString(CultureInfo.InvariantCulture);

    // A list is present and within its bound; a null list (JSON null where the
    // schema has an array) is refused like any other malformed member.
    public static IReadOnlyList<T> List<T>(IReadOnlyList<T>? list, string what, int max)
    {
        IReadOnlyList<T> present = Present(list, what);
        AtMost(present.Count, max, what, "entries");
        return present;
    }

    // A map is present and within its bound, like a list.
    public static IReadOnlyDictionary<TKey, TValue> Map<TKey, TValue>(IReadOnlyDictionary<TKey, TValue>? map, string what, int max)
    {
        IReadOnlyDictionary<TKey, TValue> present = Present(map, what);
        AtMost(present.Count, max, what, "entries");
        return present;
    }

    // Every entry of a bounded list, each present (a JSON null in the array
    // is refused) and checked by `check`, in order.
    public static List<TOut> Each<TIn, TOut>(IReadOnlyList<TIn>? list, string listWhat, int max, string entryWhat, Func<TIn, TOut> check)
        where TIn : class
    {
        List<TOut> checkedEntries = [];
        foreach (TIn entry in List(list, listWhat, max))
        {
            checkedEntries.Add(check(entry ?? throw LoadResultRefusedException.Sandbox($"{entryWhat} is missing")));
        }

        return checkedEntries;
    }

    // Every entry of a bounded map, checked by `check` into the entry of a
    // new ordinal map, in order.
    public static Dictionary<string, TOut> EachEntry<TIn, TOut>(IReadOnlyDictionary<string, TIn>? map, string what, int max, Func<KeyValuePair<string, TIn>, KeyValuePair<string, TOut>> check)
    {
        Dictionary<string, TOut> checkedEntries = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TIn> entry in Map(map, what, max))
        {
            KeyValuePair<string, TOut> checkedEntry = check(entry);
            checkedEntries[checkedEntry.Key] = checkedEntry.Value;
        }

        return checkedEntries;
    }

    private static string Bounded(string? value, string what, int max)
    {
        string present = Present(value, what);
        AtMost(present.Length, max, what, "chars");
        return present;
    }

    private static T Present<T>(T? value, string what)
        where T : class
        => value ?? throw LoadResultRefusedException.Sandbox($"{what} is missing");

    private static void AtMost(int count, int max, string what, string unit)
    {
        if (count <= max)
        {
            return;
        }

        throw LoadResultRefusedException.Sandbox($"{what} has {Count(count)} {unit}, more than the bound of {Count(max)}");
    }

    private static void RequireClean(string probe, string original, string what)
    {
        if (string.Equals(ShownText.Clean(probe), probe, StringComparison.Ordinal))
        {
            return;
        }

        throw LoadResultRefusedException.Load($"{what} holds a control, format or separator character: {ShownText.Neutralise(original)}");
    }
}
