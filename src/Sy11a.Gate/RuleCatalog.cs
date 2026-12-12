using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Sy11a.Gate;

public sealed class RuleCatalog
{
    private const string ErrorSeverity = "error";

    private static readonly JsonSerializerOptions _readerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly Dictionary<string, CatalogRule> _rules;

    // Case-insensitive mirror of `_rules` for `TryGetGatedIdIgnoreCase`.
    // The compiler matches diagnostic IDs in `#pragma warning disable` and
    // `SuppressMessage` case-insensitively (`ca2000` is the same diagnostic
    // as `CA2000`), but not all catalog IDs are upper-case
    // (`IDE0005_gen`, `RCS1002FadeOut`). Building this once with
    // `StringComparer.OrdinalIgnoreCase` lets the scan look them up without
    // upper-casing the caller's ID (which would miss the catalog's own
    // spelling). R-083.
    private readonly Dictionary<string, CatalogRule> _rulesIgnoreCase;

    private RuleCatalog(IReadOnlyDictionary<string, CatalogRule> rules)
    {
        _rules = new Dictionary<string, CatalogRule>(rules, StringComparer.Ordinal);

        // Built with a loop and `TryAdd`, not the
        // `Dictionary<TKey,TValue>(IEnumerable, IEqualityComparer)` ctor
        // used by `_rules`, because that ctor throws on a duplicate
        // key under the supplied comparer and two catalog IDs that
        // differ only in case (e.g. `ca2000` from one analyzer and
        // `CA2000` from another) are duplicates under
        // `StringComparer.OrdinalIgnoreCase`. Today every analyzer ships
        // its IDs in a single casing, so such collisions do not exist;
        // an analyzer update could add one, and a throwing constructor
        // would crash every subsequent lint run on this assembly.
        // On a case-only collision the entry that is gated wins: if
        // either form is gated the ID must stay gated (failing closed;
        // silently dropping a gate because a non-gated near-duplicate
        // was loaded last would let an unsafe rule escape the gate).
        _rulesIgnoreCase = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, CatalogRule> kvp in rules)
        {
            if (_rulesIgnoreCase.TryAdd(kvp.Key, kvp.Value))
            {
                continue;
            }

            // `TryAdd` returning false means an entry with the
            // case-insensitive key already exists. Replace it only when
            // the stored entry is not gated and the incoming one is,
            // so the gated form always wins. When both are gated (or
            // neither is) the first entry is kept; either choice is
            // equivalent for the gate, and a stable stored key avoids
            // churning the dictionary on later lookups.
            if (_rulesIgnoreCase.TryGetValue(kvp.Key, out CatalogRule? stored)
                && !stored.Gated
                && kvp.Value.Gated)
            {
                _rulesIgnoreCase[kvp.Key] = kvp.Value;
            }
        }
    }

    public static RuleCatalog Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        EmbeddedRuleFile? file;
        try
        {
            file = JsonSerializer.Deserialize<EmbeddedRuleFile>(json, _readerOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("Rule catalog JSON is not valid: " + ex.Message, ex);
        }
        if (file is null || file.Rules is null)
        {
            throw new InvalidOperationException("Rule catalog JSON has no 'rules'.");
        }

        Dictionary<string, CatalogRule> map = [with(StringComparer.Ordinal)];
        foreach (EmbeddedRuleEntry? entry in file.Rules)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Id))
            {
                continue;
            }

            bool gated = string.Equals(entry.Decision?.Severity, ErrorSeverity, StringComparison.Ordinal);
            CatalogRule rule = new(
                entry.Id,
                entry.Title ?? string.Empty,
                NullIfEmpty(entry.Description),
                ParseUri(NullIfEmpty(entry.HelpLink)),
                NullIfEmpty(entry.Text?.Why),
                NullIfEmpty(entry.Text?.Do),
                NullIfEmpty(entry.Text?.Not),
                gated);
            map[rule.Id] = rule;
        }
        return new RuleCatalog(map);
    }

    public bool TryGet(string id, [NotNullWhen(true)] out CatalogRule? rule)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _rules.TryGetValue(id, out rule);
    }

    public bool IsGated(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return ToolFailureRules.Contains(id)
            || (_rules.TryGetValue(id, out CatalogRule? rule) && rule.Gated);
    }

    // Case-insensitive variant of `IsGated`. Returns true under the same
    // gating rule as `IsGated` (a tool-failure rule or a gated catalog
    // entry), but matches the catalog with `StringComparer.OrdinalIgnoreCase`
    // so callers that receive a `RuleId` in any casing (the compiler
    // resolves pragma/SuppressMessage IDs case-insensitively) still hit
    // entries like `IDE0005_gen` and `RCS1002FadeOut`, which an ordinal
    // lookup of an upper-cased input misses. `catalogId` is the catalog's
    // own spelling (or, for a tool-failure rule, the canonical upper-case
    // form `ToolFailureRules.Ids` carries) so the caller can name the
    // rule without re-casing it.
    public bool TryGetGatedIdIgnoreCase(string id, [NotNullWhen(true)] out string? catalogId)
    {
        ArgumentNullException.ThrowIfNull(id);

        foreach (string canonical in ToolFailureRules.Ids)
        {
            if (string.Equals(canonical, id, StringComparison.OrdinalIgnoreCase))
            {
                catalogId = canonical;
                return true;
            }
        }

        if (_rulesIgnoreCase.TryGetValue(id, out CatalogRule? rule) && rule.Gated)
        {
            catalogId = rule.Id;
            return true;
        }

        catalogId = null;
        return false;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static Uri? ParseUri(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ? uri : null;
    }
}
