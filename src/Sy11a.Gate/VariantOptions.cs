using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Sy11a.Gate;

// Reader for the package policy's `variant-options.json` (0006 R-033):
// the globalconfig option keys and values that pick one variant of a
// family (for example `var-vs-explicit`/`var`). A variant may also
// carry a twin rule's `dotnet_diagnostic.<id>.severity` key at
// `warning`: the rule that enforces that variant and that the house
// policy sets to `none` (IDE0007 for `var`), so the variant swaps
// which twin is enforced instead of dropping enforcement. The file is
// an object sorted by family, then variant, then key (all ordinal);
// `Parse` holds that contract by rejecting anything not strictly
// increasing at each level, so the lookup finds the one entry the
// writer put there.
public sealed class VariantOptions
{
    private const string EmbeddedResourceName = "Sy11a.Gate.variant-options.json";

    // Parsed once, on first use, from the bytes embedded at build time;
    // the once-only guarantee (`ExecutionAndPublication`) is the helper's.
    private static readonly Lazy<VariantOptions> _embedded = EmbeddedPolicyFile.Singleton(EmbeddedResourceName, static json => Parse(json));

    // The inner dicts hold `List<KeyValuePair>` (concrete) for ergonomic
    // insertion during parse; the public `Families` wraps them as the
    // IReadOnly shape the spec names, so callers cannot mutate them by
    // accident. The wrapping happens once in the constructor.
    private readonly Dictionary<string, Dictionary<string, List<KeyValuePair<string, string>>>> _families;

    private VariantOptions(
        Dictionary<string, Dictionary<string, List<KeyValuePair<string, string>>>> families,
        IReadOnlyList<string> allKeys)
    {
        _families = families;
        Families = WrapFamilies(families);
        AllKeys = allKeys;
    }

    // Every family, in file order (the same ordinal order `Parse`
    // enforces); each family maps one variant to its option pairs.
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>> Families { get; }

    // Every key the policy file knows, distinct and in ordinal order:
    // the option keys and any twin rule's `dotnet_diagnostic.<id>.severity`
    // key. Only tests read it.
    public IReadOnlyList<string> AllKeys { get; }

    // The policy file shipped inside this assembly (0006 R-033).
    public static VariantOptions Embedded => _embedded.Value;

    public static VariantOptions Parse(string json)
    {
        return EmbeddedPolicyFile.Parse(
            json,
            "variant-options.json",
            JsonValueKind.Object,
            "Variant options JSON root must be an object.",
            static root =>
            {
                Dictionary<string, Dictionary<string, List<KeyValuePair<string, string>>>> families = [with(StringComparer.Ordinal)];
                SortedSet<string> allKeys = [with(StringComparer.Ordinal)];
                ReadSortedLevel(
                    root,
                    "family",
                    static (familyIndex, _) => "Family " + familyIndex.ToString(CultureInfo.InvariantCulture) + " ",
                    " (ordinal), so the file order is a stable index.",
                    (familyIndex, family, familyProperty) => families.Add(family, ParseFamily(familyIndex, family, familyProperty.Value, allKeys)));
                return new VariantOptions(families, [.. allKeys]);
            });
    }

    public bool TryGet(string family, string variant, [NotNullWhen(true)] out IReadOnlyList<KeyValuePair<string, string>>? options)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(variant);
        if (_families.TryGetValue(family, out Dictionary<string, List<KeyValuePair<string, string>>>? variants)
            && variants.TryGetValue(variant, out List<KeyValuePair<string, string>>? found))
        {
            options = found;
            return true;
        }

