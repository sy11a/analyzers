namespace Sy11a.Gate.Tests;

public sealed class VariantOptionsTests
{
    public static TheoryData<string, string> Refusals()
    {
        return new()
        {
            { "[]", "root must be an object" },
            { "\"x\"", "root must be an object" },
            { """{"a":"x"}""", "must be a JSON object" },
            { """{"a":{"v":"x"}}""", "must be a JSON object" },
            { """{"a":{"v":{"k":true}}}""", "value must be a JSON string" },
            { """{"a":{"v":{"k":1}}}""", "value must be a JSON string" },
            { """{"a":{"v":{"k":null}}}""", "value must be a JSON string" },
            { """{"":{"v":{"k":"x"}}}""", "family at index 0: must be a non-empty string" },
            { """{"a":{"":{"k":"x"}}}""", "variant at index 0: must be a non-empty string" },
            { """{"a":{"v":{"":"x"}}}""", "option key at index 0: must be a non-empty string" },
            { """{"b":{"v":{"k":"x"}},"a":{"v":{"k":"x"}}}""", "must sort strictly after 'b'" },
            { """{"a":{"v":{"k":"x"}},"a":{"v":{"k":"x"}}}""", "must sort strictly after 'a'" },
            { """{"a":{"w":{"k":"x"},"v":{"k":"x"}}}""", "must sort strictly after 'w'" },
            { """{"a":{"v":{"k":"x","j":"x"}}}""", "must sort strictly after 'k'" },
            { """{"a":{"v":{"k":"x","k":"y"}}}""", "must sort strictly after 'k'" },
            { """{"a":{}}""", "at least one variant" },
            { """{"a":{"v":{}}}""", "at least one option" },
            { "{", "not valid JSON" },
        };
    }