        options = null;
        return false;
    }

    private static Dictionary<string, List<KeyValuePair<string, string>>> ParseFamily(
        int familyIndex,
        string family,
        JsonElement value,
        SortedSet<string> allKeys)
    {
        if (value.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidDataException(DescribeFamily(familyIndex, family) + ": family must be a JSON object.");
        }

        Dictionary<string, List<KeyValuePair<string, string>>> variants = [with(StringComparer.Ordinal)];
        ReadSortedLevel(
            value,
            "variant",
            (variantIndex, _) => DescribeFamily(familyIndex, family) + ", variant " + variantIndex.ToString(CultureInfo.InvariantCulture) + " ",
            " (ordinal).",
            (_, variant, variantProperty) => variants.Add(variant, ParseVariant(familyIndex, family, variant, variantProperty.Value, allKeys)));

        if (variants.Count is 0)
        {
            throw new InvalidDataException(DescribeFamily(familyIndex, family) + ": family must have at least one variant.");
        }

        return variants;
    }

    private static List<KeyValuePair<string, string>> ParseVariant(
        int familyIndex,
        string family,
        string variant,
        JsonElement value,
        SortedSet<string> allKeys)
    {
        if (value.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidDataException(
                DescribeFamily(familyIndex, family)
                + ", variant '" + variant + "': variant must be a JSON object.");
        }

        List<KeyValuePair<string, string>> options = [];
        string? previousKey = null;
        int keyIndex = 0;
        foreach (JsonProperty option in value.EnumerateObject())
        {
            string key = RequireNonEmptyName(keyIndex, "option key", option.Name);
            RequireSortedAfter(
                previousKey,
                key,
                DescribeFamily(familyIndex, family) + ", variant '" + variant + "', key " + keyIndex.ToString(CultureInfo.InvariantCulture) + " ");

            if (option.Value.ValueKind is not JsonValueKind.String)
            {
                throw new InvalidDataException(
                    DescribeFamily(familyIndex, family)
                    + ", variant '" + variant + "', key '" + key + "': value must be a JSON string.");
            }

            // `GetString` on a `String`-kind element is never null; the
            // `!` only satisfies the compiler.
            string text = option.Value.GetString()!;
            options.Add(new KeyValuePair<string, string>(key, text));
            _ = allKeys.Add(key);
            previousKey = key;
            keyIndex++;
        }

        if (options.Count is 0)
        {
            throw new InvalidDataException(
                DescribeFamily(familyIndex, family)
                + ", variant '" + variant + "': variant must have at least one option.");
        }

        return options;
    }

    // One sorted level of the file (family, variant): the level's
    // properties in file order, each name non-empty and sorting strictly
    // after the previous one (ordinal). `read` carries the level's own
    // body; `describe` names the position an error reports and `suffix`
    // closes the sort refusal, so every level keeps the byte-identical
    // messages it pinned. (The key level walks inline: its body — the
    // value shape check and the twin-rule key collection — is the bulk of
    // the loop, not the walk.)
    private static void ReadSortedLevel(
        JsonElement level,
        string label,
        Func<int, string, string> describe,
        string suffix,
        Action<int, string, JsonProperty> read)
    {
        string? previous = null;
        int index = 0;
        foreach (JsonProperty property in level.EnumerateObject())
        {
            string name = RequireNonEmptyName(index, label, property.Name);
            RequireSortedAfter(previous, name, describe(index, name), suffix);
            read(index, name, property);
            previous = name;
            index++;
        }
    }

    // Names the family by its index and key, so an error names what is
    // wrong and where it is. Invariant for the index: parse errors
    // surface on machines with arbitrary locales and must stay greppable
    // across them.
    private static string DescribeFamily(int familyIndex, string family)
        => "Family " + familyIndex.ToString(CultureInfo.InvariantCulture) + " ('" + family + "')";

    private static string RequireNonEmptyName(int index, string label, string name)
    {
        if (name.Length is 0)
        {
            throw new InvalidDataException(
                label + " at index " + index.ToString(CultureInfo.InvariantCulture) + ": must be a non-empty string.");
        }

        return name;
    }

    // The internal families store concrete types for ergonomic
    // insertion during parse; the public surface is the spec's IReadOnly
    // shape, wrapped once here so callers cannot mutate it.
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>> WrapFamilies(
        Dictionary<string, Dictionary<string, List<KeyValuePair<string, string>>>> families)
    {
        Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>> outer = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, Dictionary<string, List<KeyValuePair<string, string>>>> family in families)
        {
            Dictionary<string, IReadOnlyList<KeyValuePair<string, string>>> inner = [with(StringComparer.Ordinal)];
            foreach (KeyValuePair<string, List<KeyValuePair<string, string>>> variant in family.Value)
            {
                inner.Add(variant.Key, variant.Value);
            }

            outer.Add(family.Key, new ReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>(inner));
        }

        return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>>(outer);
    }

    // One strictly-after check used at the family, variant and key level:
    // the prefix (`describe`) and suffix are passed by the caller so the
    // three messages stay byte-identical with what they were before.
    private static void RequireSortedAfter(string? previous, string name, string describe, string suffix = " (ordinal).")
    {
        if (previous is null || string.CompareOrdinal(previous, name) < 0)
        {
            return;
        }

        throw new InvalidDataException(
            describe + " ('" + name + "'): must sort strictly after '" + previous + "'" + suffix);
    }
}