    [Fact]
    public void Embedded_LoadsTheShippedBytes()
    {
        VariantOptions options = VariantOptions.Embedded;

        Assert.Same(options, VariantOptions.Embedded);
        Assert.Equal(
            ["accessibility-modifiers", "braces", "expression-bodies", "field-prefix", "namespace-style", "predefined-types", "this-qualification", "using-placement", "var-vs-explicit"],
            options.Families.Keys,
            StringComparer.Ordinal);
        Assert.True(options.TryGet("var-vs-explicit", "var", out IReadOnlyList<KeyValuePair<string, string>>? found));
        Assert.Equal(
            new KeyValuePair<string, string>[]
            {
                new("csharp_style_var_elsewhere", "true"),
                new("csharp_style_var_for_built_in_types", "true"),
                new("csharp_style_var_when_type_is_apparent", "true"),
                new("dotnet_diagnostic.IDE0007.severity", "warning"),
            },
            found);
        Assert.Equal(19, options.AllKeys.Count);
        Assert.Contains("dotnet_style_require_accessibility_modifiers", options.AllKeys, StringComparer.Ordinal);
        Assert.DoesNotContain("roslynator_accessibility_modifiers", options.AllKeys, StringComparer.Ordinal);
        Assert.Contains("csharp_using_directive_placement", options.AllKeys, StringComparer.Ordinal);
        Assert.Contains("dotnet_style_predefined_type_for_member_access", options.AllKeys, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Parse_RefusesWithInvalidDataException(string json, string messagePart)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => VariantOptions.Parse(json));

        Assert.Contains(messagePart, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_NullJson_IsAnArgumentNullException()
        => _ = Assert.Throws<ArgumentNullException>(() => VariantOptions.Parse(null!));

    [Fact]
    public void Parse_AValidDocument_KeepsFileOrderAndTryGetFindsExactEntriesOnly()
    {
        VariantOptions options = VariantOptions.Parse("""
            {"a":{"x":{"k2":"1","k3":"2"},"y":{"k1":"3"}},"b":{"x":{"k1":"4"}}}
            """);

        Assert.Equal(["a", "b"], options.Families.Keys, StringComparer.Ordinal);
        Assert.Equal(["x", "y"], options.Families["a"].Keys, StringComparer.Ordinal);
        Assert.True(options.TryGet("a", "x", out IReadOnlyList<KeyValuePair<string, string>>? ax));
        Assert.Equal(new KeyValuePair<string, string>[] { new("k2", "1"), new("k3", "2") }, ax);
        Assert.True(options.TryGet("b", "x", out IReadOnlyList<KeyValuePair<string, string>>? bx));
        Assert.Equal(new KeyValuePair<string, string>[] { new("k1", "4") }, bx);
        Assert.False(options.TryGet("a", "z", out IReadOnlyList<KeyValuePair<string, string>>? missingVariant));
        Assert.Null(missingVariant);
        Assert.False(options.TryGet("c", "x", out IReadOnlyList<KeyValuePair<string, string>>? missingFamily));
        Assert.Null(missingFamily);
        Assert.False(options.TryGet("A", "x", out _), "the lookup is case-sensitive (ordinal).");
        _ = Assert.Throws<ArgumentNullException>(() => options.TryGet(null!, "x", out _));
        _ = Assert.Throws<ArgumentNullException>(() => options.TryGet("a", null!, out _));
    }

    [Fact]
    public void AllKeys_AreDistinctAndOrdinalSorted()
    {
        VariantOptions options = VariantOptions.Parse("""
            {"a":{"x":{"k2":"1","k3":"2"},"y":{"k1":"3","k2":"5"}},"b":{"x":{"Z":"4","k1":"4"}}}
            """);

        Assert.Equal(["Z", "k1", "k2", "k3"], options.AllKeys, StringComparer.Ordinal);
    }

    [Fact]
    public void Embedded_EveryFamilyVariantKeyAndValueIsAllowedByTheProfileOptionsList()
    {
        ProfileOptions profileOptions = ProfileOptions.Embedded;
        int checkedCount = 0;
        foreach ((string family, string variant, string key, string value) in EmbeddedOptions())
        {
            if (key.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal))
            {
                continue;
            }

            string where = $"{family}/{variant}: {key} = {value}";
            Assert.True(profileOptions.TryGet(key, out ProfileOptionEntry? entry), where + ": the key is not on the list.");
            Assert.Equal(family, entry.Family);
            Assert.True(entry.Values.Contains(value, StringComparer.Ordinal), where + ": the value is not allowed.");
            checkedCount++;
        }

        Assert.True(checkedCount > 0);
    }

    [Fact]
    public void Embedded_EveryProfileOptionFamilyIsAVariantFamily_WhoseRulesAreAllConsistencyAtWarn()
    {
        foreach (ProfileOptionEntry entry in ProfileOptions.Embedded.Entries)
        {
            Assert.True(VariantOptions.Embedded.Families.ContainsKey(entry.Family), entry.Key + ": the family '" + entry.Family + "' is not in variant-options.json.");
            RuleKindEntry[] rules = [.. RuleKinds.Embedded.Entries.Where(e => string.Equals(e.Variant, entry.Family, StringComparison.Ordinal))];
            Assert.True(rules.Length > 0 || entry.Family is "this-qualification", entry.Key + ": no rule of the family '" + entry.Family + "'.");
            Assert.All(rules, rule =>
            {
                Assert.True(rule.Kind is RuleKind.Consistency, rule.Id + " (" + entry.Family + "): the kind is " + rule.Kind + ".");
                Assert.True(rule.Effect is RuleEffect.Warn, rule.Id + " (" + entry.Family + "): the effect is " + rule.Effect + ".");
            });
        }
    }

    [Fact]
    public void Embedded_EveryProfileOptionKeyAllowsExactlyTheValuesItsFamilyVariantsAssign()
    {
        foreach (ProfileOptionEntry entry in ProfileOptions.Embedded.Entries)
        {
            string[] assigned = [.. VariantOptions.Embedded.Families[entry.Family].Values
                .SelectMany(static options => options)
                .Where(o => string.Equals(o.Key, entry.Key, StringComparison.Ordinal))
                .Select(static o => o.Value)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),];

            Assert.True(assigned.Length > 0, entry.Key + ": no variant of '" + entry.Family + "' assigns the key.");

            // The house value is allowed too: the house variant may assign nothing because the house globalconfig sets it.
            string[] expected = HousePolicy.Embedded.TryGet(entry.Key, out string? houseValue)
                ? [.. assigned.Append(houseValue).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
                : assigned;
            Assert.Equal(expected, entry.Values.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        }
    }

    // #515 item 2: a profile may point the private-field naming rule at either style, so the house defines both. A
    // style Roslyn finds undefined makes it drop the naming rule, which no profile may cause; the capitalization of
    // the plain style is therefore the house's, not an option.
    [Fact]
    public void Embedded_TheHouseDefinesBothFieldStylesTheNamingRuleOptionAllows_AndNoProfileOptionSetsAStyle()
    {
        Assert.True(ProfileOptions.Embedded.TryGet("dotnet_naming_rule.sy11a_private_fields_underscore.style", out ProfileOptionEntry? ruleStyle));
        foreach (string style in ruleStyle.Values)
        {
            Assert.True(HousePolicy.Embedded.TryGet("dotnet_naming_style." + style + ".capitalization", out string? capitalization), style + ": the house does not define the style.");
            Assert.Equal("camel_case", capitalization);
        }

        Assert.False(HousePolicy.Embedded.TryGet("dotnet_naming_style.sy11a_camel.required_prefix", out _));
        Assert.DoesNotContain(ProfileOptions.Embedded.Entries, static e => e.Key.StartsWith("dotnet_naming_style.", StringComparison.Ordinal));
    }

    // #515 item 2: against the shipped lists, a profile cannot set the plain camel style (it would be free to give it
    // another capitalization or leave the naming rule pointing at nothing); it can still choose between the two styles.
    [Fact]
    public void Embedded_AProfileCannotSetTheCamelStyle_ButCanPointTheNamingRuleAtEitherStyle()
    {
        ProfileGuardRefusal refusal = Assert.Single(ProfileGuard.Check(
            "dotnet_naming_style.sy11a_camel.capitalization = camel_case",
            RuleKinds.Embedded,
            ProfileOptions.Embedded,
            static _ => null));

        Assert.Equal(1, refusal.Line);
        Assert.Contains("is not on the profile option list", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(ProfileGuard.Check(
            "dotnet_naming_rule.sy11a_private_fields_underscore.style = sy11a_camel",
            RuleKinds.Embedded,
            ProfileOptions.Embedded,
            static _ => null));
    }

    [Fact]
    public void Embedded_TheHouseGlobalconfigSetsEveryProfileOptionKeyToAnAllowedValue_OrTheKeyDefinesAStyleTheHouseLacks()
    {
        const string StylePrefix = "dotnet_naming_style.";
        string[] styleProperties = ["capitalization", "required_prefix", "required_suffix", "word_separator"];
        foreach (ProfileOptionEntry entry in ProfileOptions.Embedded.Entries)
        {
            if (HousePolicy.Embedded.TryGet(entry.Key, out string? value))
            {
                Assert.True(entry.Values.Contains(value, StringComparer.Ordinal), entry.Key + " = " + value + ": not an allowed value.");
                continue;
            }

            Assert.True(entry.Key.StartsWith(StylePrefix, StringComparison.Ordinal), entry.Key + ": the house globalconfig does not set the key and it is not a naming-style key.");
            string rest = entry.Key[StylePrefix.Length..];
            int dot = rest.LastIndexOf('.', StringComparison.Ordinal);
            Assert.True(dot > 0, entry.Key + ": not of the form dotnet_naming_style.<style>.<property>.");
            string style = rest[..dot];
            foreach (string property in styleProperties)
            {
                Assert.False(HousePolicy.Embedded.TryGet(StylePrefix + style + "." + property, out _), entry.Key + ": the house globalconfig does not set the key, but it declares the style '" + style + "' (" + property + ").");
            }
        }
    }

    // A variant's twin severity line is not an option: the twin is a consistency rule of that family that the house
    // policy sets to none, and the winning variant turns it on at warning.
    [Fact]
    public void Embedded_EveryTwinSeverityKeyIsWarningOnAHouseNoneRuleOfThatFamily()
    {
        IReadOnlyDictionary<string, string> house = ProfileGuard.Severities(
            File.ReadAllText(Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig")));
        List<string> twinKeys = [];
        foreach ((string family, string variant, string key, string value) in EmbeddedOptions().Where(static o => o.Key.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal)))
        {
            string where = $"{family}/{variant}: {key}";
            twinKeys.Add(where);
            Assert.Equal("warning", value);
            Assert.EndsWith(".severity", key, StringComparison.Ordinal);
            string id = key["dotnet_diagnostic.".Length..^".severity".Length];
            Assert.True(RuleKinds.Embedded.TryGet(id, out RuleKindEntry? entry), where + ": the rule has no kind.");
            Assert.Equal(RuleKind.Consistency, entry.Kind);
            Assert.Equal(family, entry.Variant);
            Assert.True(house.TryGetValue(id, out string? severity), where + ": the house policy does not set the rule.");
            Assert.Equal("none", severity);
        }

        Assert.Contains("var-vs-explicit/var: dotnet_diagnostic.IDE0007.severity", twinKeys, StringComparer.Ordinal);
    }

    private static IEnumerable<(string Family, string Variant, string Key, string Value)> EmbeddedOptions()
    {
        foreach (KeyValuePair<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>> family in VariantOptions.Embedded.Families)
        {
            foreach (KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>> variant in family.Value)
            {
                foreach (KeyValuePair<string, string> option in variant.Value)
                {
                    yield return (family.Key, variant.Key, option.Key, option.Value);
                }
            }
        }
    }
}
